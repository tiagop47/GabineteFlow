using GabineteFlow.Domain.Exceptions;

namespace GabineteFlow.Domain.Entities;

public enum OutboxMessageStatus
{
    Pending = 0,
    Processing = 1,
    Delivered = 2,
    Failed = 3
}

public sealed class OutboxMessage : ClinicEntity
{
    public Guid OrganizationId { get; private set; }
    public string Channel { get; private set; } = string.Empty; // "sms" | "email"
    public string Recipient { get; private set; } = string.Empty;
    public string? RecipientName { get; private set; }
    public string? Subject { get; private set; }
    public string Content { get; private set; } = string.Empty;
    public string EventKey { get; private set; } = string.Empty;
    public string MessageType { get; private set; } = "general";
    public OutboxMessageStatus Status { get; private set; }
    public int AttemptCount { get; private set; }
    public int MaxAttempts { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset NextAttemptAt { get; private set; }
    public DateTimeOffset? DeliveredAt { get; private set; }
    public string? LastError { get; private set; }
    public string? ExternalMessageId { get; private set; }

    private OutboxMessage() { }

    private OutboxMessage(Guid clinicId) : base(clinicId) { }

    public static OutboxMessage Create(
        Guid clinicId,
        Guid organizationId,
        string channel,
        string recipient,
        string? recipientName,
        string? subject,
        string content,
        string eventKey,
        string? messageType = "general",
        int maxAttempts = 5)
    {
        Rules.Identifier(clinicId, "Gabinete");
        Rules.Identifier(organizationId, "Organização");

        if (string.IsNullOrWhiteSpace(channel))
            throw new DomainException("Canal de comunicação obrigatório.");
        if (string.IsNullOrWhiteSpace(recipient))
            throw new DomainException("Destinatário obrigatório.");
        if (string.IsNullOrWhiteSpace(content))
            throw new DomainException("Conteúdo da mensagem obrigatório.");
        if (string.IsNullOrWhiteSpace(eventKey))
            throw new DomainException("Chave de evento obrigatória.");

        var normalizedChannel = channel.Trim().ToLowerInvariant();
        if (normalizedChannel is not ("sms" or "email"))
            throw new DomainException("Canal de comunicação deve ser 'sms' ou 'email'.");

        var now = DateTimeOffset.UtcNow;
        return new OutboxMessage(clinicId)
        {
            OrganizationId = organizationId,
            Channel = normalizedChannel,
            Recipient = recipient.Trim(),
            RecipientName = string.IsNullOrWhiteSpace(recipientName) ? null : recipientName.Trim(),
            Subject = string.IsNullOrWhiteSpace(subject) ? null : subject.Trim(),
            Content = content.Trim(),
            EventKey = eventKey.Trim(),
            MessageType = string.IsNullOrWhiteSpace(messageType) ? "general" : messageType.Trim(),
            Status = OutboxMessageStatus.Pending,
            AttemptCount = 0,
            MaxAttempts = maxAttempts > 0 ? maxAttempts : 5,
            CreatedAt = now,
            NextAttemptAt = now
        };
    }

    public void MarkProcessing()
    {
        Status = OutboxMessageStatus.Processing;
    }

    public void MarkDelivered(string? externalMessageId, DateTimeOffset deliveredAt)
    {
        Status = OutboxMessageStatus.Delivered;
        DeliveredAt = deliveredAt;
        ExternalMessageId = externalMessageId;
        LastError = null;
    }

    public void MarkFailed(string error, DateTimeOffset now)
    {
        AttemptCount++;
        LastError = string.IsNullOrWhiteSpace(error) ? "Erro desconhecido no envio." : error.Trim();

        if (AttemptCount >= MaxAttempts)
        {
            Status = OutboxMessageStatus.Failed;
        }
        else
        {
            Status = OutboxMessageStatus.Pending;
            // Backoff exponencial: 1m (tentativa 1), 4m (2), 16m (3), 64m (4)...
            var delayMinutes = Math.Pow(4, AttemptCount - 1);
            NextAttemptAt = now.AddMinutes(delayMinutes);
        }
    }
}
