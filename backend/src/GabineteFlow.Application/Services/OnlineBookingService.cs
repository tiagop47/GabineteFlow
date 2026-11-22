using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Domain;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Domain.Exceptions;
using GabineteFlow.Scheduling.Abstractions;
using GabineteFlow.Scheduling.Services;

namespace GabineteFlow.Application.Services;

/// <summary>Public booking page and its configuration. Public requests reserve no capacity until the reception approves them.
/// The public receipt is replayed independently of availability and later approval.</summary>
public sealed partial class OnlineBookingService(
    IOnlineBookingRepository booking,
    IClinicRepository store,
    ISlotRepository slots,
    TimeProvider clock
)
{
    public const string Actor = "online-booking";
    public const int MaxPendingPerPhone = 2;
    public const int StepMinutes = 15;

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
            ? new(
                s.Enabled,
                s.Slug,
                s.MinNoticeHours,
                s.MaxDaysAhead,
                s.ServiceIds,
                s.Intro,
                s.Version,
                s.PrivacyNotice,
                s.PreIntakeEnabled
            )
            : null;

    public async Task<OnlineBookingSettingsView> SaveSettingsAsync(
        ClinicContext context,
        SaveOnlineBookingSettings request,
        CancellationToken ct
    )
    {
        var settings = await booking.GetSettingsAsync(context.ClinicId, ct);
        if ((settings?.Version ?? 0) != request.Version)
            throw new StaleVersionException();
        var isNew = settings is null;
        settings ??= new OnlineBookingSettings(context.ClinicId, request.Slug);
        var services = request.ServiceIds ?? [];
        var added = services.Except(settings.ServiceIds).ToArray();
        if (
            added.Length > 0
            && (await booking.ListServicesAsync(context.ClinicId, added, ct)).Count != added.Length
        )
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
            request.Intro,
            request.PrivacyNotice,
            request.PreIntakeEnabled
        );
        await booking.SaveSettingsAsync(settings, isNew, context, ct);
        return (await GetSettingsAsync(context.ClinicId, ct))!;
    }

    public async Task<PublicProfileView> GetProfileAsync(Guid clinic, CancellationToken ct) =>
        ProfileView(await booking.GetProfileAsync(clinic, ct) ?? new PublicProfile(clinic));

    public async Task<PublicProfileView> SaveProfileAsync(
        ClinicContext context,
        SavePublicProfile request,
        CancellationToken ct
    )
    {
        var profile = await booking.GetProfileAsync(context.ClinicId, ct);
        if ((profile?.Version ?? 0) != request.Version)
            throw new StaleVersionException();
        var isNew = profile is null;
        profile ??= new PublicProfile(context.ClinicId);
        profile.Update(
            request.Tagline,
            request.About,
            request.AddressLine,
            request.PostalCode,
            request.City,
            request.Phone,
            request.Email,
            request.OpeningHours,
            request.Highlights,
            request.ShowServices,
            request.ShowTeam,
            request.ShowEquipment,
            request.ShowContacts,
            request.PagePublished
        );
        await booking.SaveProfileAsync(profile, isNew, context, ct);
        return ProfileView(profile);
    }

    private static PublicProfileView ProfileView(PublicProfile p) =>
        new(
            p.Tagline,
            p.About,
            p.AddressLine,
            p.PostalCode,
            p.City,
            p.Phone,
            p.Email,
            p.OpeningHours,
            p.Highlights.ToArray(),
            p.ShowServices,
            p.ShowTeam,
            p.ShowEquipment,
            p.ShowContacts,
            p.Version,
            p.PagePublished
        );

    public Task<IReadOnlyList<PendingOnlineRequest>> ListPendingAsync(Guid clinic, CancellationToken ct) =>
        booking.ListPendingAsync(clinic, clock.GetUtcNow(), ct);

    public Task<PortalBookingRequests> ListPortalRequestsAsync(
        PublicBookingTarget target,
        string ownerId,
        int page,
        CancellationToken ct
    ) => booking.ListPortalRequestsAsync(target, ownerId, page, clock.GetUtcNow(), ct);

    public Task<PortalPreIntakeView?> GetPortalPreIntakeAsync(
        PublicBookingTarget target,
        string ownerId,
        Guid appointmentId,
        CancellationToken ct
    ) => booking.GetPortalPreIntakeAsync(target, ownerId, appointmentId, clock.GetUtcNow(), ct);

    public Task<PortalPreIntakeView> SavePortalPreIntakeAsync(
        PublicBookingTarget target,
        string ownerId,
        Guid appointmentId,
        SavePortalPreIntakeRequest request,
        CancellationToken ct
    ) => booking.SavePortalPreIntakeAsync(target, ownerId, appointmentId, request, clock.GetUtcNow(), ct);

    public Task<PortalPreIntakeView> RevokePortalPreIntakeAsync(
        PublicBookingTarget target,
        string ownerId,
        Guid appointmentId,
        int? version,
        CancellationToken ct
    ) => booking.RevokePortalPreIntakeAsync(target, ownerId, appointmentId, version, clock.GetUtcNow(), ct);

    public async Task<IReadOnlyList<PublicSlot>> GetProposalSlotsAsync(
        Guid clinic,
        Guid appointmentId,
        string date,
        CancellationToken ct
    )
    {
        Rules.Identifier(appointmentId, "Marcação");
        if (!DateOnly.TryParseExact(date, "yyyy-MM-dd", out var day))
            throw new DomainException("Indique a data no formato AAAA-MM-DD.");
        var request =
            await booking.GetProposalSlotTargetAsync(clinic, appointmentId, ct)
            ?? throw new NotFoundException();
        var now = clock.GetUtcNow();
        if (
            request.Origin != "Online"
            || !request.PendingApproval
            || request.Status != Domain.Enums.AppointmentStatus.Scheduled
        )
            throw new ConflictException("Este pedido já não aceita contrapropostas.");
        if (!request.HasPortalOwner || request.PatientAnonymized)
            throw new ConflictException(
                "Apenas pedidos associados à Área de cliente aceitam contrapropostas."
            );
        if (!request.PatientActive)
            throw new ConflictException("O paciente encontra-se inativo ou anonimizado.");
        if (!request.EffectiveExpiresAt.HasValue || request.EffectiveExpiresAt.Value <= now)
            throw new ConflictException(
                "Este pedido expirou. Contacte o paciente para combinar outro horário."
            );
        var settings = await booking.GetSettingsAsync(clinic, ct);
        if (settings is null || !settings.Enabled)
            throw new ConflictException("A marcação online não está ativa neste gabinete.");
        if (!settings.ServiceIds.Contains(request.ServiceId))
            return [];
        var (_, zone) = await booking.GetClinicAsync(clinic, ct);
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
        var practitioner = (await booking.ListBookablePractitionersAsync(clinic, ct)).SingleOrDefault(p =>
            p.Id == request.PractitionerId
        );
        if (practitioner is null)
            return [];
        var service = (await booking.ListServicesAsync(clinic, [request.ServiceId], ct)).SingleOrDefault();
        if (service is null || service.EquipmentId != request.EquipmentId)
            return [];
        var found = await slots.SearchManyAsync(
            clinic,
            [practitioner.Id],
            request.ServiceId,
            Align(from).ToUniversalTime(),
            to.ToUniversalTime(),
            StepMinutes,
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
            throw new DomainException("Versão inválida.");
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
            throw new DomainException("Versão de proposta inválida.");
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
            throw new DomainException("Versão de proposta inválida.");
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
    ) =>
        new AppointmentApplication(store, clock).ApproveOnlineAsync(
            context,
            id,
            version,
            ct,
            existingPatientId
        );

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
            await booking.ListBookablePractitionersAsync(target.ClinicId, ct),
            await booking.ListPublishedEquipmentForBookingAsync(target.ClinicId, ct),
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
            await booking.GetEnabledHomeAsync(target.ClinicId, slug, ct) ?? throw new NotFoundException();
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
            profile.ShowServices ? home.Services : [],
            profile.ShowTeam ? home.Team : [],
            profile.ShowEquipment ? home.Equipment : [],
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
        var practitioners = await booking.ListBookablePractitionersAsync(target.ClinicId, ct);
        return practitioners.Any(p => p.Id == practitionerId && p.ImageUrl is not null);
    }

    public async Task<bool> IsPublicEquipmentPhotoVisibleAsync(
        PublicBookingTarget target,
        Guid equipmentId,
        CancellationToken ct
    )
    {
        var settings = await PublicAccessSettings(target, ct);
        if (!settings.Enabled)
            return false;
        var equipment = await booking.ListPublishedEquipmentForBookingAsync(target.ClinicId, ct);
        return equipment.Any(item => item.Id == equipmentId && item.ImageUrl is not null);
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
        var services = await booking.ListServicesAsync(target.ClinicId, [serviceId], ct);
        var equipmentId = services.FirstOrDefault()?.EquipmentId;
        var found = await slots.SearchManyAsync(
            target.ClinicId,
            practitioners.Select(p => p.Id).ToArray(),
            serviceId,
            Align(from).ToUniversalTime(),
            to.ToUniversalTime(),
            StepMinutes,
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
            Phone = NormalizePhone(request.Phone),
            Email = Rules.Email(request.Email),
            StartsAt = AppointmentApplication.ParseInstant(request.StartsAt).ToString("O"),
        };
        var payload = JsonSerializer.Serialize(canonical);
        // Keep legacy anonymous hashes and bind signed-in retries to the original account.
        var hashInput = portalOwnerId is null ? payload : $"portal:{portalOwnerId}:{payload}";
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(hashInput)));
        return booking.ExecuteRequestAsync(
            target.ClinicId,
            key,
            hash,
            clock.GetUtcNow(),
            () => PrepareSubmissionAsync(target, canonical, ct),
            prepared => CommitSubmissionAsync(target, canonical, prepared, key, ct, portalOwnerId),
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
        var phone = NormalizePhone(request.Phone);
        var email = Rules.Email(request.Email);
        var settings = await Settings(target, ct);
        if (!settings.ServiceIds.Contains(request.ServiceId))
            throw new NotFoundException();
        var start = AppointmentApplication.ParseInstant(request.StartsAt);
        var (earliest, latest) = Window(settings);
        if (start < earliest || start > latest)
            throw new DomainException("Esse horário já não está disponível para marcação online.");

        // Only a slot the page would offer is accepted: inside working hours and free for that practitioner.
        // Slot search runs outside the clinic-wide public-booking lock so slow searches do not block other visitors.
        var practitioners = (await booking.ListBookablePractitionersAsync(target.ClinicId, ct))
            .Where(p => request.PractitionerId is null || p.Id == request.PractitionerId)
            .ToList();
        var found = await slots.SearchManyAsync(
            target.ClinicId,
            practitioners.Select(p => p.Id).ToArray(),
            request.ServiceId,
            start,
            start.AddHours(12),
            StepMinutes,
            ct
        );
        var free = practitioners.Where(p => found[p.Id].Items.Any(slot => slot.StartsAt == start)).ToList();
        if (free.Count == 0)
            throw new ConflictException(Taken);
        return new(name, phone, email, start, free[0].Id);
    }

    private async Task<OnlineBookingReceipt> CommitSubmissionAsync(
        PublicBookingTarget target,
        OnlineBookingRequest request,
        PreparedSubmission prepared,
        string key,
        CancellationToken ct,
        string? portalOwnerId
    )
    {
        var settings = await Settings(target, ct);
        if (!settings.ServiceIds.Contains(request.ServiceId))
            throw new NotFoundException();
        var now = clock.GetUtcNow();
        var (earliest, latest) = Window(settings);
        if (prepared.Start < earliest || prepared.Start > latest)
            throw new DomainException("Esse horário já não está disponível para marcação online.");
        if (
            await booking.CountPendingByPhoneAsync(target.ClinicId, prepared.Phone, now, ct)
            >= MaxPendingPerPhone
        )
            throw new ConflictException(
                "Já tem pedidos à espera de confirmação. O gabinete vai contactá-lo."
            );

        var context = new ClinicContext(target.ClinicId, Actor);
        var patient = await booking.CreateUnverifiedPatientAsync(
            target.ClinicId,
            prepared.Name,
            prepared.Phone,
            prepared.Email,
            now,
            ct
        );
        var created = await new AppointmentApplication(store, clock).ScheduleAsync(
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

    private const string Taken = "Esse horário acabou de ser ocupado. Escolha outro.";

    private async Task<OnlineBookingSettings> Settings(PublicBookingTarget target, CancellationToken ct) =>
        await booking.GetSettingsAsync(target.ClinicId, ct) is { Enabled: true } settings
            ? settings
            : throw new NotFoundException();

    private async Task<OnlineBookingSettings> PublicAccessSettings(
        PublicBookingTarget target,
        CancellationToken ct
    )
    {
        var settings = await booking.GetSettingsAsync(target.ClinicId, ct);
        if (settings is null)
            throw new NotFoundException();
        if (!settings.Enabled)
        {
            var profile = await booking.GetProfileAsync(target.ClinicId, ct);
            if (profile?.PagePublished != true)
                throw new NotFoundException();
        }
        return settings;
    }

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

    [GeneratedRegex(@"^(\+[1-9][0-9]{8,14}|[0-9]{9})$")]
    private static partial Regex PhonePattern();
}
