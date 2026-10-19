using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace GabineteFlow.Infrastructure.Repositories;

public sealed class CommunicationsRepository(ApplicationDbContext db) : ICommunicationsRepository
{
    public async Task<Guid> GetOrganizationIdAsync(Guid clinicId, CancellationToken ct)
    {
        return await db
            .ClinicOrganizations.Where(c => c.ClinicId == clinicId)
            .Select(c => c.OrganizationId)
            .FirstOrDefaultAsync(ct);
    }

    // Every figure comes from the database. No sample values: a clinic without patients sees nulls,
    // and a database failure surfaces as an error instead of a page of zeros.
    public async Task<CommunicationsSummaryDto> GetSummaryAsync(Guid clinicId, CancellationToken ct)
    {
        var orgId = await GetOrganizationIdAsync(clinicId, ct);
        var patients = db.Patients.Where(p => p.OrganizationId == orgId);
        var totalPatients = await patients.CountAsync(ct);
        var patientsWithPhone = await patients.CountAsync(p => p.Phone != null && p.Phone != "", ct);
        var patientsWithEmail = await patients.CountAsync(p => p.Email != null && p.Email != "", ct);

        var byStatus = await db
            .Appointments.Where(a => a.OrganizationId == orgId)
            .GroupBy(a => a.Status)
            .Select(g => new { Status = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.Status, x => x.Count, ct);
        int Count(AppointmentStatus status) => byStatus.GetValueOrDefault(status);
        var completed = Count(AppointmentStatus.Completed);
        var noShow = Count(AppointmentStatus.NoShow);
        decimal? attendanceRate =
            completed + noShow > 0 ? Math.Round((decimal)completed / (completed + noShow) * 100, 1) : null;

        var clinicName = await db.Clinics.Where(c => c.Id == clinicId).Select(c => c.Name).SingleAsync(ct);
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
        var sampleService = await db
            .Services.Where(s => s.ClinicId == clinicId)
            .OrderBy(s => s.Name)
            .Select(s => s.Name)
            .FirstOrDefaultAsync(ct);
        var samplePractitioner = await db
            .Practitioners.Where(p => p.ClinicId == clinicId)
            .OrderBy(p => p.Name)
            .Select(p => p.Name)
            .FirstOrDefaultAsync(ct);

        var now = DateTimeOffset.UtcNow;
        var startOfMonth = new DateTimeOffset(now.Year, now.Month, 1, 0, 0, 0, TimeSpan.Zero);
        // Sent = accepted by the provider; a delivery report may later confirm it as delivered.
        var delivered = db.OutboxMessages.Where(m =>
            m.OrganizationId == orgId
            && (m.Status == OutboxMessageStatus.Accepted || m.Status == OutboxMessageStatus.Delivered)
            && (m.AcceptedAt ?? m.DeliveredAt) >= startOfMonth
        );
        var smsSentMonth = await delivered.CountAsync(m => m.Channel == "sms", ct);
        var emailsSentMonth = await delivered.CountAsync(m => m.Channel == "email", ct);

        var preview = new CommunicationsPreviewContextDto(
            samplePatient?.Name,
            string.IsNullOrWhiteSpace(samplePatient?.Email) ? null : samplePatient.Email,
            samplePatient?.Phone,
            sampleService,
            samplePractitioner,
            clinicName
        );
        var sendingEnabled = CommunicationDeliveryPolicy.SendingEnabled;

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
            sendingEnabled ? "Active" : "Disabled",
            smsSentMonth,
            emailsSentMonth,
            SmsCreditsAvailable: null,
            SmsCreditsTotal: 0,
            preview
        );
    }

    public async Task<IReadOnlyList<CommunicationLogDto>> GetLogsAsync(Guid clinicId, CancellationToken ct)
    {
        var orgId = await GetOrganizationIdAsync(clinicId, ct);
        return await db
            .OutboxMessages.Where(m => m.OrganizationId == orgId)
            .OrderByDescending(m => m.CreatedAt)
            .Take(50)
            .Select(m => new CommunicationLogDto(
                m.Id,
                m.DeliveredAt ?? m.CreatedAt,
                m.RecipientName ?? m.Recipient,
                m.Recipient,
                m.Channel,
                m.MessageType,
                m.Status.ToString()
            ))
            .ToListAsync(ct);
    }

    public Task<IReadOnlyList<CommunicationCampaignDto>> GetCampaignsAsync(
        Guid clinicId,
        CancellationToken ct
    ) => Task.FromResult<IReadOnlyList<CommunicationCampaignDto>>([]);

    public async Task<OutboxMessageDto> EnqueueAsync(
        Guid clinicId,
        Guid organizationId,
        string channel,
        string recipient,
        string? recipientName,
        string? subject,
        string content,
        string eventKey,
        string? messageType,
        CancellationToken ct
    )
    {
        if (!CommunicationDeliveryPolicy.SendingEnabled)
            throw new CommunicationDeliveryDisabledException();
        var message = OutboxMessage.Create(
            clinicId,
            organizationId,
            channel,
            recipient,
            recipientName,
            subject,
            content,
            eventKey,
            messageType
        );

        db.OutboxMessages.Add(message);
        await db.SaveChangesAsync(ct);

        return new OutboxMessageDto(
            message.Id,
            message.ClinicId,
            message.OrganizationId,
            message.Channel,
            message.Recipient,
            message.RecipientName,
            message.Subject,
            message.Content,
            message.EventKey,
            message.MessageType,
            message.Status.ToString(),
            message.AttemptCount,
            message.CreatedAt,
            message.DeliveredAt,
            message.LastError
        );
    }
}
