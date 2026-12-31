using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Domain;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Domain.Exceptions;
using GabineteFlow.Scheduling.Abstractions;
using GabineteFlow.Scheduling.Services;

namespace GabineteFlow.Application.Services;

public sealed class OnlineBookingPublicCatalogService(
    IOnlineBookingConfigurationRepository configuration,
    IOnlineBookingPublicCatalogRepository catalog,
    IAppointmentApplication appointments,
    ISlotRepository slots,
    TimeProvider clock
)
{
    private const string Taken = "Esse horário acabou de ser ocupado. Escolha outro.";

    public async Task<PublicBookingPage> GetPageAsync(PublicBookingTarget target, CancellationToken ct)
    {
        var settings = await Settings(target, ct);
        var (name, zone) = await catalog.GetClinicAsync(target.ClinicId, ct);
        return new(
            name,
            zone,
            settings.Intro,
            settings.MinNoticeHours,
            settings.MaxDaysAhead,
            await configuration.ListServicesAsync(target.ClinicId, settings.ServiceIds, ct),
            await configuration.ListBookablePractitionersAsync(target.ClinicId, ct),
            await catalog.ListPublishedEquipmentForBookingAsync(target.ClinicId, ct),
            settings.PrivacyNotice
        );
    }

    /// <summary>Public homepage. Hidden sections are dropped here, on the server, so the client never receives them.
    /// Lists reuse the booking page selection (published active services, bookable practitioners).</summary>
    public async Task<PublicHomePage> GetHomeAsync(
        PublicBookingTarget target,
        string slug,
        CancellationToken ct
    )
    {
        var home =
            await catalog.GetEnabledHomeAsync(target.ClinicId, slug, ct) ?? throw new NotFoundException();
        var profile = home.Profile ?? new PublicProfile(target.ClinicId);
        var contacts = new PublicHomeContacts(
            profile.AddressLine,
            profile.PostalCode,
            profile.City,
            profile.Phone,
            profile.Email,
            profile.OpeningHours
        );
        var hasContacts = contacts != new PublicHomeContacts(null, null, null, null, null, null);
        var bookingPaused = !home.BookingEnabled;
        return new(
            home.ClinicName,
            slug,
            home.TimeZone,
            profile.Tagline,
            profile.About,
            home.Intro,
            profile.ShowContacts && hasContacts ? contacts : null,
            profile.Highlights.ToArray(),
            profile.ShowServices
                ? (
                    profile.ShowPrices
                        ? home.Services
                        : home.Services.Select(s => s with { Price = null }).ToList()
                )
                : [],
            profile.ShowTeam ? home.Team : [],
            profile.ShowEquipment
                ? home
                    .Equipment.Select(e =>
                        e with
                        {
                            ImageUrl =
                                home.EquipmentWithPhotos?.Contains(e.Id) == true
                                    ? $"/api/public/booking/{Uri.EscapeDataString(slug)}/images/{e.Id}"
                                    : null,
                        }
                    )
                    .ToList()
                : [],
            home.BookingEnabled && home.Services.Count > 0 && home.Team.Count > 0,
            home.News ?? [],
            bookingPaused,
            home.HasCoverImage ? $"/api/public/booking/{Uri.EscapeDataString(slug)}/cover" : null
        );
    }

    public async Task<PublicBookingPrivacy> GetPrivacyAsync(PublicBookingTarget target, CancellationToken ct)
    {
        var settings = await PublicAccessSettings(target, ct);
        return new(settings.PrivacyNotice);
    }

    public async Task<bool> IsPublicPractitionerPhotoVisibleAsync(
        PublicBookingTarget target,
        Guid practitionerId,
        CancellationToken ct
    )
    {
        await PublicAccessSettings(target, ct);
        return await catalog.IsPublicPractitionerPhotoVisibleAsync(target.ClinicId, practitionerId, ct);
    }

    public async Task<bool> IsPublicEquipmentPhotoVisibleAsync(
        PublicBookingTarget target,
        Guid equipmentId,
        CancellationToken ct
    )
    {
        await PublicAccessSettings(target, ct);
        return await catalog.IsPublicEquipmentPhotoVisibleAsync(target.ClinicId, equipmentId, ct);
    }

    public async Task<byte[]?> GetVisiblePublicPhotoAsync(
        PublicBookingTarget target,
        Guid subjectId,
        CancellationToken ct
    )
    {
        await PublicAccessSettings(target, ct);
        return await catalog.GetVisiblePublicPhotoAsync(target.ClinicId, subjectId, ct);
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
        var (_, zone) = await catalog.GetClinicAsync(target.ClinicId, ct);
        var tz = TimeZoneInfo.FindSystemTimeZoneById(zone);
        var (dayStart, dayEnd) = OnlineBookingSlotHelper.DayBounds(day, tz);
        var (earliest, latest) = OnlineBookingSlotHelper.Window(settings, clock.GetUtcNow());
        var from = dayStart > earliest ? dayStart : earliest;
        var to = dayEnd < latest ? dayEnd : latest;
        if (to <= from)
            return [];
        var practitioners = (await configuration.ListBookablePractitionersAsync(target.ClinicId, ct))
            .Where(p => practitionerId is null || p.Id == practitionerId)
            .ToList();
        if (practitionerId is not null && practitioners.Count == 0)
            throw new NotFoundException();
        var services = await configuration.ListServicesAsync(target.ClinicId, [serviceId], ct);
        var equipmentId = services.Count > 0 ? services[0].EquipmentId : (Guid?)null;
        var alignedFrom = OnlineBookingSlotHelper
            .Align(from, OnlineBookingService.StepMinutes)
            .ToUniversalTime();
        var toUtc = to.ToUniversalTime();
        if (toUtc <= alignedFrom)
            return [];
        var found = await slots.SearchManyAsync(
            target.ClinicId,
            practitioners.Select(p => p.Id).ToArray(),
            serviceId,
            alignedFrom,
            toUtc,
            OnlineBookingService.StepMinutes,
            ct
        );
        return practitioners
            .SelectMany(p =>
                found[p.Id]
                    .Items.Select(slot => new PublicSlot(
                        p.Id,
                        p.Name,
                        slot.StartsAt,
                        slot.EndsAt,
                        equipmentId
                    ))
            )
            .OrderBy(slot => slot.StartsAt)
            .ThenBy(slot => slot.PractitionerName)
            .ToList();
    }

    /// <summary>Estimated next free start within the next 7 civil days per published machine, with the same
    /// published hours, notice window and occupancy rules as the public slot search. Searches in batch using
    /// each machine's shortest published service. Online requests still need confirmation.</summary>
    public async Task<IReadOnlyList<PublicEquipmentAvailability>> GetEquipmentAvailabilityAsync(
        PublicBookingTarget target,
        CancellationToken ct
    )
    {
        var settings = await Settings(target, ct);
        var machines = await catalog.ListPublishedEquipmentStateAsync(target.ClinicId, ct);
        if (machines.Count == 0)
            return [];
        var (_, zone) = await catalog.GetClinicAsync(target.ClinicId, ct);
        var tz = TimeZoneInfo.FindSystemTimeZoneById(zone);
        var now = clock.GetUtcNow();
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, tz).DateTime);
        var (dayStart, _) = OnlineBookingSlotHelper.DayBounds(today, tz);
        // 7 civil days in the clinic time zone: end is local midnight of the 8th day (today + 7) in UTC.
        var (_, weekEnd) = OnlineBookingSlotHelper.DayBounds(today.AddDays(6), tz);
        var (earliest, latest) = OnlineBookingSlotHelper.Window(settings, now);
        var from = OnlineBookingSlotHelper
            .Align(dayStart > earliest ? dayStart : earliest, OnlineBookingService.StepMinutes)
            .ToUniversalTime();
        var to = (weekEnd < latest ? weekEnd : latest).ToUniversalTime();
        var shortestServiceByMachine = (
            await configuration.ListServicesAsync(target.ClinicId, settings.ServiceIds, ct)
        )
            .Where(x => x.EquipmentId is not null)
            .OrderBy(x => x.DurationMinutes)
            .ThenBy(x => x.Id)
            .GroupBy(x => x.EquipmentId!.Value)
            .ToDictionary(g => g.Key, g => g.First());
        var practitioners = (await configuration.ListBookablePractitionersAsync(target.ClinicId, ct))
            .Select(p => p.Id)
            .ToArray();
        var servicesToSearch = new List<PublicService>();
        if (practitioners.Length > 0)
        {
            foreach (var machine in machines)
            {
                if (
                    !machine.InMaintenance
                    && shortestServiceByMachine.TryGetValue(machine.EquipmentId, out var service)
                )
                    servicesToSearch.Add(service);
            }
        }
        var firstByService = await FindFirstSlotsAsync(
            target.ClinicId,
            practitioners,
            servicesToSearch,
            from,
            to,
            ct
        );
        var result = new List<PublicEquipmentAvailability>(machines.Count);
        foreach (var machine in machines)
        {
            DateTimeOffset? next = null;
            Guid? serviceId = null;
            if (
                !machine.InMaintenance
                && shortestServiceByMachine.TryGetValue(machine.EquipmentId, out var service)
                && firstByService.TryGetValue(service.Id, out var slotStart)
            )
            {
                next = slotStart;
                serviceId = service.Id;
            }
            result.Add(machine with { NextFreeStartsAtUtc = next, ServiceId = serviceId });
        }
        return result;
    }

    private async Task<Dictionary<Guid, DateTimeOffset>> FindFirstSlotsAsync(
        Guid clinicId,
        Guid[] practitioners,
        IReadOnlyList<PublicService> services,
        DateTimeOffset from,
        DateTimeOffset to,
        CancellationToken ct
    )
    {
        var firstByService = new Dictionary<Guid, DateTimeOffset>();
        var pending = services
            .DistinctBy(s => s.Id)
            .Where(s => from.AddMinutes(s.DurationMinutes) <= to)
            .ToList();
        if (practitioners.Length == 0 || pending.Count == 0)
            return firstByService;

        var cursor = from;
        while (pending.Count > 0)
        {
            var eligible = pending.Where(s => cursor.AddMinutes(s.DurationMinutes) <= to).ToList();
            if (eligible.Count == 0)
                break;
            var chunkEnd = cursor.AddDays(7);
            if (chunkEnd > to)
                chunkEnd = to;
            var found = await slots.FirstByServiceAsync(
                clinicId,
                practitioners,
                eligible.Select(s => s.Id).ToArray(),
                cursor,
                chunkEnd,
                OnlineBookingService.StepMinutes,
                ct,
                withinSingleClinicDay: true
            );
            foreach (var (serviceId, slot) in found)
                firstByService[serviceId] = slot.StartsAt;
            pending.RemoveAll(s => found.ContainsKey(s.Id));
            if (pending.Count == 0 || chunkEnd >= to)
                break;
            var maxDuration = pending.Max(s => s.DurationMinutes);
            var nextCursor = OnlineBookingSlotHelper.Align(
                chunkEnd.AddMinutes(-maxDuration),
                OnlineBookingService.StepMinutes
            );
            if (nextCursor <= cursor)
                break;
            cursor = nextCursor;
        }
        return firstByService;
    }

    public Task<OnlineBookingReceipt> RequestAsync(
        PublicBookingTarget target,
        OnlineBookingRequest request,
        string key,
        CancellationToken ct,
        string? portalOwnerId = null
    )
    {
        key = Rules.Text(key, 64, "Idempotency-Key");
        var canonical = request with
        {
            Name = Rules.Text(request.Name, 100, "Nome"),
            Phone = OnlineBookingService.NormalizePhone(request.Phone),
            Email = Rules.Email(request.Email),
            StartsAt = AppointmentApplication.ParseInstant(request.StartsAt).ToString("O"),
        };
        var payload = JsonSerializer.Serialize(canonical);
        // Keep legacy anonymous hashes and bind signed-in retries to the original account.
        var hashInput = portalOwnerId is null ? payload : $"portal:{portalOwnerId}:{payload}";
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(hashInput)));
        return catalog.ExecuteRequestAsync(
            target.ClinicId,
            key,
            hash,
            clock.GetUtcNow(),
            () => PrepareSubmissionAsync(target, canonical, ct),
            prepared => CommitSubmissionAsync(target, canonical, prepared, key, portalOwnerId, ct),
            ct
        );
    }

    private sealed record PreparedSubmission(
        string Name,
        string Phone,
        string? Email,
        DateTimeOffset Start,
        Guid PractitionerId
    );

    private async Task<PreparedSubmission> PrepareSubmissionAsync(
        PublicBookingTarget target,
        OnlineBookingRequest request,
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
        var phone = OnlineBookingService.NormalizePhone(request.Phone);
        var email = Rules.Email(request.Email);
        var settings = await Settings(target, ct);
        if (!settings.ServiceIds.Contains(request.ServiceId))
            throw new NotFoundException();
        var start = AppointmentApplication.ParseInstant(request.StartsAt);
        var (earliest, latest) = OnlineBookingSlotHelper.Window(settings, clock.GetUtcNow());
        if (start < earliest || start > latest)
            throw new DomainException("Esse horário já não está disponível para marcação online.");
        RequireAlignedStart(start);

        // Slot search runs outside the clinic-wide public-booking lock so slow searches do not block other visitors.
        var practitionerId = await RequireFreePractitionerAsync(
            target,
            request.ServiceId,
            request.PractitionerId,
            start,
            latest,
            ct
        );
        return new(name, phone, email, start, practitionerId);
    }

    private static void RequireAlignedStart(DateTimeOffset start)
    {
        if (OnlineBookingSlotHelper.Align(start, OnlineBookingService.StepMinutes) != start)
            throw new DomainException("Escolha um horário em intervalos de 15 minutos.");
    }

    // Only a slot the page would offer is accepted: inside working hours and free for that practitioner.
    private async Task<Guid> RequireFreePractitionerAsync(
        PublicBookingTarget target,
        Guid serviceId,
        Guid? requestedPractitionerId,
        DateTimeOffset start,
        DateTimeOffset latest,
        CancellationToken ct
    )
    {
        var practitioners = (await configuration.ListBookablePractitionersAsync(target.ClinicId, ct))
            .Where(p => requestedPractitionerId is null || p.Id == requestedPractitionerId)
            .ToList();
        // Online booking never crosses clinic local midnight: clamp the recheck to the end of the
        // requested slot's local day, so a 23:45 start cannot validate a 00:15 end the page never offers.
        var (_, zone) = await catalog.GetClinicAsync(target.ClinicId, ct);
        var tz = TimeZoneInfo.FindSystemTimeZoneById(zone);
        var localDay = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(start, tz).DateTime);
        var dayEndUtc = OnlineBookingSlotHelper.DayBounds(localDay, tz).End.ToUniversalTime();
        var searchTo = start.AddHours(12) < dayEndUtc ? start.AddHours(12) : dayEndUtc;
        var latestUtc = latest.ToUniversalTime();
        if (latestUtc < searchTo)
            searchTo = latestUtc;
        if (searchTo <= start)
            throw new ConflictException(Taken);
        var found = await slots.SearchManyAsync(
            target.ClinicId,
            practitioners.Select(p => p.Id).ToArray(),
            serviceId,
            start,
            searchTo,
            OnlineBookingService.StepMinutes,
            ct
        );
        var free = practitioners.FirstOrDefault(p => found[p.Id].Items.Any(slot => slot.StartsAt == start));
        return free?.Id ?? throw new ConflictException(Taken);
    }

    private async Task<OnlineBookingReceipt> CommitSubmissionAsync(
        PublicBookingTarget target,
        OnlineBookingRequest request,
        PreparedSubmission prepared,
        string key,
        string? portalOwnerId,
        CancellationToken ct
    )
    {
        var settings = await Settings(target, ct);
        if (!settings.ServiceIds.Contains(request.ServiceId))
            throw new NotFoundException();
        var now = clock.GetUtcNow();
        var (earliest, latest) = OnlineBookingSlotHelper.Window(settings, clock.GetUtcNow());
        if (prepared.Start < earliest || prepared.Start > latest)
            throw new DomainException("Esse horário já não está disponível para marcação online.");
        RequireAlignedStart(prepared.Start);
        if (
            await catalog.CountPendingByPhoneAsync(target.ClinicId, prepared.Phone, now, ct)
            >= OnlineBookingService.MaxPendingPerPhone
        )
            throw new ConflictException(
                "Já tem pedidos à espera de confirmação. O gabinete vai contactá-lo."
            );

        // Fast pre-check under clinic-schedule before creating the unverified patient; ScheduleAsync
        // revalidates the slot again once practitioner, service, equipment and staff locks are held.
        await RequireFreePractitionerAsync(
            target,
            request.ServiceId,
            prepared.PractitionerId,
            prepared.Start,
            latest,
            ct
        );

        var context = new ClinicContext(target.ClinicId, OnlineBookingService.Actor);
        var patient = await catalog.CreateUnverifiedPatientAsync(
            target.ClinicId,
            prepared.Name,
            prepared.Phone,
            prepared.Email,
            now,
            ct
        );
        var created = await appointments.ScheduleAsync(
            context,
            new ScheduleAppointment(
                patient,
                request.ServiceId,
                prepared.PractitionerId,
                prepared.Start.ToString("O"),
                AdministrativeNotes: "Pedido online: contacto por verificar"
            ),
            $"{key}:{prepared.PractitionerId:N}",
            ct,
            onlineRequest: true,
            portalOwnerId: portalOwnerId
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

    private async Task<OnlineBookingSettings> Settings(PublicBookingTarget target, CancellationToken ct) =>
        await configuration.GetSettingsAsync(target.ClinicId, ct) is { Enabled: true } settings
            ? settings
            : throw new NotFoundException();

    private async Task<OnlineBookingSettings> PublicAccessSettings(
        PublicBookingTarget target,
        CancellationToken ct
    )
    {
        var settings = await configuration.GetSettingsAsync(target.ClinicId, ct);
        if (settings is null)
            throw new NotFoundException();
        if (!settings.Enabled)
        {
            var profile = await configuration.GetProfileAsync(target.ClinicId, ct);
            if (profile?.PagePublished != true)
                throw new NotFoundException();
        }
        return settings;
    }
}
