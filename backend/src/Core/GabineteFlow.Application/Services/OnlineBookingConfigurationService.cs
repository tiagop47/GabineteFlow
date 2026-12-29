using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Domain.Exceptions;

namespace GabineteFlow.Application.Services;

public sealed class OnlineBookingConfigurationService(
    IOnlineBookingConfigurationRepository booking,
    IWorkspaceCatalogRepository store
)
{
    public async Task<OnlineBookingReadiness> GetReadinessAsync(Guid clinic, CancellationToken ct)
    {
        var bookable = await booking.ListBookablePractitionersAsync(clinic, ct);
        var ids = bookable.Select(person => person.Id).ToHashSet();
        var unavailable = (await store.ListPractitionersAsync(clinic, ct))
            .Where(person => person.Active && !ids.Contains(person.Id))
            .ToArray();
        var subjectIds = bookable.Select(p => p.Id).Concat(unavailable.Select(p => p.Id)).ToArray();
        var withPhoto =
            subjectIds.Length > 0
                ? await booking.ListPublishedPhotoSubjectIdsAsync(clinic, subjectIds, ct)
                : new HashSet<Guid>();
        return new OnlineBookingReadiness(
            bookable
                .Select(person => new ReadinessPractitioner(
                    person.Id,
                    person.Name,
                    person.ImageUrl,
                    withPhoto.Contains(person.Id)
                ))
                .ToArray(),
            unavailable
                .Select(person => new ReadinessPractitioner(
                    person.Id,
                    person.Name,
                    HasPublishedPhoto: withPhoto.Contains(person.Id)
                ))
                .ToArray()
        );
    }

    public async Task<OnlineBookingSettingsView?> GetSettingsAsync(Guid clinic, CancellationToken ct)
    {
        return await booking.GetSettingsAsync(clinic, ct) is { } s
            ? new OnlineBookingSettingsView(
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
    }

    public async Task<OnlineBookingSettingsView> SaveSettingsAsync(
        ClinicContext context,
        SaveOnlineBookingSettings request,
        CancellationToken ct
    )
    {
        var settings = await booking.GetSettingsAsync(context.ClinicId, ct);
        if ((settings?.Version ?? 0) != request.Version)
        {
            throw new StaleVersionException();
        }

        var isNew = settings is null;
        settings ??= new OnlineBookingSettings(context.ClinicId, request.Slug);
        var services = request.ServiceIds ?? [];
        var added = services.Except(settings.ServiceIds).ToArray();
        if (
            added.Length > 0
            && (await booking.ListServicesAsync(context.ClinicId, added, ct)).Count != added.Length
        )
        {
            throw new DomainException(
                "Um dos serviços escolhidos não existe ou está inativo neste gabinete."
            );
        }

        if (
            request.Enabled
            && (await booking.ListBookablePractitionersAsync(context.ClinicId, ct)).Count == 0
        )
        {
            throw new DomainException(
                "Configure a disponibilidade de pelo menos um profissional antes de ativar a marcação online."
            );
        }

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

    public async Task<PublicProfileView> GetProfileAsync(Guid clinic, CancellationToken ct)
    {
        return ProfileView(
            await booking.GetProfileAsync(clinic, ct) ?? new PublicProfile(clinic),
            await booking.HasCoverPhotoAsync(clinic, ct)
        );
    }

    public async Task<PublicProfileView> SaveProfileAsync(
        ClinicContext context,
        SavePublicProfile request,
        CancellationToken ct
    )
    {
        var profile = await booking.GetProfileAsync(context.ClinicId, ct);
        if ((profile?.Version ?? 0) != request.Version)
        {
            throw new StaleVersionException();
        }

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
            request.PagePublished,
            request.ShowPrices
        );
        await booking.SaveProfileAsync(profile, isNew, context, ct);
        return ProfileView(profile, await booking.HasCoverPhotoAsync(context.ClinicId, ct));
    }

    private static PublicProfileView ProfileView(PublicProfile p, bool hasCoverPhoto)
    {
        return new PublicProfileView(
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
            p.PagePublished,
            hasCoverPhoto,
            p.ShowPrices
        );
    }
}
