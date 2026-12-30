using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Domain.Exceptions;
using GabineteFlow.Domain.Security;
using GabineteFlow.Scheduling.Abstractions;
using GabineteFlow.Scheduling.Services;
using GabineteFlow.Scheduling.SmartScheduling;
using GabineteFlow.Scheduling.SmartScheduling.Matching;

namespace GabineteFlow.Application.Services;

/// <summary>Reception use cases. The API enforces roles; this service also verifies the current company license.</summary>
public sealed class SmartSchedulingService(
    ISmartSchedulingRepository repository,
    IAppointmentApplication appointments,
    IWorkspaceCatalogRepository catalog,
    WaitlistMatcher matcher,
    TimeProvider clock,
    IOrganizationModules modules,
    AppointmentConfirmationOptions signing,
    IWaitlistOfferNotificationSender notifications
) : ISmartSchedulingService
{
    private readonly byte[] offerKey = WaitlistOfferToken.DeriveKey(signing.SigningKey);

    public async Task<PagedResult<WaitlistEntryView>> ListAsync(Guid clinic, int page, CancellationToken ct)
    {
        await LicensedOrganizationAsync(clinic, ct);
        if (page is < 1 or > 10000)
        {
            throw new DomainException("Página inválida.");
        }

        return await repository.ListAsync(clinic, page, ct);
    }

    public async Task<CreatedResourceView> AddAsync(
        ClinicContext context,
        AddWaitlistEntry request,
        CancellationToken ct
    )
    {
        var organization = await LicensedOrganizationAsync(context.ClinicId, ct);
        var duration = await repository.GetServiceDurationForPatientAsync(
            context.ClinicId,
            organization,
            request.PatientId,
            request.ServiceId,
            ct
        );
        if (
            request.PreferredPractitionerId is Guid person
            && !(await ActivePractitionersAsync(context.ClinicId, ct)).Contains(person)
        )
        {
            throw new NotFoundException();
        }

        var entry = new WaitlistEntry(
            context.ClinicId,
            organization,
            request.PatientId,
            request.ServiceId,
            request.PreferredPractitionerId,
            AppointmentApplication.ParseInstant(request.EarliestStart),
            AppointmentApplication.ParseInstant(request.LatestEnd),
            clock.GetUtcNow()
        );
        if (entry.LatestEnd - entry.EarliestStart < TimeSpan.FromMinutes(duration))
        {
            throw new DomainException("O intervalo é demasiado curto para o serviço.");
        }

        await repository.AddAsync(context, entry, ct);
        return new CreatedResourceView(entry.Id, entry.Version);
    }

    public async Task<IReadOnlyList<VacancyView>> VacanciesAsync(Guid clinic, CancellationToken ct)
    {
        await LicensedOrganizationAsync(clinic, ct);
        return await repository.ListVacanciesAsync(clinic, await ActivePractitionersAsync(clinic, ct), ct);
    }

    public async Task<IReadOnlyList<WaitlistSuggestion>> SuggestionsAsync(
        Guid clinic,
        Guid vacancyId,
        CancellationToken ct
    )
    {
        await LicensedOrganizationAsync(clinic, ct);
        var vacancy = await VacancyAsync(clinic, vacancyId, ct);
        var suggestions = await MatchAsync(vacancy, ct);
        if (suggestions.Count == 0)
            return suggestions;

        var pending = await repository.ListOffersAsync(clinic, vacancyId, ct, pendingOnly: true);
        var now = clock.GetUtcNow();
        var active = pending.Where(x => !x.Offer.HasElapsed(now)).ToLookup(x => x.Offer.WaitlistEntryId);
        return suggestions
            .Select(s =>
            {
                var current = active[s.EntryId]
                    .FirstOrDefault(x =>
                        x.Offer.PractitionerId == s.PractitionerId && x.Offer.StartsAt == s.StartsAt
                    );
                return s with { ActiveOffer = current is null ? null : Summary(current, now) };
            })
            .ToList();
    }

    public async Task<IReadOnlyList<WaitlistOfferSummaryView>> ListOffersAsync(
        Guid clinic,
        Guid? vacancyId,
        CancellationToken ct
    )
    {
        await LicensedOrganizationAsync(clinic, ct);
        var offers = await repository.ListOffersAsync(clinic, vacancyId, ct);
        var now = clock.GetUtcNow();
        return offers.Select(x => Summary(x, now)).ToList();
    }

    public async Task<WaitlistOfferSummaryView> CreateOfferAsync(
        ClinicContext context,
        Guid entryId,
        CreateWaitlistOfferRequest request,
        CancellationToken ct
    )
    {
        var organization = await LicensedOrganizationAsync(context.ClinicId, ct);
        var minutes = request.ExpiresInMinutes ?? 120;
        if (minutes is < 15 or > 1440)
            throw new DomainException("Indique um prazo entre 15 e 1440 minutos.");

        Guid? patientId = null;
        var details = await repository.CreateOfferAsync(
            context,
            entryId,
            request.Version,
            async (entry, token) =>
            {
                var suggestion = await ValidateSuggestionAsync(entry, request.Selection(), token);
                patientId = entry.PatientId;
                var now = clock.GetUtcNow();
                var deadline = now.AddMinutes(minutes);
                var expiry = deadline < suggestion.StartsAt ? deadline : suggestion.StartsAt;
                if (expiry <= now)
                    throw new ConflictException("Esta oferta de vaga expirou.");
                return new WaitlistOffer(
                    context.ClinicId,
                    organization,
                    entry.Id,
                    request.VacancyId,
                    suggestion.ServiceId,
                    suggestion.PractitionerId,
                    suggestion.EquipmentId,
                    suggestion.StartsAt,
                    suggestion.EndsAt,
                    now,
                    expiry
                );
            },
            ct
        );

        // The creation transaction has committed. A provider call must never hold a scheduling lock.
        var summary = Summary(details, clock.GetUtcNow());
        if (!request.SendEmail || summary.PublicToken is null)
            return summary;

        Action<WaitlistOffer> record;
        if (patientId is not Guid activePatient)
            record = offer => offer.MarkNoEmail();
        else
        {
            var recipient = await repository.GetActivePatientEmailAsync(
                context.ClinicId,
                organization,
                activePatient,
                ct
            );
            if (string.IsNullOrWhiteSpace(recipient))
                record = offer => offer.MarkNoEmail();
            else
            {
                var sent = await SendAsync(
                    new WaitlistOfferEmailNotification(
                        organization,
                        context.ClinicId,
                        activePatient,
                        details.ClinicName,
                        recipient,
                        details.ServiceName,
                        details.PractitionerName,
                        summary.StartsAt,
                        summary.EndsAt,
                        details.TimeZone,
                        summary.ExpiresAtUtc,
                        summary.PublicToken
                    ),
                    ct
                );
                var sentAt = clock.GetUtcNow();
                record = sent ? offer => offer.MarkEmailSent(sentAt) : offer => offer.MarkEmailFailed();
            }
        }

        var updated = await repository.RecordDeliveryAsync(context.ClinicId, summary.Id, record, ct);
        return Summary(details with { Offer = updated }, clock.GetUtcNow());
    }

    public async Task CancelOfferAsync(ClinicContext context, Guid offerId, CancellationToken ct)
    {
        await LicensedOrganizationAsync(context.ClinicId, ct);
        await repository.CancelOfferAsync(context, offerId, ct);
    }

    private async Task<bool> SendAsync(WaitlistOfferEmailNotification message, CancellationToken ct)
    {
        try
        {
            return await notifications.SendOfferEmailAsync(message, ct);
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            // Provider exceptions may contain the recipient or bearer URL. Only store the outcome.
            return false;
        }
    }

    private WaitlistOfferSummaryView Summary(WaitlistOfferDetails details, DateTimeOffset now)
    {
        var offer = details.Offer;
        var status = offer.EffectiveStatus(now);
        return new(
            offer.Id,
            offer.WaitlistEntryId,
            offer.VacancyId,
            offer.ServiceId,
            details.ServiceName,
            offer.PractitionerId,
            details.PractitionerName,
            offer.EquipmentId,
            offer.StartsAt,
            offer.EndsAt,
            status,
            offer.CreatedAtUtc,
            offer.ExpiresAtUtc,
            offer.ClaimedAtUtc,
            offer.DeclinedAtUtc,
            offer.AppointmentId,
            offer.EmailDeliveryStatus,
            offer.EmailSentAtUtc,
            status == "Pending"
                ? WaitlistOfferToken.Create(
                    offer.ClinicId,
                    offer.Id,
                    offer.StartsAt,
                    offer.ExpiresAtUtc,
                    offerKey
                )
                : null
        );
    }

    public async Task<CreatedAppointment> ApproveAsync(
        ClinicContext context,
        Guid id,
        ApproveWaitlistSuggestion request,
        CancellationToken ct
    )
    {
        await LicensedOrganizationAsync(context.ClinicId, ct);
        return await repository.ApproveAtomicallyAsync(
            context,
            id,
            request.VacancyId,
            request.Version,
            (entry, token) => ScheduleSuggestionAsync(context, entry, request, token),
            ct
        );
    }

    public async Task CancelAsync(ClinicContext context, Guid id, int version, CancellationToken ct)
    {
        await LicensedOrganizationAsync(context.ClinicId, ct);
        await repository.CancelAsync(context, id, version, ct);
    }

    private async Task<CreatedAppointment> ScheduleSuggestionAsync(
        ClinicContext context,
        WaitlistEntry entry,
        ApproveWaitlistSuggestion request,
        CancellationToken ct
    )
    {
        var suggestion = await ValidateSuggestionAsync(entry, request, ct);
        CreatedAppointment result;
        try
        {
            result = await appointments.ScheduleAsync(
                context,
                new ScheduleAppointment(
                    entry.PatientId,
                    entry.ServiceId,
                    suggestion.PractitionerId,
                    suggestion.StartsAt.ToString("O")
                ),
                $"waitlist:{entry.Id}",
                ct
            );
        }
        catch (Exception ex) when (ex is NotFoundException or DomainException)
        {
            throw new ConflictException("A sugestão deixou de estar disponível. Atualize as vagas.");
        }

        // Scheduling reads the catalogue again and writes inside this transaction.
        var booked = result.Appointment;
        var equipmentId = await repository.GetAppointmentEquipmentAsync(context.ClinicId, booked.Id, ct);
        request.EnsureMatches(
            booked.StartsAt,
            booked.EndsAt,
            booked.ServiceId,
            booked.PractitionerId,
            equipmentId
        );
        return result;
    }

    private async Task<WaitlistSuggestion> ValidateSuggestionAsync(
        WaitlistEntry entry,
        ApproveWaitlistSuggestion request,
        CancellationToken ct
    )
    {
        var vacancy = await VacancyAsync(entry.ClinicId, request.VacancyId, ct);
        var suggestion =
            (await MatchAsync(vacancy, ct)).SingleOrDefault(s => s.EntryId == entry.Id)
            ?? throw new ConflictException("A sugestão deixou de estar disponível. Atualize as vagas.");
        request.EnsureMatches(
            suggestion.StartsAt,
            suggestion.EndsAt,
            suggestion.ServiceId,
            suggestion.PractitionerId,
            suggestion.EquipmentId
        );
        return suggestion;
    }

    private async Task<Guid[]> ActivePractitionersAsync(Guid clinic, CancellationToken ct)
    {
        return (await catalog.ListPractitionersAsync(clinic, ct))
            .Where(p => p.Active)
            .Select(p => p.Id)
            .ToArray();
    }

    private async Task<AppointmentVacancy> VacancyAsync(Guid clinic, Guid id, CancellationToken ct)
    {
        return await repository.GetVacancyAsync(clinic, id, await ActivePractitionersAsync(clinic, ct), ct);
    }

    private async Task<IReadOnlyList<WaitlistSuggestion>> MatchAsync(
        AppointmentVacancy vacancy,
        CancellationToken ct
    )
    {
        var clinic = vacancy.ClinicId;
        var candidates = await repository.ListCandidatesAsync(vacancy, ct);
        var matches = matcher.FindMatches(
            new SmartSchedulingContext(
                vacancy.OrganizationId,
                new HashSet<Guid> { clinic },
                new HashSet<string> { SmartSchedulingModule.Code }
            ),
            vacancy,
            candidates.Select(c => new WaitlistCandidate(
                c.Entry.Id,
                c.Entry.OrganizationId,
                c.Entry.PatientId,
                c.Entry.ServiceId,
                c.DurationMinutes,
                new HashSet<Guid> { clinic },
                c.Entry.PreferredPractitionerId,
                [new AvailabilityWindow(c.Entry.EarliestStart, c.Entry.LatestEnd)],
                c.Entry.RequestedAt
            )),
            clock.GetUtcNow()
        );
        var result = new List<WaitlistSuggestion>();
        foreach (var match in matches)
        {
            var candidate = candidates.Single(c => c.Entry.Id == match.EntryId);
            result.Add(
                new WaitlistSuggestion(
                    match.EntryId,
                    candidate.Entry.Version,
                    candidate.Name,
                    candidate.Phone,
                    match.StartsAt,
                    match.EndsAt,
                    vacancy.ServiceId,
                    vacancy.PractitionerId,
                    candidate.EquipmentId,
                    candidate.Email
                )
            );
        }

        return result;
    }

    private async Task<Guid> LicensedOrganizationAsync(Guid clinic, CancellationToken ct)
    {
        var organization = await catalog.GetOrganizationIdAsync(clinic, ct);
        if (!await modules.HasModuleAsync(organization, SmartSchedulingModule.Code, ct))
        {
            throw new NotFoundException();
        }

        return organization;
    }
}
