using System.Data;
using System.Text.Json;
using GabineteFlow.Admin.Core.Persistence;
using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Application.Services;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Domain.Enums;
using GabineteFlow.Domain.Exceptions;
using GabineteFlow.Scheduling.Abstractions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Configuration;
using Npgsql;

namespace GabineteFlow.Infrastructure.Repositories;

public sealed partial class OnlineBookingRepository
{
    public Task<OnlineRequestSlotTarget?> GetProposalSlotTargetAsync(
        Guid clinic,
        Guid appointmentId,
        CancellationToken ct
    ) =>
        db
            .Appointments.AsNoTracking()
            .Where(x => x.ClinicId == clinic && x.Id == appointmentId)
            .Select(x => new OnlineRequestSlotTarget(
                x.ServiceId,
                x.PractitionerId,
                x.EquipmentId,
                x.PendingApproval,
                x.Status,
                x.Origin,
                x.PortalRequestOwnerId != null,
                x.Patient.Active,
                x.Patient.IsAnonymized,
                x.ProposalStatus == AppointmentProposalStatus.Proposed
                    ? x.ProposalExpiresAt
                    : x.OnlineRequestExpiresAt
            ))
            .SingleOrDefaultAsync(ct);

    public async Task<PendingOnlineRequest> ProposeAsync(
        ClinicContext context,
        Guid appointmentId,
        int version,
        DateTimeOffset proposedStart,
        DateTimeOffset now,
        CancellationToken ct
    )
    {
        var utcStart = proposedStart.ToUniversalTime();
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var resources =
            await db
                .Appointments.AsNoTracking()
                .Where(x => x.ClinicId == context.ClinicId && x.Id == appointmentId)
                .Select(x => new
                {
                    x.PractitionerId,
                    x.ServiceId,
                    x.EquipmentId,
                    x.PatientId,
                })
                .SingleOrDefaultAsync(ct)
            ?? throw new NotFoundException();

        // Global lock order: practitioner -> service -> equipment -> staff -> patient.
        await AvailabilityRepository.LockAsync(db, context.ClinicId, resources.PractitionerId, ct);
        await AvailabilityRepository.LockServiceAsync(db, context.ClinicId, resources.ServiceId, ct);
        await AvailabilityRepository.LockEquipmentAsync(db, context.ClinicId, resources.EquipmentId, ct);
        var staff = await StaffConcurrency.ResolveAndLockAsync(
            db,
            context.ClinicId,
            resources.PractitionerId,
            ct
        );
        await AvailabilityRepository.LockPatientAsync(db, context.ClinicId, resources.PatientId, ct);
        now = FreshNow(now);

        var appointment =
            await db.Appointments.SingleOrDefaultAsync(
                x => x.ClinicId == context.ClinicId && x.Id == appointmentId,
                ct
            ) ?? throw new NotFoundException();
        var patient =
            await db
                .Patients.AsNoTracking()
                .SingleOrDefaultAsync(
                    x => x.OrganizationId == appointment.OrganizationId && x.Id == appointment.PatientId,
                    ct
                )
            ?? throw new NotFoundException();

        var effectiveExpiresAt = appointment.EffectiveRequestExpiresAt;
        if (
            (appointment.PendingApproval && effectiveExpiresAt <= now)
            || appointment.ProposalStatus == AppointmentProposalStatus.Expired
        )
            throw new ConflictException(
                "Este pedido expirou. Contacte o cliente para combinar outro horário."
            );
        if (appointment.Version != version)
            throw new StaleVersionException();
        if (
            appointment.Origin != "Online"
            || !appointment.PendingApproval
            || appointment.Status != AppointmentStatus.Scheduled
        )
            throw new ConflictException("Este pedido já não aceita contrapropostas.");
        if (string.IsNullOrWhiteSpace(appointment.PortalRequestOwnerId) || patient.IsAnonymized)
            throw new ConflictException(
                "Apenas pedidos associados à Área de cliente aceitam contrapropostas."
            );
        if (!patient.Active)
            throw new ConflictException("O cliente encontra-se inativo ou anonimizado.");

        var settings = await db
            .OnlineBookingSettings.AsNoTracking()
            .SingleOrDefaultAsync(x => x.ClinicId == context.ClinicId, ct);
        if (settings is null || !settings.Enabled)
            throw new ConflictException("A marcação online não está ativa neste gabinete.");
        if (!settings.ServiceIds.Contains(appointment.ServiceId))
            throw new ConflictException("Este serviço já não está disponível para marcação online.");

        var earliest = now.AddHours(settings.MinNoticeHours);
        var latest = now.AddDays(settings.MaxDaysAhead);
        if (utcStart < earliest || utcStart > latest)
            throw new ConflictException("Esse horário está fora da janela configurada para marcação online.");

        var service = await db
            .Services.AsNoTracking()
            .SingleOrDefaultAsync(
                x => x.ClinicId == context.ClinicId && x.Id == appointment.ServiceId && x.Active,
                ct
            );
        if (service is null)
            throw new ConflictException("Este serviço já não está ativo.");
        if (service.EquipmentId != appointment.EquipmentId)
            throw new ConflictException("A máquina associada a este serviço foi alterada.");
        var utcEnd = utcStart.AddMinutes(service.DurationMinutes);

        await EquipmentBooking.GetCleanupMinutesAsync(db, context.ClinicId, appointment.EquipmentId, ct);
        if (
            !await TeamPractitioners
                .Active(db, context.ClinicId)
                .AnyAsync(x => x.Id == appointment.PractitionerId, ct)
        )
            throw new ConflictException("O profissional já não está disponível para marcação online.");
        if (staff is { Active: false })
            throw new ConflictException("O colaborador está inativo.");
        if (
            !await db.PractitionerAvailability.AnyAsync(
                x =>
                    x.ClinicId == context.ClinicId
                    && x.PractitionerId == appointment.PractitionerId
                    && x.Enforced
                    && x.WindowsJson != "[]",
                ct
            )
        )
            throw new ConflictException("O profissional não tem horário publicado para marcação online.");

        await EnsurePublishedSlotAvailableAsync(context.ClinicId, appointment, utcStart, utcEnd, ct);
        if (
            await db
                .Appointments.AsNoTracking()
                .AnyAsync(
                    x =>
                        !x.PendingApproval
                        && x.OrganizationId == appointment.OrganizationId
                        && x.PatientId == appointment.PatientId
                        && x.Id != appointment.Id
                        && (
                            x.Status == AppointmentStatus.Scheduled
                            || x.Status == AppointmentStatus.Confirmed
                            || x.Status == AppointmentStatus.Completed
                        )
                        && x.StartsAt < utcEnd
                        && x.EndsAt > utcStart,
                    ct
                )
        )
            throw new ConflictException("Este cliente já tem outra marcação neste horário na organização.");

        var isReplacement = appointment.ProposalStatus == AppointmentProposalStatus.Proposed;
        appointment.ProposeAlternative(utcStart, utcEnd, now);
        db.AuditEntries.Add(
            new(
                context.ClinicId,
                context.ActorId,
                isReplacement ? "Appointment.ProposalReplaced" : "Appointment.Proposed",
                appointment.Id,
                now
            )
        );
        try
        {
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw new StaleVersionException();
        }

        var item = await ProjectPendingSingleAsync(context.ClinicId, appointment.Id, ct);
        return (await WithPossibleDuplicatesAsync(context.ClinicId, [item], ct))[0];
    }

    public async Task<PortalBookingRequest> AcceptProposalAsync(
        PublicBookingTarget target,
        string ownerId,
        Guid appointmentId,
        int proposalVersion,
        DateTimeOffset now,
        Func<CancellationToken, Task<bool>> isLicensed,
        CancellationToken ct
    )
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await RequireActiveEstablishmentAsync(target.ClinicId, ct);
        var resources = await db
            .Appointments.AsNoTracking()
            .Where(x =>
                x.ClinicId == target.ClinicId
                && x.OrganizationId == target.OrganizationId
                && x.Id == appointmentId
                && x.Origin == "Online"
            )
            .Select(x => new
            {
                x.PractitionerId,
                x.ServiceId,
                x.EquipmentId,
                x.PatientId,
                x.PortalRequestOwnerId,
            })
            .SingleOrDefaultAsync(ct);
        if (resources is null || resources.PortalRequestOwnerId != ownerId)
            throw new NotFoundException();

        // Global lock order: practitioner -> service -> equipment -> staff -> patient.
        // Never lock the appointment row before the patient lock (anonymization locks patient first).
        await AvailabilityRepository.LockAsync(db, target.ClinicId, resources.PractitionerId, ct);
        await AvailabilityRepository.LockServiceAsync(db, target.ClinicId, resources.ServiceId, ct);
        await AvailabilityRepository.LockEquipmentAsync(db, target.ClinicId, resources.EquipmentId, ct);
        var staff = await StaffConcurrency.ResolveAndLockAsync(
            db,
            target.ClinicId,
            resources.PractitionerId,
            ct
        );
        await AvailabilityRepository.LockPatientAsync(db, target.ClinicId, resources.PatientId, ct);
        now = FreshNow(now);

        // Revalidate ownership, anonymization, license and page state under locks.
        var appointment = await db.Appointments.SingleOrDefaultAsync(
            x =>
                x.ClinicId == target.ClinicId
                && x.OrganizationId == target.OrganizationId
                && x.Id == appointmentId
                && x.Origin == "Online",
            ct
        );
        if (appointment is null || appointment.PortalRequestOwnerId != ownerId)
            throw new NotFoundException();
        var patient = await db
            .Patients.AsNoTracking()
            .SingleOrDefaultAsync(
                x => x.OrganizationId == target.OrganizationId && x.Id == appointment.PatientId,
                ct
            );
        if (patient is null || patient.IsAnonymized)
            throw new NotFoundException();
        if (!await isLicensed(ct))
            throw new NotFoundException();
        var settings = await db
            .OnlineBookingSettings.AsNoTracking()
            .SingleOrDefaultAsync(x => x.ClinicId == target.ClinicId, ct);
        if (settings is null || !settings.Enabled)
            throw new NotFoundException();

        // Idempotent replay for the same owner and proposal version already accepted.
        if (
            appointment.ProposalStatus == AppointmentProposalStatus.Accepted
            && appointment.ProposalVersion == proposalVersion
            && appointment.ProposalActor == "Patient"
            && !appointment.PendingApproval
        )
        {
            var replayed = await ProjectPortalRequestAsync(target, ownerId, appointment.Id, now, ct);
            await transaction.CommitAsync(ct);
            return replayed;
        }

        if (
            !appointment.PendingApproval
            || appointment.Status != AppointmentStatus.Scheduled
            || appointment.ProposalStatus != AppointmentProposalStatus.Proposed
        )
            throw new ConflictException("Esta proposta já não pode ser aceite.");
        if (appointment.ProposalVersion != proposalVersion)
            throw new ConflictException("Esta proposta foi substituída por outra mais recente.");
        if (
            !appointment.ProposedStartsAt.HasValue
            || !appointment.ProposedEndsAt.HasValue
            || !appointment.ProposalExpiresAt.HasValue
        )
            throw new ConflictException("Esta proposta já não pode ser aceite.");
        var proposedStart = appointment.ProposedStartsAt.Value;
        var proposedEnd = appointment.ProposedEndsAt.Value;
        if (appointment.ProposalExpiresAt.Value <= now || proposedStart <= now)
            throw new ConflictException("O prazo desta proposta terminou.");
        if (!patient.Active)
            throw new ConflictException("A ficha do cliente encontra-se inativa.");

        if (!settings.ServiceIds.Contains(appointment.ServiceId))
            throw new ConflictException("Este serviço já não está disponível para marcação online.");
        var service = await db
            .Services.AsNoTracking()
            .SingleOrDefaultAsync(
                x => x.ClinicId == target.ClinicId && x.Id == appointment.ServiceId && x.Active,
                ct
            );
        if (service is null)
            throw new ConflictException("Este serviço já não está ativo.");
        if (service.EquipmentId != appointment.EquipmentId)
            throw new ConflictException("As condições do serviço foram alteradas. Escolha outro horário.");
        if (proposedEnd - proposedStart != TimeSpan.FromMinutes(service.DurationMinutes))
            throw new ConflictException("A duração do serviço foi alterada. Escolha outro horário.");
        var cleanupMinutes = await EquipmentBooking.GetCleanupMinutesAsync(
            db,
            target.ClinicId,
            appointment.EquipmentId,
            ct
        );
        if (
            !await TeamPractitioners
                .Active(db, target.ClinicId)
                .AnyAsync(x => x.Id == appointment.PractitionerId, ct)
        )
            throw new ConflictException("O profissional já não está disponível para marcação online.");
        if (staff is not null)
        {
            if (!staff.Active)
                throw new ConflictException("O colaborador está inativo.");
            appointment.AssignStaff(staff.OrganizationId, staff.Id);
        }
        if (
            !await db.PractitionerAvailability.AnyAsync(
                x =>
                    x.ClinicId == target.ClinicId
                    && x.PractitionerId == appointment.PractitionerId
                    && x.Enforced
                    && x.WindowsJson != "[]",
                ct
            )
        )
            throw new ConflictException("A disponibilidade publicada mudou. Escolha outro horário.");

        await EnsurePublishedSlotAvailableAsync(target.ClinicId, appointment, proposedStart, proposedEnd, ct);

        now = FreshNow(now);
        if (appointment.ProposalExpiresAt.Value <= now || proposedStart <= now)
            throw new ConflictException("O prazo desta proposta terminou.");
        appointment.AcceptProposal(proposalVersion, now);
        appointment.SetEquipmentCleanup(cleanupMinutes);
        if (staff is not null)
        {
            await StaffConcurrency.EnsureAvailableAsync(db, appointment, staff, ct);
            now = FreshNow(now);
            if (appointment.ProposalExpiresAt.Value <= now || proposedStart <= now)
                throw new ConflictException("O prazo desta proposta terminou.");
        }
        db.AuditEntries.Add(
            new(target.ClinicId, ownerId, "Appointment.ProposalAccepted", appointment.Id, now)
        );
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw new ConflictException("Esta proposta foi alterada concorrentemente. Atualize o estado.");
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: "23P01" })
        {
            throw new ConflictException(ProposalConflictMessage(ex));
        }

        // Project while still holding the patient lock so concurrent anonymization cannot race post-commit.
        var accepted = await ProjectPortalRequestAsync(target, ownerId, appointment.Id, now, ct);
        await transaction.CommitAsync(ct);
        return accepted;
    }

    public async Task<PortalBookingRequest> DeclineProposalAsync(
        PublicBookingTarget target,
        string ownerId,
        Guid appointmentId,
        int proposalVersion,
        DateTimeOffset now,
        Func<CancellationToken, Task<bool>> isLicensed,
        CancellationToken ct
    )
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var resources = await db
            .Appointments.AsNoTracking()
            .Where(x =>
                x.ClinicId == target.ClinicId
                && x.OrganizationId == target.OrganizationId
                && x.Id == appointmentId
                && x.Origin == "Online"
            )
            .Select(x => new
            {
                x.PractitionerId,
                x.PatientId,
                x.PortalRequestOwnerId,
            })
            .SingleOrDefaultAsync(ct);
        if (resources is null || resources.PortalRequestOwnerId != ownerId)
            throw new NotFoundException();

        // Global lock order: practitioner -> patient. Never lock the appointment row before patient lock.
        await AvailabilityRepository.LockAsync(db, target.ClinicId, resources.PractitionerId, ct);
        await AvailabilityRepository.LockPatientAsync(db, target.ClinicId, resources.PatientId, ct);
        now = FreshNow(now);

        var appointment = await db
            .Appointments.AsNoTracking()
            .Where(x =>
                x.ClinicId == target.ClinicId
                && x.OrganizationId == target.OrganizationId
                && x.Id == appointmentId
                && x.Origin == "Online"
            )
            .Select(x => new
            {
                x.Id,
                x.PatientId,
                x.PortalRequestOwnerId,
                x.PendingApproval,
                x.Status,
                x.Version,
                x.ProposalStatus,
                x.ProposalVersion,
                x.ProposalExpiresAt,
                x.ProposalActor,
            })
            .SingleOrDefaultAsync(ct);
        if (appointment is null || appointment.PortalRequestOwnerId != ownerId)
            throw new NotFoundException();
        var patient = await db
            .Patients.AsNoTracking()
            .Where(x => x.OrganizationId == target.OrganizationId && x.Id == appointment.PatientId)
            .Select(x => new { x.IsAnonymized })
            .SingleOrDefaultAsync(ct);
        if (patient is null || patient.IsAnonymized)
            throw new NotFoundException();
        if (!await isLicensed(ct))
            throw new NotFoundException();
        var publicAccess = await (
            from settings in db.OnlineBookingSettings.AsNoTracking()
            join profile in db.PublicProfiles.AsNoTracking()
                on settings.ClinicId equals profile.ClinicId
                into profiles
            from profile in profiles.DefaultIfEmpty()
            where
                settings.ClinicId == target.ClinicId
                && (settings.Enabled || (profile != null && profile.PagePublished == true))
            select settings.ClinicId
        ).AnyAsync(ct);
        if (!publicAccess)
            throw new NotFoundException();

        // Idempotent replay only when this owner already declined this exact version.
        if (
            appointment.ProposalStatus == AppointmentProposalStatus.Declined
            && appointment.ProposalVersion == proposalVersion
            && appointment.ProposalActor == "Patient"
            && !appointment.PendingApproval
            && appointment.Status == AppointmentStatus.Cancelled
        )
        {
            var replayed = await ProjectPortalRequestAsync(target, ownerId, appointment.Id, now, ct);
            await transaction.CommitAsync(ct);
            return replayed;
        }

        if (
            !appointment.PendingApproval
            || appointment.Status != AppointmentStatus.Scheduled
            || appointment.ProposalStatus != AppointmentProposalStatus.Proposed
        )
            throw new ConflictException("Esta proposta já não pode ser recusada.");
        if (appointment.ProposalVersion != proposalVersion)
            throw new ConflictException("Esta proposta foi substituída por outra mais recente.");
        now = FreshNow(now);
        if (!appointment.ProposalExpiresAt.HasValue || appointment.ProposalExpiresAt.Value <= now)
            throw new ConflictException("O prazo desta proposta terminou.");

        // Conditional bulk update avoids EF cancellation notification hooks and arbitrates expiry races.
        var updated = await db
            .Appointments.Where(x =>
                x.ClinicId == target.ClinicId
                && x.OrganizationId == target.OrganizationId
                && x.Id == appointmentId
                && x.PortalRequestOwnerId == ownerId
                && x.PendingApproval
                && x.Status == AppointmentStatus.Scheduled
                && x.ProposalStatus == AppointmentProposalStatus.Proposed
                && x.ProposalVersion == proposalVersion
                && x.ProposalExpiresAt > now
                && x.Version == appointment.Version
            )
            .ExecuteUpdateAsync(
                set =>
                    set.SetProperty(x => x.PendingApproval, false)
                        .SetProperty(x => x.Status, AppointmentStatus.Cancelled)
                        .SetProperty(x => x.ProposalStatus, AppointmentProposalStatus.Declined)
                        .SetProperty(x => x.ProposalActor, "Patient")
                        .SetProperty(x => x.Version, x => x.Version + 1),
                ct
            );
        if (updated != 1)
            throw new ConflictException("Esta proposta foi alterada concorrentemente ou expirou.");

        db.AuditEntries.Add(
            new(target.ClinicId, ownerId, "Appointment.ProposalDeclined", appointmentId, now)
        );
        await db.SaveChangesAsync(ct);
        // Project while still holding the patient lock so concurrent anonymization cannot race post-commit.
        var declined = await ProjectPortalRequestAsync(target, ownerId, appointmentId, now, ct);
        await transaction.CommitAsync(ct);
        return declined;
    }

    private async Task EnsurePublishedSlotAvailableAsync(
        Guid clinic,
        Appointment appointment,
        DateTimeOffset start,
        DateTimeOffset end,
        CancellationToken ct
    )
    {
        SlotSearchResult result;
        try
        {
            result = await Slots.SearchForAppointmentAsync(
                clinic,
                appointment,
                start,
                end,
                OnlineBookingService.StepMinutes,
                ct
            );
        }
        catch (NotFoundException)
        {
            throw new ConflictException("Este horário deixou de estar disponível. Escolha outro.");
        }
        if (!result.Items.Any(slot => slot.StartsAt == start && slot.EndsAt == end))
            throw new ConflictException("Esse horário acabou de ser ocupado ou deixou de estar disponível.");
    }

    private static string ProposalConflictMessage(DbUpdateException exception) =>
        (exception.InnerException as PostgresException)?.ConstraintName switch
        {
            "appointment_patient_overlap" =>
                "Já tem outra marcação neste horário na organização. Escolha outro horário.",
            "appointment_practitioner_overlap" or "appointment_staff_overlap" =>
                "Este horário acabou de ser ocupado. Escolha outro horário.",
            "appointment_equipment_overlap" => "A máquina deste serviço já está ocupada neste horário.",
            _ => "Este horário acabou de ser ocupado. Escolha outro horário.",
        };
}
