using GabineteFlow.Communications;
using Microsoft.Extensions.Configuration;
using Moq;

namespace GabineteFlow.Api.Integration.Tests;

public sealed class WaitlistOfferEmailDeliveryTests
{
    [Theory]
    [InlineData("accepted", true)]
    [InlineData("rejected", false)]
    [InlineData("disabled", false)]
    [InlineData("recipient", false)]
    [InlineData("blocked", false)]
    [InlineData("quota", false)]
    public async Task Operational_email_obeys_channel_guards_and_formats_the_local_slot(
        string scenario,
        bool sent
    )
    {
        var organization = Guid.NewGuid();
        var start = new DateTimeOffset(2031, 7, 1, 9, 0, 0, TimeSpan.Zero);
        var request = new WaitlistOfferEmailRequest(
            organization,
            Guid.NewGuid(),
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
        var delivery = new WaitlistOfferEmailDelivery(
            gate.Object,
            guards.Object,
            gateway.Object,
            new ConfigurationBuilder().Build()
        );
        Assert.Equal(sent, await delivery.SendAsync(request, default));
        if (scenario is not ("accepted" or "rejected"))
        {
            gateway.VerifyNoOtherCalls();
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
