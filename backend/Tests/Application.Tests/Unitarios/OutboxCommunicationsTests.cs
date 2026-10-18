using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Application.Services;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Domain.Exceptions;
using GabineteFlow.Infrastructure.Communications;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using GabineteFlow.Infrastructure;
using GabineteFlow.Infrastructure.Repositories;
using Microsoft.EntityFrameworkCore;
using Moq;

namespace GabineteFlow.Application.Tests.Unitarios;

public sealed class OutboxCommunicationsTests
{
    [Fact]
    public void Infrastructure_never_registers_an_automatic_outbound_dispatcher()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        { ["ConnectionStrings:Clinic"] = "Host=unused;Database=unused;Username=unused" }).Build();
        var services = new ServiceCollection();
        services.AddInfrastructureServices(configuration);
        using var provider = services.BuildServiceProvider();
        Assert.DoesNotContain(provider.GetServices<Microsoft.Extensions.Hosting.IHostedService>(),
            service => service is OutboxProcessorService);
    }

    private readonly Guid clinicId = Guid.NewGuid();
    private readonly Guid organizationId = Guid.NewGuid();

    [Fact]
    public void OutboxMessage_creates_and_validates_cleanly()
    {
        var msg = OutboxMessage.Create(
            clinicId,
            organizationId,
            "sms",
            "+351912345678",
            "João Silva",
            null,
            "A sua consulta está marcada para amanhã às 10:00.",
            "event_123",
            "appointment_reminder"
        );

        Assert.Equal(clinicId, msg.ClinicId);
        Assert.Equal(organizationId, msg.OrganizationId);
        Assert.Equal("sms", msg.Channel);
        Assert.Equal("+351912345678", msg.Recipient);
        Assert.Equal("João Silva", msg.RecipientName);
        Assert.Null(msg.Subject);
        Assert.Equal("A sua consulta está marcada para amanhã às 10:00.", msg.Content);
        Assert.Equal("event_123", msg.EventKey);
        Assert.Equal("appointment_reminder", msg.MessageType);
        Assert.Equal(OutboxMessageStatus.Pending, msg.Status);
        Assert.Equal(0, msg.AttemptCount);
        Assert.Equal(5, msg.MaxAttempts);
        Assert.Null(msg.DeliveredAt);
        Assert.Null(msg.LastError);
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("whatsapp")]
    [InlineData("fax")]
    public void OutboxMessage_rejects_invalid_channels(string channel)
    {
        Assert.Throws<DomainException>(() => OutboxMessage.Create(
            clinicId, organizationId, channel, "+351912345678", null, null, "msg", "key"));
    }

    [Fact]
    public void OutboxMessage_transitions_to_processing_and_delivered()
    {
        var msg = OutboxMessage.Create(clinicId, organizationId, "sms", "+351912345678", null, null, "msg", "key");

        msg.MarkProcessing();
        Assert.Equal(OutboxMessageStatus.Processing, msg.Status);

        var deliveredAt = DateTimeOffset.UtcNow;
        msg.MarkDelivered("ext-msg-999", deliveredAt);

        Assert.Equal(OutboxMessageStatus.Delivered, msg.Status);
        Assert.Equal("ext-msg-999", msg.ExternalMessageId);
        Assert.Equal(deliveredAt, msg.DeliveredAt);
        Assert.Null(msg.LastError);
    }

    [Fact]
    public void OutboxMessage_exponential_backoff_and_failure_cap()
    {
        var msg = OutboxMessage.Create(clinicId, organizationId, "email", "test@exemplo.pt", null, "Assunto", "Corpo", "key", maxAttempts: 4);
        var baseTime = new DateTimeOffset(2026, 10, 18, 12, 0, 0, TimeSpan.Zero);

        // Tentativa 1: falha -> 4^0 = 1 minuto de espera
        msg.MarkFailed("Timeout gateway", baseTime);
        Assert.Equal(1, msg.AttemptCount);
        Assert.Equal(OutboxMessageStatus.Pending, msg.Status);
        Assert.Equal(baseTime.AddMinutes(1), msg.NextAttemptAt);
        Assert.Equal("Timeout gateway", msg.LastError);

        // Tentativa 2: falha -> 4^1 = 4 minutos
        msg.MarkFailed("Timeout gateway 2", baseTime);
        Assert.Equal(2, msg.AttemptCount);
        Assert.Equal(OutboxMessageStatus.Pending, msg.Status);
        Assert.Equal(baseTime.AddMinutes(4), msg.NextAttemptAt);

        // Tentativa 3: falha -> 4^2 = 16 minutos
        msg.MarkFailed("Timeout gateway 3", baseTime);
        Assert.Equal(3, msg.AttemptCount);
        Assert.Equal(OutboxMessageStatus.Pending, msg.Status);
        Assert.Equal(baseTime.AddMinutes(16), msg.NextAttemptAt);

        // Tentativa 4: atinge MaxAttempts (4) -> Status = Failed
        msg.MarkFailed("Falha permanente", baseTime);
        Assert.Equal(4, msg.AttemptCount);
        Assert.Equal(OutboxMessageStatus.Failed, msg.Status);
        Assert.Equal("Falha permanente", msg.LastError);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Provider_clients_never_report_delivery_or_create_http_clients_even_with_keys(bool configured)
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Communications:Mode"] = "Live",
            ["USendit:ApiKey"] = configured ? "test-key-never-used" : "",
            ["Mailgun:ApiKey"] = configured ? "test-key-never-used" : "",
            ["Mailgun:Domain"] = "example.invalid"
        }).Build();
        var factory = new Mock<IHttpClientFactory>(MockBehavior.Strict);
        var sms = new USendItSmsClient(factory.Object, config, NullLogger<USendItSmsClient>.Instance);
        var email = new MailgunEmailClient(factory.Object, config, NullLogger<MailgunEmailClient>.Instance);
        var smsResult = await sms.SendSmsAsync("+351900000000", "Never send", null, default);
        var emailResult = await email.SendEmailAsync("nobody@example.invalid", null, "Never send", "Never send", null, null, default);
        Assert.False(smsResult.Success);
        Assert.Null(smsResult.MessageId);
        Assert.Equal(CommunicationDeliveryPolicy.DisabledMessage, smsResult.Error);
        Assert.False(emailResult.Success);
        Assert.Null(emailResult.MessageId);
        Assert.Equal(CommunicationDeliveryPolicy.DisabledMessage, emailResult.Error);
        factory.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Disabled_worker_never_claims_rows_or_calls_providers_even_under_parallel_invocations()
    {
        var scopes = new Mock<IServiceScopeFactory>(MockBehavior.Strict);
        var sms = new Mock<ISmsClient>(MockBehavior.Strict);
        var email = new Mock<IEmailClient>(MockBehavior.Strict);
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        { ["Communications:Mode"] = "Live", ["USendit:ApiKey"] = "unused" }).Build();
        using var worker = new OutboxProcessorService(scopes.Object, sms.Object, email.Object,
            config, NullLogger<OutboxProcessorService>.Instance);
        var results = await Task.WhenAll(Enumerable.Range(0, 30).Select(_ => worker.ProcessBatchAsync(default)));
        Assert.All(results, value => Assert.Equal(0, value));
        scopes.VerifyNoOtherCalls();
        sms.VerifyNoOtherCalls();
        email.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Disabled_repository_refuses_enqueue_before_accessing_database()
    {
        await using var db = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseNpgsql("Host=unused;Database=unused;Username=unused").Options);
        var repository = new CommunicationsRepository(db);
        await Assert.ThrowsAsync<CommunicationDeliveryDisabledException>(() => repository.EnqueueAsync(
            clinicId, organizationId, "email", "nobody@example.invalid", null, "Never send", "Never send", "key", "test", default));
        Assert.Empty(db.ChangeTracker.Entries<OutboxMessage>());
    }

    [Fact]
    public async Task CommunicationsApplicationService_enqueues_via_repository()
    {
        var repo = new Mock<ICommunicationsRepository>();
        var expectedDto = new OutboxMessageDto(
            Guid.NewGuid(), clinicId, organizationId, "sms", "+351912345678", "Ana", null, "Olá Ana", "ev_1", "test", "Pending", 0, DateTimeOffset.UtcNow, null, null);

        repo.Setup(r => r.EnqueueAsync(
            clinicId, organizationId, "sms", "+351912345678", "Ana", null, "Olá Ana", "ev_1", "test", default))
            .ReturnsAsync(expectedDto);

        var service = new CommunicationsApplicationService(repo.Object);
        var result = await service.EnqueueAsync(
            clinicId, organizationId, "sms", "+351912345678", "Ana", null, "Olá Ana", "ev_1", "test", default);

        Assert.Equal(expectedDto.Id, result.Id);
        Assert.Equal("Pending", result.Status);
        repo.Verify(r => r.EnqueueAsync(
            clinicId, organizationId, "sms", "+351912345678", "Ana", null, "Olá Ana", "ev_1", "test", default), Times.Once);
    }

}
