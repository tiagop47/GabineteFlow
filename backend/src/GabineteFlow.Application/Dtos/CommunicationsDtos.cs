namespace GabineteFlow.Application.Dtos;

public sealed record CommunicationsPreviewContextDto(
    string NomePaciente,
    string EmailPaciente,
    string TelefonePaciente,
    string Servico,
    string Profissional,
    string NomeGabinete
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
