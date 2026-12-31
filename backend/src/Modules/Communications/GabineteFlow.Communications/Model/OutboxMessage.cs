using GabineteFlow.Domain;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Domain.Exceptions;

namespace GabineteFlow.Communications;

internal enum OutboxMessageStatus
{
    Pending = 0,
    Processing = 1,

    /// <summary>Confirmed delivered to the handset (delivery report), not just accepted.</summary>
    Delivered = 2,

    /// <summary>Definitively not sent: rejected by the provider or out of retries.</summary>
    Failed = 3,

    /// <summary>Queued by the provider; delivery not yet confirmed.</summary>
    Accepted = 4,

    /// <summary>The provider may or may not have queued it (timeout, ambiguous error). Never retried
    /// automatically: reconcile with the provider first (uSendit API spec, section 7).</summary>
    Unknown = 5,

    /// <summary>Withdrawn before any attempt (e.g. reminder of a cancelled appointment).</summary>
    Cancelled = 6,
}

internal sealed class OutboxMessage : ClinicEntity
{
    public Guid OrganizationId { get; private set; }
    public string Channel { get; private set; } = string.Empty; // "sms" | "email"
    public string Recipient { get; private set; } = string.Empty;
    public string? RecipientName { get; private set; }
    public string? Subject { get; private set; }
    public string Content { get; private set; } = string.Empty;
    public string EventKey { get; private set; } = string.Empty;
    public string MessageType { get; private set; } = "general";

    /// <summary>"transactional" or "promotional": consent rules differ.</summary>
    public string Purpose { get; private set; } = "transactional";

    public Guid? AppointmentId { get; private set; }
    public Guid? BirthdayPatientId { get; private set; }
    public Guid? BirthdayConnectionId { get; private set; }
    public DateTimeOffset? ExpiresAt { get; private set; }

    /// <summary>Start of the appointment the content was written for; a message of an older time never leaves.
    /// Null for messages planned before this was recorded.</summary>
    public DateTimeOffset? AppointmentStartsAt { get; private set; }

    public Guid? TemplateId { get; private set; }

    /// <summary>Estimated SMS segments (0 for email or not estimated); the processor estimates again before
    /// reserving credits, so a stale value is never billed.</summary>
    public int Segments { get; private set; }

    public OutboxMessageStatus Status { get; private set; }
    public bool? SubmissionStarted { get; private set; }
    public bool? AnySubmissionStarted { get; private set; }
    public int AttemptCount { get; private set; }
    public int MaxAttempts { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset NextAttemptAt { get; private set; }
    public DateTimeOffset? AcceptedAt { get; private set; }

    /// <summary>Credits the provider reported charging for an accepted SMS; null when it reported none
    /// (the wallet reservation then settles at the reserved amount). Persisted with the acceptance so a
    /// settlement retried later never needs the provider again.</summary>
    public int? CreditsSpent { get; private set; }

    public DateTimeOffset? DeliveredAt { get; private set; }
    public string? LastError { get; private set; }
    public DateTimeOffset? FailedAt { get; private set; }
    public string? ExternalMessageId { get; private set; }

    /// <summary>Set by an operator in the Admin when an Unknown message is closed without resending. The status stays
    /// Unknown (the outcome is still not known); the row is never resubmitted, reconciled or counted as unresolved.</summary>
    public DateTimeOffset? OperatorClosedAt { get; private set; }

    private OutboxMessage() { }

    private OutboxMessage(Guid clinicId)
        : base(clinicId) { }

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
        int maxAttempts = 5,
        DateTimeOffset? notBefore = null,
        string purpose = "transactional",
        Guid? appointmentId = null,
        Guid? templateId = null,
        int segments = 0,
        DateTimeOffset? appointmentStartsAt = null,
        Guid? birthdayPatientId = null,
        Guid? birthdayConnectionId = null,
        DateTimeOffset? expiresAt = null,
        DateTimeOffset? createdAt = null
    )
    {
        Rules.Identifier(clinicId, "Gabinete");
        Rules.Identifier(organizationId, "Organização");

        if (string.IsNullOrWhiteSpace(channel))
        {
            throw new DomainException("Canal de comunicação obrigatório.");
        }

        if (string.IsNullOrWhiteSpace(recipient))
        {
            throw new DomainException("Destinatário obrigatório.");
        }

        if (string.IsNullOrWhiteSpace(content))
        {
            throw new DomainException("Conteúdo da mensagem obrigatório.");
        }

        if (string.IsNullOrWhiteSpace(eventKey))
        {
            throw new DomainException("Chave de evento obrigatória.");
        }

        var normalizedChannel = channel.Trim().ToLowerInvariant();
        if (normalizedChannel is not ("sms" or "email"))
        {
            throw new DomainException("Canal de comunicação deve ser 'sms' ou 'email'.");
        }

        if (purpose is not ("transactional" or "promotional"))
        {
            throw new DomainException("Finalidade da comunicação inválida.");
        }

        if (segments < 0)
        {
            throw new DomainException("Número de segmentos SMS inválido.");
        }

        var now = (createdAt ?? DateTimeOffset.UtcNow).ToUniversalTime();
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
            Purpose = purpose,
            AppointmentId = appointmentId,
            BirthdayPatientId = birthdayPatientId,
            BirthdayConnectionId = birthdayConnectionId,
            ExpiresAt = expiresAt?.ToUniversalTime(),
            AppointmentStartsAt = appointmentStartsAt?.ToUniversalTime(),
            TemplateId = templateId,
            Segments = normalizedChannel == "sms" ? segments : 0,
            Status = OutboxMessageStatus.Pending,
            AnySubmissionStarted = false,
            AttemptCount = 0,
            MaxAttempts = maxAttempts > 0 ? maxAttempts : 5,
            CreatedAt = now,
            NextAttemptAt = (notBefore ?? now).ToUniversalTime(),
        };
    }

    public void MarkProcessing()
    {
        Status = OutboxMessageStatus.Processing;
    }

    internal void ErasePersonalData(string recipient)
    {
        Recipient = recipient;
        RecipientName = null;
        Subject = null;
        Content = "";
        LastError = null;
    }

    /// <summary>Provider queued the message. Not a delivery confirmation.</summary>
    public void MarkAccepted(string? externalMessageId, DateTimeOffset acceptedAt, int? creditsSpent = null)
    {
        AttemptCount++;
        Status = OutboxMessageStatus.Accepted;
        AcceptedAt = acceptedAt;
        CreditsSpent = creditsSpent ?? CreditsSpent;
        ExternalMessageId = externalMessageId;
        LastError = null;
    }

    /// <summary>Delivery confirmed (provider delivery report).</summary>
    public void MarkDelivered(string? externalMessageId, DateTimeOffset deliveredAt)
    {
        Status = OutboxMessageStatus.Delivered;
        DeliveredAt = deliveredAt;
        ExternalMessageId = externalMessageId ?? ExternalMessageId;
        LastError = null;
    }

    /// <summary>The provider refused it; repeating the same request would fail again.</summary>
    public void MarkRejected(string error, DateTimeOffset? failedAt = null)
    {
        AttemptCount++;
        FailBeforeRetry(error, failedAt ?? DateTimeOffset.UtcNow);
    }

    public void FailBeforeRetry(string error, DateTimeOffset failedAt)
    {
        Status = OutboxMessageStatus.Failed;
        FailedAt = failedAt;
        LastError = Error(error);
    }

    /// <summary>The outcome cannot be known from our side: no automatic retry.</summary>
    public void MarkUnknown(string error)
    {
        AttemptCount++;
        Status = OutboxMessageStatus.Unknown;
        LastError = Error(error);
    }

    /// <summary>Back to the queue without counting an attempt (e.g. promotional message inside quiet hours).</summary>
    public void Postpone(DateTimeOffset until)
    {
        if (Status != OutboxMessageStatus.Processing)
        {
            return;
        }

        Status = OutboxMessageStatus.Pending;
        NextAttemptAt = until;
    }

    /// <summary>The patient's contact changed after planning: the message goes to the current one. Only before the
    /// provider call, so a request that may have arrived is never sent elsewhere.</summary>
    public void RedirectTo(string recipient)
    {
        if (Status == OutboxMessageStatus.Processing)
        {
            Recipient = recipient;
        }
    }

    /// <summary>Why a message is still waiting, without counting an attempt.</summary>
    public void Note(string reason)
    {
        LastError = Error(reason);
    }

    /// <summary>Spaces out reconciliation queries of a message whose outcome is still unknown.</summary>
    public void AwaitReconciliation(DateTimeOffset next)
    {
        if (Status == OutboxMessageStatus.Unknown)
        {
            NextAttemptAt = next;
        }
    }

    /// <summary>Withdraws a message nobody tried to send yet. Sent or in-flight messages are not touched.</summary>
    public bool Cancel(string reason)
    {
        if (Status != OutboxMessageStatus.Pending)
        {
            return false;
        }

        Status = OutboxMessageStatus.Cancelled;
        LastError = Error(reason);
        return true;
    }

    /// <summary>Safe to retry up to <see cref="MaxAttempts"/>. A deadline-checked <paramref name="provenRetryAt"/>
    /// is reserved for mandatory SMS with proof nothing was scheduled.</summary>
    public void MarkFailed(string error, DateTimeOffset now, DateTimeOffset? provenRetryAt = null)
    {
        AttemptCount++;
        LastError = Error(error);
        if (provenRetryAt is not null && MaxAttempts < int.MaxValue)
        // Preserve the remaining budget for failures other than proven non-submission.
        {
            MaxAttempts++;
        }

        if (AttemptCount >= MaxAttempts && provenRetryAt is null)
        {
            Status = OutboxMessageStatus.Failed;
            FailedAt = now;
        }
        else
        {
            Status = OutboxMessageStatus.Pending;
            // Backoff exponencial: 1m (tentativa 1), 4m (2), 16m (3), 64m (4)...
            var exponent =
                Channel == "sms"
                && MessageType is AppointmentNotificationPlanner.Reminder or BirthdaySchedule.MessageType
                    ? Math.Min(AttemptCount - 1, 3)
                    : AttemptCount - 1;
            NextAttemptAt = provenRetryAt ?? now.AddMinutes(Math.Pow(4, exponent));
        }
    }

    private static string Error(string error)
    {
        return string.IsNullOrWhiteSpace(error)
            ? "Erro desconhecido no envio."
            : error.Trim()[..Math.Min(error.Trim().Length, 2000)];
    }
}
