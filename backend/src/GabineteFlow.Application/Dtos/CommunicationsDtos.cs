namespace GabineteFlow.Application.Dtos;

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
    string Mode,
    int SmsSentMonth,
    int EmailsSentMonth,
    int? SmsCreditsAvailable,
    int SmsCreditsTotal,
    CommunicationsPreviewContextDto PreviewContext
);

public sealed record CommunicationLogDto(
    Guid Id,
    DateTimeOffset SentAt,
    string RecipientName,
    string RecipientContact,
    string Channel,
    string Type,
    string Status
);

public sealed record CommunicationCampaignDto(
    Guid Id,
    string Title,
    string Segment,
    string Channel,
    int AudienceCount,
    DateTimeOffset? SentDate,
    string Status
);

public sealed record SendTestMessageRequest(string Channel, string Recipient, string Message);

public sealed record OutboxMessageDto(
    Guid Id,
    Guid ClinicId,
    Guid OrganizationId,
    string Channel,
    string Recipient,
    string? RecipientName,
    string? Subject,
    string Content,
    string EventKey,
    string MessageType,
    string Status,
    int AttemptCount,
    DateTimeOffset CreatedAt,
    DateTimeOffset? DeliveredAt,
    string? LastError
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
    int Version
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
    int Version
);
