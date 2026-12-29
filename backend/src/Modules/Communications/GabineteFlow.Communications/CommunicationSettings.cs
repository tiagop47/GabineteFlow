using System.Text.RegularExpressions;
using GabineteFlow.Domain;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Domain.Exceptions;

namespace GabineteFlow.Communications;

/// <summary>What one clinic sends automatically, through which channels and with which templates.
/// Everything starts switched off: a clinic opts in deliberately.</summary>
internal sealed partial class CommunicationSettings : ClinicEntity
{
    private CommunicationSettings() { }

    public CommunicationSettings(Guid clinicId, DateTimeOffset now)
        : base(clinicId)
    {
        UpdatedAt = now.ToUniversalTime();
    }

    public bool SmsEnabled { get; private set; }
    public bool EmailEnabled { get; private set; }
    public bool BirthdaySmsEnabled { get; private set; } = true;
    public DateTimeOffset? BirthdayCheckedAt { get; private set; }
    public string? BirthdayLastResult { get; private set; }

    /// <summary>uSendit originator: alphanumeric up to 11 characters or numeric up to 16 digits (API spec 5.2.3).</summary>
    public string? SmsSender { get; private set; }

    public Guid? ConfirmationTemplateId { get; private set; }
    public Guid? ReminderTemplateId { get; private set; }
    public int ReminderHoursBefore { get; private set; } = 24;
    public Guid? RescheduleTemplateId { get; private set; }
    public Guid? CancellationTemplateId { get; private set; }

    /// <summary>Local window where promotional messages are never sent (transactional ones are).</summary>
    public TimeOnly? QuietHoursStart { get; private set; }

    public TimeOnly? QuietHoursEnd { get; private set; }
    public DateTimeOffset UpdatedAt { get; private set; }
    public int Version { get; private set; } = 1;

    public QuietHours? QuietHours =>
        QuietHoursStart is { } start && QuietHoursEnd is { } end ? new QuietHours(start, end) : null;

    public void Change(
        bool smsEnabled,
        bool emailEnabled,
        string? smsSender,
        Guid? confirmationTemplateId,
        Guid? reminderTemplateId,
        int reminderHoursBefore,
        Guid? rescheduleTemplateId,
        Guid? cancellationTemplateId,
        TimeOnly? quietHoursStart,
        TimeOnly? quietHoursEnd,
        DateTimeOffset now,
        bool birthdaySmsEnabled = true
    )
    {
        var sender = Rules.Optional(smsSender, 16, "Remetente SMS");
        if (sender is not null && !SenderPattern().IsMatch(sender))
        {
            throw new DomainException("Remetente SMS: até 11 letras/números ou até 16 dígitos.");
        }

        if (smsEnabled && sender is null)
        {
            throw new DomainException("Indique o remetente SMS antes de ativar o canal.");
        }

        if (reminderHoursBefore is < 1 or > 72)
        {
            throw new DomainException("O lembrete deve ser enviado entre 1 e 72 horas antes da consulta.");
        }

        if (quietHoursStart.HasValue != quietHoursEnd.HasValue)
        {
            throw new DomainException("Indique o início e o fim do período de silêncio.");
        }

        if (quietHoursStart is { } s && quietHoursEnd is { } e)
        {
            _ = new QuietHours(s, e);
        }

        SmsEnabled = smsEnabled;
        EmailEnabled = emailEnabled;
        BirthdaySmsEnabled = birthdaySmsEnabled;
        SmsSender = sender;
        ConfirmationTemplateId = confirmationTemplateId;
        ReminderTemplateId = reminderTemplateId;
        ReminderHoursBefore = reminderHoursBefore;
        RescheduleTemplateId = rescheduleTemplateId;
        CancellationTemplateId = cancellationTemplateId;
        QuietHoursStart = quietHoursStart;
        QuietHoursEnd = quietHoursEnd;
        UpdatedAt = now.ToUniversalTime();
        Version++;
    }

    public bool ChannelEnabled(CommunicationChannel channel)
    {
        return channel == CommunicationChannel.Sms ? SmsEnabled : EmailEnabled;
    }

    [GeneratedRegex("^(?:[A-Za-z0-9]{1,11}|[0-9]{1,16})$")]
    private static partial Regex SenderPattern();
}
