using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Domain;
using GabineteFlow.Domain.Enums;
using GabineteFlow.Domain.Exceptions;
using GabineteFlow.Scheduling.Abstractions;
using GabineteFlow.Scheduling.Services;

namespace GabineteFlow.Application.Services;

public sealed class OnlineBookingRequestsService(
    IOnlineBookingRepository booking,
    IAppointmentApplication appointments,
    ISlotRepository slots,
    TimeProvider clock
)
{
    public Task<IReadOnlyList<PendingOnlineRequest>> ListPendingAsync(Guid clinic, CancellationToken ct)
    {
        return booking.ListPendingAsync(clinic, clock.GetUtcNow(), ct);
    }

    public Task<PortalBookingRequests> ListPortalRequestsAsync(
        PublicBookingTarget target,
        string ownerId,
        int page,
        CancellationToken ct
    )
    {
        return booking.ListPortalRequestsAsync(target, ownerId, page, clock.GetUtcNow(), ct);
    }

    public Task<PortalPreIntakeView?> GetPortalPreIntakeAsync(
        PublicBookingTarget target,
        string ownerId,
        Guid appointmentId,
        CancellationToken ct
    )
    {
        return booking.GetPortalPreIntakeAsync(target, ownerId, appointmentId, clock.GetUtcNow(), ct);
    }

    public Task<PortalPreIntakeView> SavePortalPreIntakeAsync(
        PublicBookingTarget target,
        string ownerId,
        Guid appointmentId,
        SavePortalPreIntakeRequest request,
        CancellationToken ct
    )
    {
        return booking.SavePortalPreIntakeAsync(
            target,
            ownerId,
            appointmentId,
            request,
            clock.GetUtcNow(),
            ct
        );
    }

    public Task<PortalPreIntakeView> RevokePortalPreIntakeAsync(
        PublicBookingTarget target,
        string ownerId,
        Guid appointmentId,
        int? version,
        CancellationToken ct
    )
    {
        return booking.RevokePortalPreIntakeAsync(
            target,
            ownerId,
            appointmentId,
            version,
            clock.GetUtcNow(),
            ct
        );
    }

    public async Task<IReadOnlyList<PublicSlot>> GetProposalSlotsAsync(
        Guid clinic,
        Guid appointmentId,
        string date,
        CancellationToken ct
    )
    {
        Rules.Identifier(appointmentId, "Marcação");
        if (!DateOnly.TryParseExact(date, "yyyy-MM-dd", out var day))
        {
            throw new DomainException("Indique a data no formato AAAA-MM-DD.");
        }

        var request =
            await booking.GetProposalSlotTargetAsync(clinic, appointmentId, ct)
            ?? throw new NotFoundException();
        var now = clock.GetUtcNow();
        if (
            request.Origin != "Online"
            || !request.PendingApproval
            || request.Status != AppointmentStatus.Scheduled
        )
        {
            throw new ConflictException("Este pedido já não aceita contrapropostas.");
        }

        if (!request.HasPortalOwner || request.PatientAnonymized)
        {
            throw new ConflictException(
                "Apenas pedidos associados à Área de cliente aceitam contrapropostas."
            );
        }

        if (!request.PatientActive)
        {
            throw new ConflictException("O cliente encontra-se inativo ou anonimizado.");
        }

        if (!request.EffectiveExpiresAt.HasValue || request.EffectiveExpiresAt.Value <= now)
        {
            throw new ConflictException(
                "Este pedido expirou. Contacte o cliente para combinar outro horário."
            );
        }

        var settings = await booking.GetSettingsAsync(clinic, ct);
        if (settings is null || !settings.Enabled)
        {
            throw new ConflictException("A marcação online não está ativa neste gabinete.");
        }

        if (!settings.ServiceIds.Contains(request.ServiceId))
        {
            return [];
        }

        var (_, zone) = await booking.GetClinicAsync(clinic, ct);
        var tz = TimeZoneInfo.FindSystemTimeZoneById(zone);
        var (dayStart, dayEnd) = OnlineBookingSlotHelper.DayBounds(day, tz);
        var (earliest, latest) = OnlineBookingSlotHelper.Window(settings, clock.GetUtcNow());
        var from = dayStart > earliest ? dayStart : earliest;
        var to = dayEnd < latest ? dayEnd : latest;
        if (to <= from)
        {
            return [];
        }

        var practitioner = (await booking.ListBookablePractitionersAsync(clinic, ct)).SingleOrDefault(p =>
            p.Id == request.PractitionerId
        );
        if (practitioner is null)
        {
            return [];
        }

        var service = (await booking.ListServicesAsync(clinic, [request.ServiceId], ct)).SingleOrDefault();
        if (service is null || service.EquipmentId != request.EquipmentId)
        {
            return [];
        }

        var alignedFrom = OnlineBookingSlotHelper
            .Align(from, OnlineBookingService.StepMinutes)
            .ToUniversalTime();
        var toUtc = to.ToUniversalTime();
        if (toUtc <= alignedFrom)
        {
            return [];
        }

        var found = await slots.SearchManyAsync(
            clinic,
            [practitioner.Id],
            request.ServiceId,
            alignedFrom,
            toUtc,
            OnlineBookingService.StepMinutes,
            ct
        );
        return found[practitioner.Id]
            .Items.Select(slot => new PublicSlot(
                practitioner.Id,
                practitioner.Name,
                slot.StartsAt,
                slot.EndsAt,
                service.EquipmentId
            ))
            .OrderBy(slot => slot.StartsAt)
            .ToList();
    }

    public Task<PendingOnlineRequest> ProposeAsync(
        ClinicContext context,
        Guid appointmentId,
        int version,
        ProposeOnlineRequest request,
        CancellationToken ct
    )
    {
        Rules.Identifier(appointmentId, "Marcação");
        if (version < 1)
        {
            throw new DomainException("Versão inválida.");
        }

        var start = AppointmentApplication.ParseInstant(request.StartsAt);
        return booking.ProposeAsync(context, appointmentId, version, start, clock.GetUtcNow(), ct);
    }

    public Task<PortalBookingRequest> AcceptProposalAsync(
        PublicBookingTarget target,
        string ownerId,
        Guid appointmentId,
        int proposalVersion,
        Func<CancellationToken, Task<bool>> isLicensed,
        CancellationToken ct
    )
    {
        Rules.Identifier(appointmentId, "Marcação");
        if (proposalVersion < 1)
        {
            throw new DomainException("Versão de proposta inválida.");
        }

        return booking.AcceptProposalAsync(
            target,
            ownerId,
            appointmentId,
            proposalVersion,
            clock.GetUtcNow(),
            isLicensed,
            ct
        );
    }

    public Task<PortalBookingRequest> DeclineProposalAsync(
        PublicBookingTarget target,
        string ownerId,
        Guid appointmentId,
        int proposalVersion,
        Func<CancellationToken, Task<bool>> isLicensed,
        CancellationToken ct
    )
    {
        Rules.Identifier(appointmentId, "Marcação");
        if (proposalVersion < 1)
        {
            throw new DomainException("Versão de proposta inválida.");
        }

        return booking.DeclineProposalAsync(
            target,
            ownerId,
            appointmentId,
            proposalVersion,
            clock.GetUtcNow(),
            isLicensed,
            ct
        );
    }

    public Task<AppointmentView> ApproveAsync(
        ClinicContext context,
        Guid id,
        int version,
        Guid? existingPatientId,
        CancellationToken ct
    )
    {
        return appointments.ApproveOnlineAsync(context, id, version, ct, existingPatientId);
    }
}
