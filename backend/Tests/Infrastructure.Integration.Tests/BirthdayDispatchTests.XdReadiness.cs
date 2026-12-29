using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Communications;
using GabineteFlow.Domain.Exceptions;
using GabineteFlow.Infrastructure;
using GabineteFlow.Infrastructure.Integrations;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace GabineteFlow.Infrastructure.Integration.Tests;

public sealed partial class BirthdayDispatchTests
{
    [PostgresFact]
    public async Task Unconfigured_Xd_denies_a_planned_birthday_without_spending_an_attempt()
    {
        var scenario = await SetupAsync(true, birthDate: new DateOnly(2000, 2, 29));
        await using var factory = scenario.Factory;
        scenario.Clock.Now = scenario.Clock.Now.AddHours(2);
        await factory.Services.GetRequiredService<BirthdayDispatcher>().RunOnceAsync(default);
        var planned = Assert.Single(await MessagesAsync(scenario));
        scenario.Source.NotConfigured = true;

        var worker = factory.Services.GetRequiredService<OutboxProcessor>();
        Assert.Equal(1, await worker.ProcessBatchAsync(default));

        var denied = Assert.Single(await MessagesAsync(scenario));
        Assert.Equal(OutboxMessageStatus.Failed, denied.Status);
        Assert.Equal(planned.AttemptCount, denied.AttemptCount);
        Assert.Equal(planned.MaxAttempts, denied.MaxAttempts);
        Assert.Equal("Não enviado: a ligação XD não está configurada.", denied.LastError);
        Assert.Empty(scenario.Sms.Sent);
    }

    [Fact]
    public async Task Unavailable_Xd_configuration_storage_is_a_retryable_birthday_read_failure()
    {
        var scopes = new Mock<IServiceScopeFactory>();
        scopes.Setup(x => x.CreateScope()).Throws(new InvalidOperationException("Synthetic storage failure"));
        var xd = new EstablishmentXdService(
            new ClinicContext(fixture.ClinicId, "birthday-test"),
            scopes.Object,
            NullLoggerFactory.Instance,
            NullLogger<EstablishmentXdService>.Instance
        );

        await Assert.ThrowsAsync<XdUnavailableException>(async () =>
            await xd.GetCustomerBirthdaysAsync(["synthetic-key"], default)
        );
    }

    [Fact]
    public async Task Transient_Xd_resolution_failure_is_not_cached_as_unconfigured()
    {
        var scopes = new Mock<IServiceScopeFactory>();
        scopes.Setup(x => x.CreateScope()).Throws(new InvalidOperationException("Synthetic storage failure"));
        var xd = new EstablishmentXdService(
            new ClinicContext(fixture.ClinicId, "birthday-test"),
            scopes.Object,
            NullLoggerFactory.Instance,
            NullLogger<EstablishmentXdService>.Instance
        );

        Assert.False(xd.Capabilities.Configured);

        await Assert.ThrowsAsync<XdUnavailableException>(async () =>
            await xd.GetCustomerBirthdaysAsync(["synthetic-key"], default)
        );
    }

    [PostgresFact]
    public async Task Unavailable_Xd_license_storage_remains_retryable_when_the_database_error_is_wrapped()
    {
        var scenario = await SetupAsync(true);
        await using var factory = scenario.Factory;
        var modules = new Mock<IOrganizationModules>();
        modules
            .Setup(x => x.HasModuleAsync(scenario.Organization, "XdSync", It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("Synthetic query failure", new TimeoutException()));
        await using var scope = factory.Services.CreateAsyncScope();
        var source = new XdBirthdaySource(
            factory.Services.GetRequiredService<IServiceScopeFactory>(),
            NullLoggerFactory.Instance,
            modules.Object,
            scope.ServiceProvider.GetRequiredService<ApplicationDbContext>()
        );

        await Assert.ThrowsAsync<XdUnavailableException>(() =>
            source.ReadAsync(fixture.ClinicId, ["synthetic-key"], default)
        );
    }

    private sealed class Source(Guid connectionId) : IBirthdaySource
    {
        public Guid ConnectionId { get; set; } = connectionId;
        public bool Unavailable { get; set; }
        public bool Ambiguous { get; set; }
        public int CustomerIdOffset { get; set; }
        public bool NotConfigured { get; set; }
        public Dictionary<string, DateOnly?> Dates { get; } = [];

        public Task<BirthdaySourceSnapshot> ReadAsync(
            Guid clinic,
            IReadOnlyCollection<string> keys,
            CancellationToken ct
        )
        {
            return NotConfigured ? throw new XdNotConfiguredException()
                : Unavailable ? throw new XdUnavailableException()
                : Task.FromResult(
                    new BirthdaySourceSnapshot(
                        ConnectionId,
                        keys.Where(Dates.ContainsKey)
                            .SelectMany(x =>
                                Enumerable.Repeat(
                                    new CustomerBirthday(x, Dates[x], int.Parse(x[4..]) + CustomerIdOffset),
                                    Ambiguous ? 2 : 1
                                )
                            )
                            .ToArray()
                    )
                );
        }
    }
}
