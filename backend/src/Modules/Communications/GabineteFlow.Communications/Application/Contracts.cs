using Microsoft.EntityFrameworkCore;

namespace GabineteFlow.Communications;

// ---------------------------------------------------------------------------------------------------
// Public surface of the communications module. Everything else in this assembly is internal.
// ---------------------------------------------------------------------------------------------------

/// <summary>Host port: the application's DbContext. Templates, settings, outbox and preferences live in the
/// same database and transaction as appointments, so appointment changes and their notifications commit together.</summary>
public interface ICommunicationsDatabase
{
    DbContext Context { get; }
}

/// <summary>Host port: whether an organization has the paid "Communications" module.</summary>
public interface ICommunicationsLicensing
{
    Task<bool> IsLicensedAsync(Guid organizationId, CancellationToken ct);
    Task<bool> IsChannelLicensedAsync(Guid organizationId, string channel, CancellationToken ct);
}

/// <summary>Which host composes the module: the clinic API runs everything; the Admin panel only manages credits.</summary>
public enum CommunicationsHost
{
    Api,
    Admin,
}

/// <summary>Dashboard of one clinic: real counts, sending status and SMS credits.</summary>
public interface ICommunicationsService
{
    Task<CommunicationsSummaryDto> GetSummaryAsync(Guid clinicId, CancellationToken ct);
    Task<SmsBalanceView> RefreshSmsBalanceAsync(Guid clinicId, CancellationToken ct);
    Task<SmsBalanceView> GetSmsBalanceAsync(Guid clinicId, CancellationToken ct);
    Task<IReadOnlyList<CommunicationLogDto>> GetLogsAsync(Guid clinicId, CancellationToken ct);
    Task<CommunicationsHealthDto> GetHealthAsync(Guid clinicId, CancellationToken ct);
}

public interface IMessageTemplateService
{
    Task<IReadOnlyList<MessageTemplateView>> ListAsync(Guid clinicId, CancellationToken ct);

    Task<MessageTemplateView> CreateAsync(
        Guid clinicId,
        string actorId,
        SaveMessageTemplate request,
        Guid? requestId,
        CancellationToken ct
    );

    Task<MessageTemplateView> UpdateAsync(
        Guid clinicId,
        string actorId,
        Guid id,
        SaveMessageTemplate request,
        CancellationToken ct
    );
}

public interface ICommunicationSettingsService
{
    Task<CommunicationSettingsView> GetAsync(Guid clinicId, CancellationToken ct);

    Task<CommunicationSettingsView> SaveAsync(
        Guid clinicId,
        string actorId,
        SaveCommunicationSettings request,
        CancellationToken ct
    );
}

/// <summary>What each patient authorized (transactional per channel, promotional consent per channel).</summary>
public interface IRecipientPreferencesService
{
    Task<PatientCommunicationPreferences> GetAsync(Guid organizationId, Guid patientId, CancellationToken ct);

    Task<PatientCommunicationPreferences> UpdateAsync(
        Guid clinicId,
        string actorId,
        Guid organizationId,
        Guid patientId,
        UpdatePatientCommunicationPreferences request,
        CancellationToken ct
    );

    /// <summary>Withdraws every authorization (erasure). Tracked in the shared DbContext and saved by the caller's
    /// SaveChanges, so it commits together with the anonymization.</summary>
    Task WithdrawAllAsync(Guid organizationId, Guid patientId, string actorId, CancellationToken ct);

    /// <summary>Records promotional consent per channel (null keeps the channel) inside the caller's open
    /// transaction, with an atomic upsert that preserves transactional and birthday choices. Each changed channel is
    /// audited as Granted/Revoked with <paramref name="actorId"/>; the caller's SaveChanges commits the audit.</summary>
    Task ApplyPromotionalConsentAsync(
        Guid clinicId,
        string actorId,
        Guid organizationId,
        Guid patientId,
        bool? promotionalSms,
        bool? promotionalEmail,
        CancellationToken ct
    );
}

/// <summary>Erases message copies in the caller's anonymization transaction, retaining delivery evidence.</summary>
public interface ICommunicationPrivacyService
{
    Task ErasePatientMessagesAsync(Guid organizationId, Guid patientId, CancellationToken ct);
}

/// <summary>Platform operator: SMS credits of each organization (drawn from the platform's uSendit account).</summary>
public interface ISmsCreditAdministration
{
    Task<IReadOnlyList<SmsWalletView>> ListAsync(CancellationToken ct);
    Task<IReadOnlyList<SmsLedgerView>> LedgerAsync(Guid organizationId, int take, CancellationToken ct);

    /// <summary>Positive assigns, negative withdraws; a reason is mandatory. Returns the new balance.</summary>
    Task<int> AdjustAsync(
        string actorId,
        Guid organizationId,
        int amount,
        string reason,
        Guid requestId,
        CancellationToken ct
    );

    Task<int?> BalanceAsync(Guid organizationId, CancellationToken ct);
}

/// <summary>Real records used to preview a message; null when the clinic has none (never invented values).</summary>
public sealed record CommunicationsPreviewContextDto(
    string? NomePaciente,
    string? EmailPaciente,
    string? TelefonePaciente,
    string? Servico,
    string? Profissional,
    string NomeGabinete
);

public sealed record MessageTemplateView(
    Guid Id,
    string Name,
    string Channel,
    string? Subject,
    string Body,
    bool Active,
    int Version,
    DateTimeOffset UpdatedAt
);

public sealed record SaveMessageTemplate(
    string Name,
    string Channel,
    string? Subject,
    string Body,
    bool Active = true,
    int Version = 0
);

public sealed record CommunicationsSummaryDto(
    Guid ClinicId,
    string ClinicName,
    int TotalPatients,
    int PatientsWithPhone,
    int PatientsWithEmail,
    int TotalAppointments,
    int CompletedAppointments,
    int NoShowAppointments,
    int ConfirmedAppointments,
    int ScheduledAppointments,
    decimal? AttendanceRate,
    bool SendingEnabled,
    /// <summary>Communications:Delivery:Mode: Off, Sandbox or Live.</summary>
    string Mode,
    int SmsSentMonth,
    int EmailsSentMonth,
    int? SmsCreditsAvailable,
    int? SmsCreditsTotal,
    CommunicationsPreviewContextDto PreviewContext,
    IReadOnlyList<DeliveryChannelStatus>? Channels = null,
    /// <summary>The credit figure is the provider's own balance (uSendit), not the platform wallet.</summary>
    bool SmsCreditsFromProvider = false,
    DateTimeOffset? SmsBalanceReadAt = null,
    DateTimeOffset? SmsBalanceCheckedAt = null,
    string SmsBalanceStatus = "desconhecido",
    string? SmsBalanceMessage = null,
    bool RefreshInProgress = false,
    DateTimeOffset? NextRefreshAt = null
);

public sealed record SmsBalanceView(
    int? SmsCreditsAvailable,
    DateTimeOffset? SmsBalanceReadAt,
    DateTimeOffset? SmsBalanceCheckedAt,
    string SmsBalanceStatus,
    string? SmsBalanceMessage,
    bool RefreshDeferred = false,
    bool RefreshInProgress = false,
    DateTimeOffset? NextRefreshAt = null
);

/// <summary>What one channel still needs before it can send: names of settings to configure, never their values.</summary>
public sealed record DeliveryChannelStatus(string Channel, bool Ready, IReadOnlyList<string> Missing);

/// <summary>What the clinic needs to know before patients are affected. Read from the database only: this
/// never calls a provider, and an empty warning list means nothing needs attention.</summary>
public sealed record CommunicationsHealthDto(
    string Mode,
    bool SendingEnabled,
    int? SmsCredits,
    DateTimeOffset? SmsCreditsReadAt,
    int LowCreditsThreshold,
    int OverdueMessages,
    int UnknownMessages,
    int FailedLast24Hours,
    IReadOnlyList<CommunicationFailureCount> RecentFailures,
    IReadOnlyList<string> Warnings
);

public sealed record CommunicationFailureCount(string Reason, int Count);

public sealed record CommunicationLogDto(
    Guid Id,
    DateTimeOffset SentAt,
    string RecipientName,
    string RecipientContact,
    string Channel,
    string Type,
    string Status
);

/// <summary>Automatic communications of one clinic. <see cref="Saved"/> is false while the clinic never configured
/// them: every channel and event is off.</summary>
public sealed record CommunicationSettingsView(
    bool Saved,
    bool SmsEnabled,
    bool EmailEnabled,
    string? SmsSender,
    Guid? ConfirmationTemplateId,
    Guid? ReminderTemplateId,
    int ReminderHoursBefore,
    Guid? RescheduleTemplateId,
    Guid? CancellationTemplateId,
    TimeOnly? QuietHoursStart,
    TimeOnly? QuietHoursEnd,
    int Version,
    bool BirthdaySmsEnabled = true,
    DateTimeOffset? BirthdayCheckedAt = null,
    string? BirthdayLastResult = null
);

public sealed record SaveCommunicationSettings(
    bool SmsEnabled,
    bool EmailEnabled,
    string? SmsSender,
    Guid? ConfirmationTemplateId,
    Guid? ReminderTemplateId,
    int ReminderHoursBefore,
    Guid? RescheduleTemplateId,
    Guid? CancellationTemplateId,
    TimeOnly? QuietHoursStart,
    TimeOnly? QuietHoursEnd,
    int Version,
    bool? BirthdaySmsEnabled = null
);

public sealed record PatientCommunicationPreferences(
    bool TransactionalSmsAllowed,
    bool TransactionalEmailAllowed,
    bool PromotionalSmsConsent,
    bool PromotionalEmailConsent,
    DateTimeOffset? UpdatedAt,
    string? UpdatedBy,
    int Version,
    bool BirthdaySmsAllowed = true
);

public sealed record UpdatePatientCommunicationPreferences(
    bool TransactionalSmsAllowed,
    bool TransactionalEmailAllowed,
    bool PromotionalSmsConsent,
    bool PromotionalEmailConsent,
    int Version,
    bool? BirthdaySmsAllowed = null
);

public sealed record SmsWalletView(Guid OrganizationId, int Balance, DateTimeOffset? UpdatedAt);

public enum SmsLedgerKind
{
    /// <summary>Credits assigned by the platform operator.</summary>
    Credit,

    /// <summary>Credits withdrawn by the platform operator.</summary>
    Debit,

    /// <summary>Estimate taken before a send.</summary>
    Reserve,

    /// <summary>Reservation returned: the message certainly did not leave.</summary>
    Refund,

    /// <summary>Difference between the estimate and what the provider charged.</summary>
    Settle,
}

public sealed record SmsLedgerView(
    DateTimeOffset At,
    SmsLedgerKind Kind,
    int Amount,
    int BalanceAfter,
    string Reason,
    Guid? MessageId,
    string ActorId
);
