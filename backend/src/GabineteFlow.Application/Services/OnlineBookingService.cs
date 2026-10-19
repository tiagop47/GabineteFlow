using System.Text.RegularExpressions;
using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Domain;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Domain.Exceptions;
using GabineteFlow.Scheduling.Abstractions;
using GabineteFlow.Scheduling.Services;

namespace GabineteFlow.Application.Services;

/// <summary>Public booking page and its configuration. Requests are ordinary appointments marked as pending
/// online requests, so the existing overlap constraints and audit apply unchanged.</summary>
public sealed partial class OnlineBookingService(
    IOnlineBookingRepository booking,
    IClinicRepository store,
    ISlotRepository slots,
    TimeProvider clock
)
{
    public const string Actor = "online-booking";
    public const int MaxPendingPerPhone = 2;
    private const int StepMinutes = 15;

    // Staff side --------------------------------------------------------------------------------------------

    public async Task<OnlineBookingReadiness> GetReadinessAsync(Guid clinic, CancellationToken ct)
    {
        var bookable = await booking.ListBookablePractitionersAsync(clinic, ct);
        var ids = bookable.Select(person => person.Id).ToHashSet();
        var people = await store.ListPractitionersAsync(clinic, ct);
        return new(
            bookable,
            people
                .Where(person => person.Active && !ids.Contains(person.Id))
                .Select(person => new PublicPractitioner(person.Id, person.Name))
                .ToArray()
        );
    }

    public async Task<OnlineBookingSettingsView?> GetSettingsAsync(Guid clinic, CancellationToken ct) =>
        await booking.GetSettingsAsync(clinic, ct) is { } s
            ? new(s.Enabled, s.Slug, s.MinNoticeHours, s.MaxDaysAhead, s.ServiceIds, s.Intro, s.Version)
            : null;

    public async Task<OnlineBookingSettingsView> SaveSettingsAsync(
        ClinicContext context,
        SaveOnlineBookingSettings request,
        CancellationToken ct
    )
    {
        var settings = await booking.GetSettingsAsync(context.ClinicId, ct);
        var isNew = settings is null;
        if (settings is null)
            settings = new OnlineBookingSettings(context.ClinicId, request.Slug);
        else if (settings.Version != request.Version)
            throw new StaleVersionException();
        var services = request.ServiceIds ?? [];
        var known = await booking.ListServicesAsync(context.ClinicId, services, ct);
        if (known.Count != services.Distinct().Count())
            throw new DomainException(
                "Um dos serviços escolhidos não existe ou está inativo neste gabinete."
            );
        if (
            request.Enabled
            && (await booking.ListBookablePractitionersAsync(context.ClinicId, ct)).Count == 0
        )
            throw new DomainException(
                "Configure a disponibilidade de pelo menos um profissional antes de ativar a marcação online."
            );
        settings.Update(
            request.Enabled,
            request.Slug,
            request.MinNoticeHours,
            request.MaxDaysAhead,
            services,
            request.Intro
        );
        await booking.SaveSettingsAsync(settings, isNew, context, ct);
        return (await GetSettingsAsync(context.ClinicId, ct))!;
    }

    public Task<IReadOnlyList<PendingOnlineRequest>> ListPendingAsync(Guid clinic, CancellationToken ct) =>
        booking.ListPendingAsync(clinic, clock.GetUtcNow(), ct);

    public Task<AppointmentView> ApproveAsync(
        ClinicContext context,
        Guid id,
        int version,
        CancellationToken ct
    ) => new AppointmentApplication(store, clock).ApproveOnlineAsync(context, id, version, ct);

    // Public side: callers run these inside the organization resolved from the public address ---------------

    public async Task<PublicBookingPage> GetPageAsync(PublicBookingTarget target, CancellationToken ct)
    {
        var settings = await Settings(target, ct);
        var (name, zone) = await booking.GetClinicAsync(target.ClinicId, ct);
        return new(
            name,
            zone,
            settings.Intro,
            settings.MinNoticeHours,
            settings.MaxDaysAhead,
            await booking.ListServicesAsync(target.ClinicId, settings.ServiceIds, ct),
            await booking.ListBookablePractitionersAsync(target.ClinicId, ct)
        );
    }

    /// <summary>Free slots on one local day, within the notice window and the practitioners' working hours.</summary>
    public async Task<IReadOnlyList<PublicSlot>> GetSlotsAsync(
        PublicBookingTarget target,
        Guid serviceId,
        Guid? practitionerId,
        string date,
        CancellationToken ct
    )
    {
        var settings = await Settings(target, ct);
        if (!settings.ServiceIds.Contains(serviceId))
            throw new NotFoundException();
        if (!DateOnly.TryParseExact(date, "yyyy-MM-dd", out var day))
            throw new DomainException("Indique a data no formato AAAA-MM-DD.");
        var (_, zone) = await booking.GetClinicAsync(target.ClinicId, ct);
        var tz = TimeZoneInfo.FindSystemTimeZoneById(zone);
        var dayStart = new DateTimeOffset(
            day.ToDateTime(TimeOnly.MinValue),
            tz.GetUtcOffset(day.ToDateTime(TimeOnly.MinValue))
        );
        var dayEnd = new DateTimeOffset(
            day.AddDays(1).ToDateTime(TimeOnly.MinValue),
            tz.GetUtcOffset(day.AddDays(1).ToDateTime(TimeOnly.MinValue))
        );
        var (earliest, latest) = Window(settings);
        var from = dayStart > earliest ? dayStart : earliest;
        var to = dayEnd < latest ? dayEnd : latest;
        if (to <= from)
            return [];
        var practitioners = (await booking.ListBookablePractitionersAsync(target.ClinicId, ct))
            .Where(p => practitionerId is null || p.Id == practitionerId)
            .ToList();
        if (practitionerId is not null && practitioners.Count == 0)
            throw new NotFoundException();
        var result = new List<PublicSlot>();
        foreach (var practitioner in practitioners)
        {
            // Local day boundaries carry the clinic's DST offset; PostgreSQL parameters must be UTC.
            var found = await slots.SearchAsync(
                target.ClinicId,
                practitioner.Id,
                serviceId,
                Align(from).ToUniversalTime(),
                to.ToUniversalTime(),
                StepMinutes,
                ct
            );
            result.AddRange(
                found.Items.Select(s => new PublicSlot(
                    practitioner.Id,
                    practitioner.Name,
                    s.StartsAt,
                    s.EndsAt
                ))
            );
        }
        return result.OrderBy(s => s.StartsAt).ThenBy(s => s.PractitionerName).ToList();
    }

    public async Task<OnlineBookingReceipt> RequestAsync(
        PublicBookingTarget target,
        OnlineBookingRequest request,
        string key,
        CancellationToken ct
    )
    {
        if (!string.IsNullOrEmpty(request.Website))
            throw new DomainException("Pedido inválido.");
        if (!request.Consent)
            throw new DomainException(
                "Aceite o tratamento dos seus dados para o gabinete o poder contactar."
            );
        var name = Rules.Text(request.Name, 100, "Nome");
        if (name.Length < 3)
            throw new DomainException("Indique o nome completo.");
        var phone = NormalizePhone(request.Phone);
        var email = Rules.Email(request.Email);
        var settings = await Settings(target, ct);
        if (!settings.ServiceIds.Contains(request.ServiceId))
            throw new NotFoundException();
        var start = AppointmentApplication.ParseInstant(request.StartsAt);
        var (earliest, latest) = Window(settings);
        if (start < earliest || start > latest)
            throw new DomainException("Esse horário já não está disponível para marcação online.");
        var now = clock.GetUtcNow();
        if (await booking.CountPendingByPhoneAsync(target.ClinicId, phone, now, ct) >= MaxPendingPerPhone)
            throw new ConflictException(
                "Já tem pedidos à espera de confirmação. O gabinete vai contactá-lo."
            );

        // Only a slot the page would offer is accepted: inside working hours and free for that practitioner.
        var practitioners = (await booking.ListBookablePractitionersAsync(target.ClinicId, ct))
            .Where(p => request.PractitionerId is null || p.Id == request.PractitionerId)
            .ToList();
        var free = new List<PublicPractitioner>();
        foreach (var practitioner in practitioners)
        {
            var found = await slots.SearchAsync(
                target.ClinicId,
                practitioner.Id,
                request.ServiceId,
                start,
                start.AddHours(12),
                StepMinutes,
                ct
            );
            if (found.Items.Any(s => s.StartsAt == start))
                free.Add(practitioner);
        }
        if (free.Count == 0)
            throw new ConflictException(Taken);

        var context = new ClinicContext(target.ClinicId, Actor);
        var (patient, newPatient) = await booking.FindOrCreatePatientAsync(
            target.ClinicId,
            name,
            phone,
            email,
            now,
            ct
        );
        var appointments = new AppointmentApplication(store, clock);
        // Simultaneous visitors pick the same slot: on a practitioner conflict, try the next free one.
        // The order is fixed (by name) and the idempotency key is per practitioner, so a retried request
        // walks the same sequence and replays the booking it already made instead of creating another.
        foreach (var practitioner in free)
        {
            try
            {
                var created = await appointments.ScheduleAsync(
                    context,
                    new ScheduleAppointment(
                        patient,
                        request.ServiceId,
                        practitioner.Id,
                        start.ToString("O"),
                        AdministrativeNotes: "Pedido de marcação online"
                    ),
                    $"{key}:{practitioner.Id:N}",
                    ct,
                    onlineRequest: true
                );
                var view = created.Appointment;
                return new(
                    view.Id.ToString("N")[..8].ToUpperInvariant(),
                    view.StartsAt,
                    view.EndsAt,
                    view.ServiceName,
                    view.PractitionerName
                );
            }
            catch (ConflictException ex) when (!ex.Message.Contains("cliente", StringComparison.Ordinal))
            {
                // Practitioner or staff member taken meanwhile: next candidate.
            }
            catch (ConflictException) when (newPatient)
            {
                await booking.DeactivatePatientAsync(patient, ct);
                throw;
            }
        }
        // Nothing booked: do not leave an unverified patient behind.
        if (newPatient)
            await booking.DeactivatePatientAsync(patient, ct);
        throw new ConflictException(Taken);
    }

    private const string Taken = "Esse horário acabou de ser ocupado. Escolha outro.";

    private async Task<OnlineBookingSettings> Settings(PublicBookingTarget target, CancellationToken ct) =>
        await booking.GetSettingsAsync(target.ClinicId, ct) is { Enabled: true } settings
            ? settings
            : throw new NotFoundException();

    private (DateTimeOffset Earliest, DateTimeOffset Latest) Window(OnlineBookingSettings settings)
    {
        var now = clock.GetUtcNow();
        return (now.AddHours(settings.MinNoticeHours), now.AddDays(settings.MaxDaysAhead));
    }

    // Slots are offered on the quarter hour, so the first one after the notice window is not at an odd minute.
    private static DateTimeOffset Align(DateTimeOffset value)
    {
        var minutes = (StepMinutes - value.Minute % StepMinutes) % StepMinutes;
        return new DateTimeOffset(
            value.Year,
            value.Month,
            value.Day,
            value.Hour,
            value.Minute,
            0,
            value.Offset
        ).AddMinutes(minutes);
    }

    public static string NormalizePhone(string? value)
    {
        var text = Regex.Replace(value ?? "", @"[\s().-]", "");
        if (!PhonePattern().IsMatch(text))
            throw new DomainException("Indique um telemóvel válido (9 dígitos, ou com indicativo +351).");
        return text;
    }

    [GeneratedRegex(@"^(\+\d{9,15}|\d{9})$")]
    private static partial Regex PhonePattern();
}
