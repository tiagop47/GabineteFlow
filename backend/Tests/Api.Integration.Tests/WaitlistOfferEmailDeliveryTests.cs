using System.Net;
using GabineteFlow.Communications;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using Moq.Protected;

namespace GabineteFlow.Api.Integration.Tests;

public sealed class WaitlistOfferEmailDeliveryTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    [PostgresTheory]
    [InlineData("accepted", true)]
    [InlineData("rejected", false)]
    [InlineData("disabled", false)]
    [InlineData("recipient", false)]
    [InlineData("blocked", false)]
    [InlineData("quota", false)]
    [InlineData("unlicensed", false)]
    [InlineData("email-disabled", false)]
    [InlineData("transactional-opt-out", false)]
    [InlineData("withdrawn-all", false)]
    [InlineData("inactive", false)]
    [InlineData("resend-accepted", true)]
    [InlineData("email-changed-during-send", false)]
    [InlineData("anonymized-during-send", false)]
    [InlineData("withdrawn-during-send", false)]
    public async Task Operational_email_obeys_channel_guards_and_formats_the_local_slot(
        string scenario,
        bool sent
    )
    {
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var clinic = fixture.ClinicId;
        var organization = await db
            .ClinicOrganizations.Where(x => x.ClinicId == clinic)
            .Select(x => x.OrganizationId)
            .SingleAsync();
        var now = DateTimeOffset.UtcNow;
        var patient = new Patient(organization, "Cliente", now, "cliente@example.test");
        var settings = await db.Set<CommunicationSettings>().SingleOrDefaultAsync(x => x.ClinicId == clinic);
        if (settings is null)
        {
            settings = new CommunicationSettings(clinic, now);
            db.Add(settings);
        }
        settings.Change(
            false,
            scenario != "email-disabled",
            null,
            null,
            null,
            24,
            null,
            null,
            null,
            null,
            now
        );
        var preferences = new CommunicationPreferences(organization, patient.Id);
        if (scenario == "withdrawn-all")
            preferences.WithdrawAll(now, "staff");
        else
            preferences.Change(
                true,
                scenario != "transactional-opt-out",
                false,
                false,
                true,
                true,
                now,
                "staff"
            );
        if (scenario == "inactive")
            patient.Deactivate();
        db.AddRange(patient, preferences);
        await db.SaveChangesAsync();

        var licensing = new Mock<ICommunicationsLicensing>();
        licensing
            .Setup(x => x.IsChannelLicensedAsync(organization, "email", default))
            .ReturnsAsync(scenario != "unlicensed");
        var start = new DateTimeOffset(2031, 7, 1, 9, 0, 0, TimeSpan.Zero);
        var request = new WaitlistOfferEmailRequest(
            organization,
            clinic,
            patient.Id,
            "Centro <A>\r\n",
            "cliente@example.test",
            "Consulta & exame",
            "Dra. <B>",
            start,
            start.AddMinutes(30),
            "Europe/Lisbon",
            start.AddHours(-1),
            new Uri("https://example.test/vaga/sample")
        );
        var gate = new Mock<IDeliveryGate>();
        gate.Setup(x => x.ChannelReady("email")).Returns(scenario != "disabled");
        var guards = new Mock<ISendSafeguards>();
        guards
            .Setup(x => x.RecipientAllowed("email", request.RecipientEmail))
            .Returns(scenario != "recipient");
        guards
            .Setup(x => x.BlockedUntilAsync("email", default))
            .ReturnsAsync(scenario == "blocked" ? start : (DateTimeOffset?)null);
        guards
            .Setup(x => x.TryConsumeQuotaAsync(organization, It.IsAny<Guid>(), "email", 1, default))
            .ReturnsAsync(scenario != "quota");
        var gateway = new Mock<IEmailGateway>();
        EmailSubmission? message = null;
        var outcome = scenario == "rejected" ? DeliveryOutcome.Rejected : DeliveryOutcome.Accepted;
        gateway
            .Setup(x => x.SendAsync(It.IsAny<EmailSubmission>(), default))
            .Callback<EmailSubmission, CancellationToken>((submission, _) => message = submission)
            .ReturnsAsync(new GatewayResult(outcome));
        var accountSource = new Mock<IEmailAccountSource>();
        var recipientChanged = scenario.EndsWith("-during-send", StringComparison.Ordinal);
        var useResend = recipientChanged || scenario == "resend-accepted";
        var account = new EmailAccount(
            "re_test",
            "sender@example.test",
            null,
            null,
            "https://api.resend.com",
            null
        );
        accountSource
            .Setup(x => x.LoadAsync(organization, default))
            .Returns(async () =>
            {
                if (!recipientChanged)
                    return account;

                await using var editScope = fixture.Factory.Services.CreateAsyncScope();
                var editDb = editScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
                var current = await editDb.Set<Patient>().SingleAsync(x => x.Id == patient.Id);
                if (scenario == "email-changed-during-send")
                    current.Update(current.Name, "novo@example.test", current.Phone, current.TaxNumber);
                else if (scenario == "anonymized-during-send")
                    current.Anonymize("Paciente anonimizado");
                else
                {
                    var currentPreferences = await editDb
                        .Set<CommunicationPreferences>()
                        .SingleAsync(x => x.OrganizationId == organization && x.PatientId == patient.Id);
                    currentPreferences.Change(true, false, false, false, true, true, now, "staff");
                }

                await editDb.SaveChangesAsync();
                return account;
            });
        var handler = new Mock<HttpMessageHandler>(MockBehavior.Strict);
        handler
            .Protected()
            .Setup<Task<HttpResponseMessage>>(
                "SendAsync",
                ItExpr.IsAny<HttpRequestMessage>(),
                ItExpr.IsAny<CancellationToken>()
            )
            .Returns(async () =>
            {
                await using var probeScope = fixture.Factory.Services.CreateAsyncScope();
                var probeDb = probeScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
                var lockKey = $"message-privacy:{organization:N}:{patient.Id:N}";
                var lockAvailable = await probeDb
                    .Database.SqlQuery<bool>(
                        $"SELECT pg_try_advisory_xact_lock(hashtextextended({lockKey}, 0)) AS \"Value\""
                    )
                    .ToListAsync();
                Assert.False(Assert.Single(lockAvailable));

                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(
                        $$"""{"id":"{{Guid.NewGuid()}}"}""",
                        null,
                        "application/json"
                    ),
                };
            });
        using var http = new HttpClient(handler.Object, disposeHandler: false);
        var httpClients = new Mock<IHttpClientFactory>();
        httpClients.Setup(x => x.CreateClient(ResendEmailGateway.HttpClientName)).Returns(http);
        var configuration = new ConfigurationBuilder().Build();
        await using var services = new ServiceCollection()
            .AddScoped<ICommunicationsLicensing>(_ => licensing.Object)
            .AddScoped<ICommunicationsDatabase>(_ =>
                scope.ServiceProvider.GetRequiredService<ICommunicationsDatabase>()
            )
            .BuildServiceProvider();
        var delivery = new WaitlistOfferEmailDelivery(
            gate.Object,
            guards.Object,
            useResend
                ? new ResendEmailGateway(httpClients.Object, configuration, accountSource.Object)
                : gateway.Object,
            configuration,
            accountSource: accountSource.Object,
            licensing: null,
            scopeFactory: services.GetRequiredService<IServiceScopeFactory>()
        );
        Assert.Equal(sent, await delivery.SendAsync(request, default));
        if (useResend)
        {
            accountSource.Verify(x => x.LoadAsync(organization, default), Times.Once);
            handler
                .Protected()
                .Verify(
                    "SendAsync",
                    sent ? Times.Once() : Times.Never(),
                    ItExpr.IsAny<HttpRequestMessage>(),
                    ItExpr.IsAny<CancellationToken>()
                );
            guards.Verify(
                x => x.ReleaseAsync(organization, It.IsAny<Guid>(), "email", default),
                sent ? Times.Never() : Times.Once()
            );
            return;
        }

        if (scenario is not ("accepted" or "rejected"))
        {
            gateway.VerifyNoOtherCalls();
            guards.Verify(
                x => x.ReleaseAsync(organization, It.IsAny<Guid>(), "email", default),
                Times.Never()
            );
            return;
        }

        Assert.NotNull(message);
        Assert.Equal(organization, message.OrganizationId);
        Assert.Equal(request.RecipientEmail, message.Recipient);
        Assert.DoesNotContain("\n", message.Subject);
        var html = Assert.IsType<string>(message.Html);
        Assert.Contains("Centro &lt;A&gt;", html);
        Assert.Contains("Dra. &lt;B&gt;", html);
        Assert.Contains("Consulta &amp; exame", html);
        Assert.Contains(request.Link.AbsoluteUri, html);
        Assert.Contains(request.Link.AbsoluteUri, message.Text);
        Assert.Contains("01/07/2031 às 10:00", message.Text);
        Assert.Contains("10:30", message.Text);
        Assert.Contains("09:00", message.Text);
        guards.Verify(x => x.RecordOutcomeAsync("email", outcome, default), Times.Once);
        guards.Verify(
            x => x.ReleaseAsync(organization, message.MessageId, "email", default),
            sent ? Times.Never() : Times.Once()
        );
    }
}
