using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Domain;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Domain.Enums;
using GabineteFlow.Domain.Exceptions;
using GabineteFlow.Scheduling.Abstractions;

namespace GabineteFlow.Scheduling.Services;

public sealed class AppointmentApplication(IAppointmentRepository store, TimeProvider clock)
    : IAppointmentApplication
{
    public static DateTimeOffset ParseInstant(string? value)
    {
        if (
            value is null
            || !Regex.IsMatch(value, @"T.*(?:Z|[+-]\d{2}:\d{2})$", RegexOptions.CultureInvariant)
            || !DateTimeOffset.TryParse(
                value,
                CultureInfo.InvariantCulture,
                DateTimeStyles.None,
                out var result
            )
            || result.Year is < 2000 or > 2100
        )
        {
            throw new DomainException("Indique data/hora ISO 8601 com offset, entre 2000 e 2100.");
        }

        return result.ToUniversalTime();
    }

    public async Task<CreatedAppointment> ScheduleAsync(
        ClinicContext context,
        ScheduleAppointment request,
        string key,
        CancellationToken ct,
        bool onlineRequest = false,
        string? portalOwnerId = null
    )
    {
        Rules.Identifier(request.PatientId, "Cliente");
        Rules.Identifier(request.ServiceId, "Serviço");
        Rules.Identifier(request.PractitionerId, "Profissional");

        if (request.DurationMinutes is int minutes)
        {
            Rules.Duration(minutes);
        }

        if (request.ExpectedPrice is decimal price)
        {
            Rules.Price(price);
        }

        if (request.AdministrativeNotes?.Length > 1000)
        {
            throw new DomainException("Observações administrativas: máximo 1000 caracteres.");
        }

        key = Rules.Text(key, 100, "Idempotency-Key");
        var start = ParseInstant(request.StartsAt);
        var canonical = request with { StartsAt = start.ToString("O", CultureInfo.InvariantCulture) };
        var hash = Convert.ToHexString(
            SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(canonical)))
        );
        var replay = await store.ReplayAsync(context, key, hash, ct);
        if (replay is not null)
        {
            return replay;
        }

        // Participants are read, validated and snapshotted inside the repository's locked transaction.
        return await store.AddAppointmentAsync(
            context,
            request.PatientId,
            request.ServiceId,
            request.PractitionerId,
            key,
            hash,
            (patient, service, practitioner) =>
                onlineRequest
                    ? ScheduleOnlineRequest(
                        context.ClinicId,
                        patient,
                        service,
                        practitioner,
                        start,
                        request,
                        portalOwnerId
                    )
                    : Appointment.Schedule(
                        context.ClinicId,
                        patient,
                        service,
                        practitioner,
                        start,
                        request.DurationMinutes,
                        request.ExpectedPrice,
                        request.AdministrativeNotes
                    ),
            ct
        );
    }

    private Appointment ScheduleOnlineRequest(
        Guid clinicId,
        Patient patient,
        Service service,
        Practitioner practitioner,
        DateTimeOffset start,
        ScheduleAppointment request,
        string? portalOwnerId
    )
    {
        if (!service.Active)
        {
            throw new ConflictException("Este serviço já não está ativo.");
        }

        if (!practitioner.Active)
        {
            throw new ConflictException("O profissional já não está disponível para marcação online.");
        }

        var appointment = Appointment.Schedule(
            clinicId,
            patient,
            service,
            practitioner,
            start,
            request.DurationMinutes,
            request.ExpectedPrice,
            request.AdministrativeNotes
        );
        // Unverified online requests do not reserve capacity. Approval acquires the same booking locks and constraints.
        appointment.MarkOnlineRequest(clock.GetUtcNow(), portalOwnerId);
        return appointment;
    }

    public Task<AppointmentView> TransitionAsync(
        ClinicContext context,
        Guid id,
        int version,
        AppointmentStatus target,
        CancellationToken ct
    )
    {
        ValidateVersion(id, version);
        if (!Enum.IsDefined(target) || target == AppointmentStatus.Scheduled)
        {
            throw new DomainException("Transição de estado inválida.");
        }

        return store.UpdateAppointmentAsync(
            context,
            id,
            version,
            a => a.Transition(target, clock.GetUtcNow()),
            $"Appointment.{target}",
            ct
        );
    }

    public Task<AppointmentView> ApproveOnlineAsync(
        ClinicContext context,
        Guid id,
        int version,
        CancellationToken ct,
        Guid? existingPatientId = null
    )
    {
        ValidateVersion(id, version);
        return store.ApproveOnlineAppointmentAsync(context, id, version, existingPatientId, ct);
    }

    public Task<AppointmentView> SettleFreeAsync(
        ClinicContext context,
        Guid id,
        int version,
        CancellationToken ct
    )
    {
        ValidateVersion(id, version);
        return store.UpdateAppointmentAsync(
            context,
            id,
            version,
            a => a.SettleFree(clock.GetUtcNow()),
            "Appointment.SettledFree",
            ct
        );
    }

    public Task<AppointmentView> RescheduleAsync(
        ClinicContext context,
        Guid id,
        int version,
        RescheduleAppointment request,
        CancellationToken ct
    )
    {
        var start = ParseInstant(request.StartsAt);
        Rules.Duration(request.DurationMinutes);
        ValidateVersion(id, version);
        if (request.PractitionerId is Guid practitionerId)
        {
            Rules.Identifier(practitionerId, "Profissional");
        }

        return store.RescheduleAppointmentAsync(
            context,
            id,
            version,
            start,
            request.DurationMinutes,
            request.PractitionerId,
            ct
        );
    }

    private static void ValidateVersion(Guid id, int version)
    {
        Rules.Identifier(id, "Marcação");
        if (version < 1)
        {
            throw new DomainException("Versão inválida.");
        }
    }

    public Task<IReadOnlyList<AppointmentView>> ListAppointmentsAsync(
        Guid clinic,
        string from,
        string to,
        Guid? patient,
        CancellationToken ct
    )
    {
        var start = ParseInstant(from);
        var end = ParseInstant(to);
        // A local month can include an extra hour at the DST transition.
        if (end <= start || end - start > TimeSpan.FromDays(32))
        {
            throw new DomainException("Indique um intervalo positivo até 32 dias.");
        }

        return store.ListAppointmentsAsync(clinic, start, end, patient, ct);
    }
}
