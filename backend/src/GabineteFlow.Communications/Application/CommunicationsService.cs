using GabineteFlow.Domain.Entities;
using GabineteFlow.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace GabineteFlow.Communications;

/// <summary>Dashboard of one clinic. Every figure comes from the database: a clinic without patients sees nulls,
/// and a database failure surfaces as an error instead of a page of zeros.</summary>
internal sealed class CommunicationsService(
    ICommunicationsDatabase database,
    IDeliveryGate gate,
    ISmsCredits? credits = null,
    DeliveryConfiguration? delivery = null,
    SmsAccountConfiguration? accountConfiguration = null,
    ISmsAccountSource? accountSource = null
) : ICommunicationsService
{
    private DbContext Db => database.Context;

    public async Task<CommunicationsSummaryDto> GetSummaryAsync(Guid clinicId, CancellationToken ct)
    {
        var orgId = await OrganizationAsync(clinicId, ct);
        var patients = Db.Set<Patient>().Where(p => p.OrganizationId == orgId);
        var totalPatients = await patients.CountAsync(ct);
        var patientsWithPhone = await patients.CountAsync(p => p.Phone != null && p.Phone != "", ct);
        var patientsWithEmail = await patients.CountAsync(p => p.Email != null && p.Email != "", ct);

        var byStatus = await Db.Set<Appointment>()
            .Where(a => a.OrganizationId == orgId)
            .GroupBy(a => a.Status)
            .Select(g => new { Status = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.Status, x => x.Count, ct);
        int Count(AppointmentStatus status) => byStatus.GetValueOrDefault(status);
        var completed = Count(AppointmentStatus.Completed);
        var noShow = Count(AppointmentStatus.NoShow);
        decimal? attendanceRate =
            completed + noShow > 0 ? Math.Round((decimal)completed / (completed + noShow) * 100, 1) : null;

        var clinicName = await Db.Set<Clinic>()
            .Where(c => c.Id == clinicId)
            .Select(c => c.Name)
            .SingleAsync(ct);
        var samplePatient = await patients
            .Where(p => p.Phone != null && p.Phone != "")
            .OrderBy(p => p.Name)
            .Select(p => new
            {
                p.Name,
                p.Email,
                p.Phone,
            })
            .FirstOrDefaultAsync(ct);
        var sampleService = await Db.Set<Service>()
            .Where(s => s.ClinicId == clinicId)
            .OrderBy(s => s.Name)
            .Select(s => s.Name)
            .FirstOrDefaultAsync(ct);
        var samplePractitioner = await Db.Set<Practitioner>()
            .Where(p => p.ClinicId == clinicId)
            .OrderBy(p => p.Name)
            .Select(p => p.Name)
            .FirstOrDefaultAsync(ct);

        var now = DateTimeOffset.UtcNow;
        var startOfMonth = new DateTimeOffset(now.Year, now.Month, 1, 0, 0, 0, TimeSpan.Zero);
        // Sent = accepted by the provider; a delivery report may later confirm it as delivered.
        var sent = Db.Set<OutboxMessage>()
            .Where(m =>
                m.OrganizationId == orgId
                && (m.Status == OutboxMessageStatus.Accepted || m.Status == OutboxMessageStatus.Delivered)
                && (m.AcceptedAt ?? m.DeliveredAt) >= startOfMonth
            );
        var smsSentMonth = await sent.CountAsync(m => m.Channel == "sms", ct);
        var emailsSentMonth = await sent.CountAsync(m => m.Channel == "email", ct);

        var preview = new CommunicationsPreviewContextDto(
            samplePatient?.Name,
            string.IsNullOrWhiteSpace(samplePatient?.Email) ? null : samplePatient.Email,
            samplePatient?.Phone,
            sampleService,
            samplePractitioner,
            clinicName
        );
        var accountSettings = accountSource is null ? null : await accountSource.LoadAsync(orgId, ct);
        using var account = accountConfiguration?.Begin(accountSettings);
        var sendingEnabled = gate.SendingEnabled;

        return new CommunicationsSummaryDto(
            clinicId,
            clinicName,
            totalPatients,
            patientsWithPhone,
            patientsWithEmail,
            byStatus.Values.Sum(),
            completed,
            noShow,
            Count(AppointmentStatus.Confirmed),
            Count(AppointmentStatus.Scheduled),
            attendanceRate,
            sendingEnabled,
            (delivery?.Mode ?? (sendingEnabled ? DeliveryMode.Live : DeliveryMode.Off)).ToString(),
            smsSentMonth,
            emailsSentMonth,
            // Internal SMS credits of the organization (Admin › Créditos SMS); null without a wallet.
            SmsCreditsAvailable: credits is null || accountConfiguration is { ProviderBalance: true }
                ? null
                : await credits.BalanceAsync(orgId, ct),
            // No verified provider plafond is available; zero would falsely claim a known value.
            SmsCreditsTotal: null,
            preview,
            // Readiness per channel, so the clinic sees exactly which setting is still missing.
            delivery is null
                ? null
                : [Status(delivery.Sms), Status(delivery.Email)]
        );
    }

    private static DeliveryChannelStatus Status(ChannelReadiness channel) =>
        new(channel.Channel, channel.Ready, channel.Missing);

    public async Task<IReadOnlyList<CommunicationLogDto>> GetLogsAsync(Guid clinicId, CancellationToken ct)
    {
        var orgId = await OrganizationAsync(clinicId, ct);
        return await Db.Set<OutboxMessage>()
            .Where(m => m.OrganizationId == orgId)
            .OrderByDescending(m => m.CreatedAt)
            .Take(50)
            .Select(m => new CommunicationLogDto(
                m.Id,
                m.DeliveredAt ?? m.AcceptedAt ?? m.CreatedAt,
                m.RecipientName ?? m.Recipient,
                m.Recipient,
                m.Channel,
                m.MessageType,
                m.Status.ToString()
            ))
            .ToListAsync(ct);
    }

    private Task<Guid> OrganizationAsync(Guid clinicId, CancellationToken ct) =>
        Db.Set<ClinicOrganization>()
            .Where(c => c.ClinicId == clinicId)
            .Select(c => c.OrganizationId)
            .FirstOrDefaultAsync(ct);
}
