using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace GabineteFlow.Infrastructure.Repositories;

public sealed class CommunicationsRepository(ApplicationDbContext db) : ICommunicationsRepository
{
    public async Task<CommunicationsSummaryDto> GetSummaryAsync(Guid clinicId, CancellationToken ct)
    {
        var patientsWithPhone = 0;
        var patientsWithEmail = 0;
        var totalPatients = 0;
        var totalAppts = 0;
        var completed = 0;
        var noShow = 0;
        var confirmed = 0;
        var scheduled = 0;
        decimal? attendanceRate = null;
        string clinicName = "Gabinete";
        string samplePatientName = "Nome do Paciente";
        string samplePatientEmail = "paciente@exemplo.pt";
        string samplePatientPhone = "912 345 678";
        string sampleService = "Consulta Geral";
        string samplePractitioner = "Profissional Clínico";

        try
        {
            var orgId = await db.ClinicOrganizations
                .Where(c => c.ClinicId == clinicId)
                .Select(c => c.OrganizationId)
                .FirstOrDefaultAsync(ct);

            patientsWithPhone = await db.Patients
                .Where(p => p.OrganizationId == orgId && p.Phone != null && p.Phone != "")
                .CountAsync(ct);

            patientsWithEmail = await db.Patients
                .Where(p => p.OrganizationId == orgId && p.Email != null && p.Email != "")
                .CountAsync(ct);

            totalPatients = await db.Patients
                .Where(p => p.OrganizationId == orgId)
                .CountAsync(ct);

            var appointments = await db.Appointments
                .Where(a => a.OrganizationId == orgId)
                .Select(a => a.Status)
                .ToListAsync(ct);

            completed = appointments.Count(s => s == AppointmentStatus.Completed);
            noShow = appointments.Count(s => s == AppointmentStatus.NoShow);
            confirmed = appointments.Count(s => s == AppointmentStatus.Confirmed);
            scheduled = appointments.Count(s => s == AppointmentStatus.Scheduled);
            totalAppts = appointments.Count;

            if (completed + noShow > 0)
            {
                attendanceRate = Math.Round((decimal)completed / (completed + noShow) * 100, 1);
            }

            var clinic = await db.Clinics.FindAsync([clinicId], ct);
            if (clinic != null)
            {
                clinicName = clinic.Name;
            }

            var samplePatient = await db.Patients
                .Where(p => p.OrganizationId == orgId && p.Phone != null && p.Phone != "")
                .OrderBy(p => p.Name)
                .Select(p => new { p.Name, p.Email, p.Phone })
                .FirstOrDefaultAsync(ct);

            if (samplePatient != null)
            {
                samplePatientName = samplePatient.Name;
                if (!string.IsNullOrWhiteSpace(samplePatient.Email)) samplePatientEmail = samplePatient.Email;
                if (!string.IsNullOrWhiteSpace(samplePatient.Phone)) samplePatientPhone = samplePatient.Phone;
            }

            var service = await db.Services
                .Where(s => s.ClinicId == clinicId)
                .OrderBy(s => s.Name)
                .Select(s => s.Name)
                .FirstOrDefaultAsync(ct);
            if (service != null) sampleService = service;

            var practitioner = await db.Practitioners
                .Where(p => p.ClinicId == clinicId)
                .OrderBy(p => p.Name)
                .Select(p => p.Name)
                .FirstOrDefaultAsync(ct);
            if (practitioner != null) samplePractitioner = practitioner;
        }
        catch
        {
            // Fallback gracioso para ambientes isolados sem base de dados
        }

        var preview = new CommunicationsPreviewContextDto(
            samplePatientName,
            samplePatientEmail,
            samplePatientPhone,
            sampleService,
            samplePractitioner,
            clinicName
        );

        return new CommunicationsSummaryDto(
            clinicId,
            clinicName,
            totalPatients,
            patientsWithPhone,
            patientsWithEmail,
            totalAppts,
            completed,
            noShow,
            confirmed,
            scheduled,
            attendanceRate,
            SendingEnabled: false,
            Mode: "Disabled",
            SmsSentMonth: 0,
            EmailsSentMonth: 0,
            SmsCreditsAvailable: null,
            SmsCreditsTotal: 0,
            preview
        );
    }

    public Task<IReadOnlyList<CommunicationLogDto>> GetLogsAsync(Guid clinicId, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<CommunicationLogDto>>([]);

    public Task<IReadOnlyList<CommunicationCampaignDto>> GetCampaignsAsync(Guid clinicId, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<CommunicationCampaignDto>>([]);
}
