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
    private static readonly TimeSpan InstantPatternTimeout = TimeSpan.FromSeconds(1);

    private static bool HasInstantOffset(string value)
    {
        try
        {
            return Regex.IsMatch(
                value,
                @"T.*(?:Z|[+-]\d{2}:\d{2})$",
                RegexOptions.CultureInvariant,
                InstantPatternTimeout
            );
        }
        catch (RegexMatchTimeoutException)
        {
            return false;
        }
    }

    public static DateTimeOffset ParseInstant(string? value)
    {
        if (
            value is null
            || !HasInstantOffset(value)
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

    private static void ValidateBooking(
        Guid patientId,
        Guid serviceId,
        Guid practitionerId,
        int? durationMinutes,
        decimal? expectedPrice,
        string? administrativeNotes
    )
    {
        Rules.Identifier(patientId, "Cliente");
        Rules.Identifier(serviceId, "Serviço");
        Rules.Identifier(practitionerId, "Profissional");

        if (durationMinutes is int minutes)
        {
            Rules.Duration(minutes);
        }

        if (expectedPrice is decimal price)
        {
            Rules.Price(price);
        }

        if (administrativeNotes?.Length > 1000)
        {
            throw new DomainException("Observações administrativas: máximo 1000 caracteres.");
        }
    }

    private static AppointmentSeriesPlan ParseSeries(
        Guid patientId,
        Guid serviceId,
        Guid practitionerId,
        IReadOnlyList<string> startsAt,
        int? durationMinutes,
        decimal? expectedPrice = null,
        string? administrativeNotes = null
    )
    {
        ValidateBooking(
            patientId,
            serviceId,
            practitionerId,
            durationMinutes,
            expectedPrice,
            administrativeNotes
        );
        if (startsAt is not { Count: >= 1 and <= 24 })
        {
            throw new DomainException("Indique entre 1 e 24 horários para a série.");
        }

        return new AppointmentSeriesPlan(
            patientId,
            serviceId,
            practitionerId,
            startsAt.Select(ParseInstant).ToArray(),
            durationMinutes,
            expectedPrice,
            administrativeNotes?.Trim()
        );
    }

    public static AppointmentSeriesPlan PrepareSeries(PreviewAppointmentSeriesRequest request) =>
        ParseSeries(
            request.PatientId,
            request.ServiceId,
            request.PractitionerId,
            request.StartsAt,
            request.DurationMinutes
        );

    public static (AppointmentSeriesPlan Plan, string Key, string Hash) PrepareSeries(
        ScheduleAppointmentSeriesRequest request,
        string key
    )
    {
        // Series keys are namespaced per slot ("series:{key}#{i}") under the 100-char column limit.
        key = Rules.Text(key, 88, "Idempotency-Key");
        // Blank notes are the same intention as no notes: normalize before hashing and persisting.
        var notes = string.IsNullOrWhiteSpace(request.AdministrativeNotes)
            ? null
            : request.AdministrativeNotes.Trim();
        var plan = ParseSeries(
            request.PatientId,
            request.ServiceId,
            request.PractitionerId,
            request.StartsAt,
            request.DurationMinutes,
            request.ExpectedPrice,
            notes
        );
        var canonical = new
        {
            plan.PatientId,
            plan.ServiceId,
            plan.PractitionerId,
            plan.StartsAt,
            plan.DurationMinutes,
            ExpectedPrice = plan.ExpectedPrice?.ToString("F2", CultureInfo.InvariantCulture),
            plan.AdministrativeNotes,
        };
        var hash = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(canonical)));
        return (plan, key, hash);
    }

    public Task<AppointmentSeriesPreviewResponse> PreviewSeriesAsync(
        ClinicContext context,
        PreviewAppointmentSeriesRequest request,
        CancellationToken ct
    ) => store.PreviewAppointmentSeriesAsync(context, PrepareSeries(request), ct);

    public Task<CreatedAppointmentSeries> ScheduleSeriesAsync(
        ClinicContext context,
        ScheduleAppointmentSeriesRequest request,
        string key,
        CancellationToken ct
    )
    {
        var booking = PrepareSeries(request, key);
        return store.AddAppointmentSeriesAsync(context, booking.Plan, booking.Key, booking.Hash, ct);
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
        ValidateBooking(
            request.PatientId,
            request.ServiceId,
            request.PractitionerId,
            request.DurationMinutes,
            request.ExpectedPrice,
            request.AdministrativeNotes
        );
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
