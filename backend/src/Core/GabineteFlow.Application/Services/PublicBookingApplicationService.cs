using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Domain.Exceptions;
using Microsoft.Extensions.Logging;

namespace GabineteFlow.Application.Services;

public sealed class PublicBookingApplicationService(
    IOnlineBookingPublicCatalogRepository catalog,
    IOnlineBookingPortalRepository portal,
    IOrganizationModules modules,
    OnlineBookingService booking,
    OnlineBookingPhotoService photos,
    IPublicStoreDirectory stores,
    ILogger<PublicBookingApplicationService> logger
)
{
    public async Task<PublicBookingPage> GetPageAsync(string slug, CancellationToken ct)
    {
        var target = await ResolveAsync(slug, ct);
        return await booking.GetPageAsync(target, ct);
    }

    public async Task<PublicHomePage> GetHomeAsync(string slug, CancellationToken ct)
    {
        var valid = NormalizeSlug(slug);
        var target = await ResolvePublicPageAsync(valid, ct);
        var home = await booking.GetHomeAsync(target, valid, ct);
        return await HasOtherPublishedStoreAsync(target, ct) ? home with { HasOtherStores = true } : home;
    }

    public async Task<PublicCompanyHomePage> GetCompanyHomeAsync(CancellationToken ct)
    {
        var scope = await stores.GetScopeAsync(ct);
        if (
            scope is null
            || scope.ClinicIds.Count == 0
            || !await modules.HasModuleAsync(scope.OrganizationId, OnlineBookingModule.Code, ct)
        )
        {
            return new PublicCompanyHomePage("", []);
        }

        var rows = await catalog.ListPublishedStoresAsync(scope.OrganizationId, scope.ClinicIds, ct);
        var built = new List<(Guid ClinicId, PublicHomePage Home)>(rows.Count);
        foreach (var row in rows)
        {
            try
            {
                var home = await booking.GetHomeAsync(
                    new PublicBookingTarget(row.ClinicId, scope.OrganizationId) { ClinicName = row.Name },
                    row.Slug,
                    ct
                );
                built.Add((row.ClinicId, home));
            }
            catch (NotFoundException)
            {
                // Zone became unpublished or changed slug concurrently: omit it rather than failing the company page.
            }
        }

        var currentScope = await stores.GetScopeAsync(ct);
        if (
            currentScope is null
            || currentScope.OrganizationId != scope.OrganizationId
            || !await modules.HasModuleAsync(currentScope.OrganizationId, OnlineBookingModule.Code, ct)
        )
        {
            return new PublicCompanyHomePage("", []);
        }

        var activeIds = currentScope.ClinicIds.ToHashSet();
        var active = built
            .Where(item => activeIds.Contains(item.ClinicId))
            .Select(item => item.Home)
            .ToList();
        var hasOtherStores = active.Count > 1;
        var zones = active.Select(home => home with { HasOtherStores = hasOtherStores }).ToList();
        var companyName =
            currentScope.OrganizationName
            ?? scope.OrganizationName
            ?? zones.FirstOrDefault()?.ClinicName
            ?? "";
        return new PublicCompanyHomePage(companyName, zones);
    }

    /// <summary>
    ///     Published stores of the installation for the anonymous chooser (/lojas). Empty while the
    ///     company is not provisioned, inactive or the OnlineBooking module is not licensed; unpublished and
    ///     inactive establishments never appear.
    /// </summary>
    public async Task<PublicStoreList> GetStoresAsync(CancellationToken ct)
    {
        var scope = await stores.GetScopeAsync(ct);
        if (scope is null || scope.ClinicIds.Count == 0)
        {
            return new PublicStoreList([]);
        }

        if (!await modules.HasModuleAsync(scope.OrganizationId, OnlineBookingModule.Code, ct))
        {
            return new PublicStoreList([]);
        }

        var rows = await catalog.ListPublishedStoresAsync(scope.OrganizationId, scope.ClinicIds, ct);
        return new PublicStoreList(rows.Select(MapStore).ToList());
    }

    /// <summary>
    ///     The store directory is auxiliary: a failure there must not take the clinic page down.
    ///     Only technical type names reach the log — provider and database errors may quote data.
    /// </summary>
    private async Task<bool> HasOtherPublishedStoreAsync(PublicBookingTarget target, CancellationToken ct)
    {
        try
        {
            var scope = await stores.GetScopeAsync(ct);
            if (scope is null || scope.OrganizationId != target.OrganizationId || scope.ClinicIds.Count < 2)
            {
                return false;
            }

            var rows = await catalog.ListPublishedStoresAsync(scope.OrganizationId, scope.ClinicIds, ct);
            return rows.Any(row => row.ClinicId != target.ClinicId);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogWarning("Public home: published-store check failed ({ErrorTypes}).", DescribeTypes(ex));
            return false;
        }
    }

    private static string DescribeTypes(Exception exception)
    {
        var types = new List<string>(4);
        for (
            var current = exception;
            current is not null && types.Count < 4;
            current = current.InnerException
        )
        {
            types.Add(current.GetType().Name);
        }

        return string.Join('>', types);
    }

    private static PublicStoreItem MapStore(PublicStoreRow row)
    {
        return new PublicStoreItem(
            row.Slug,
            row.Name,
            row.AddressLine,
            row.PostalCode,
            row.City,
            row.Phone,
            row.HasCoverImage ? $"/api/public/booking/{Uri.EscapeDataString(row.Slug)}/cover" : null,
            row.BookingEnabled
        );
    }

    public async Task<byte[]> GetCoverAsync(string slug, CancellationToken ct)
    {
        var valid = NormalizeSlug(slug);
        var target = await ResolvePublicPageAsync(valid, ct);
        return await catalog.GetCoverImageAsync(target.ClinicId, valid, ct) is { Length: > 0 } png
            ? png
            : throw new NotFoundException();
    }

    public async Task<byte[]> GetPhotoAsync(string slug, Guid subjectId, CancellationToken ct)
    {
        var target = await ResolveActivePublicAccessAsync(slug, ct);

        if (await booking.IsPublicPractitionerPhotoVisibleAsync(target, subjectId, ct))
        {
            return await photos.GetPublishedAsync(target.ClinicId, subjectId, ct);
        }

        if (await booking.IsPublicEquipmentPhotoVisibleAsync(target, subjectId, ct))
        {
            return await photos.GetPublishedEquipmentAsync(target.ClinicId, subjectId, ct);
        }

        throw new NotFoundException();
    }

    public async Task<PublicBookingPrivacy> GetPrivacyAsync(string slug, CancellationToken ct)
    {
        var target = await ResolveActivePublicAccessAsync(slug, ct);
        return await booking.GetPrivacyAsync(target, ct);
    }

    public async Task<IReadOnlyList<PublicSlot>> GetSlotsAsync(
        string slug,
        Guid serviceId,
        Guid? practitionerId,
        string date,
        CancellationToken ct
    )
    {
        var target = await ResolveAsync(slug, ct);
        return await booking.GetSlotsAsync(target, serviceId, practitionerId, date, ct);
    }

    public async Task<IReadOnlyList<PublicEquipmentAvailability>> GetEquipmentAvailabilityAsync(
        string slug,
        CancellationToken ct
    )
    {
        var target = await ResolveAsync(slug, ct);
        return await booking.GetEquipmentAvailabilityAsync(target, ct);
    }

    public Task<IReadOnlyList<PublicEquipmentAvailability>> GetEquipmentAvailabilityAsync(
        PublicBookingTarget target,
        CancellationToken ct
    )
    {
        return booking.GetEquipmentAvailabilityAsync(target, ct);
    }

    public Task<OnlineBookingReceipt> RequestAsync(
        PublicBookingTarget target,
        OnlineBookingRequest request,
        string key,
        string? portalOwnerId,
        CancellationToken ct
    )
    {
        return booking.RequestAsync(target, request, key, ct, portalOwnerId);
    }

    public Task<PortalBookingRequests> ListPortalRequestsAsync(
        PublicBookingTarget target,
        string ownerId,
        int page,
        CancellationToken ct
    )
    {
        return booking.ListPortalRequestsAsync(target, ownerId, page, ct);
    }

    public Task<PortalOwnContact?> GetPortalOwnContactAsync(
        PublicBookingTarget target,
        string ownerId,
        CancellationToken ct
    )
    {
        return portal.GetPortalOwnContactAsync(target, ownerId, ct);
    }

    public Task<PortalBookingRequest> AcceptProposalAsync(
        PublicBookingTarget target,
        string ownerId,
        Guid appointmentId,
        int proposalVersion,
        CancellationToken ct
    )
    {
        return booking.AcceptProposalAsync(
            target,
            ownerId,
            appointmentId,
            proposalVersion,
            token => modules.HasModuleAsync(target.OrganizationId, OnlineBookingModule.Code, token),
            ct
        );
    }

    public Task<PortalBookingRequest> DeclineProposalAsync(
        PublicBookingTarget target,
        string ownerId,
        Guid appointmentId,
        int proposalVersion,
        CancellationToken ct
    )
    {
        return booking.DeclineProposalAsync(
            target,
            ownerId,
            appointmentId,
            proposalVersion,
            token => modules.HasModuleAsync(target.OrganizationId, OnlineBookingModule.Code, token),
            ct
        );
    }

    public async Task<PublicBookingTarget> ResolveAsync(string slug, CancellationToken ct)
    {
        return await RequireActiveAsync(await ResolveEnabledAsync(NormalizeSlug(slug), ct), ct);
    }

    public async Task<PublicBookingTarget> ResolvePortalAccessAsync(string slug, CancellationToken ct)
    {
        return await RequireLicensedAsync(
            await catalog.FindPortalAccessBySlugAsync(NormalizeSlug(slug), ct),
            ct
        );
    }

    public Task<PortalPreIntakeView?> GetPortalPreIntakeAsync(
        PublicBookingTarget target,
        string ownerId,
        Guid appointmentId,
        CancellationToken ct
    )
    {
        return booking.GetPortalPreIntakeAsync(target, ownerId, appointmentId, ct);
    }

    public Task<PortalPreIntakeView> SavePortalPreIntakeAsync(
        PublicBookingTarget target,
        string ownerId,
        Guid appointmentId,
        SavePortalPreIntakeRequest request,
        CancellationToken ct
    )
    {
        return booking.SavePortalPreIntakeAsync(target, ownerId, appointmentId, request, ct);
    }

    public Task<PortalPreIntakeView> RevokePortalPreIntakeAsync(
        PublicBookingTarget target,
        string ownerId,
        Guid appointmentId,
        int? version,
        CancellationToken ct
    )
    {
        return booking.RevokePortalPreIntakeAsync(target, ownerId, appointmentId, version, ct);
    }

    public async Task<PublicBookingTarget> ResolvePublicAccessAsync(string slug, CancellationToken ct)
    {
        return await RequireLicensedAsync(
            await catalog.FindPublicAccessBySlugAsync(NormalizeSlug(slug), ct),
            ct
        );
    }

    /// <summary>
    ///     For content of the establishment itself, also behind a portal session. The customer's own data
    ///     uses <see cref="ResolvePublicAccessAsync" />, which stays available while it is suspended.
    /// </summary>
    public async Task<PublicBookingTarget> ResolveActivePublicAccessAsync(string slug, CancellationToken ct)
    {
        return await RequireActiveAsync(await ResolvePublicAccessAsync(slug, ct), ct);
    }

    private static string NormalizeSlug(string slug)
    {
        try
        {
            return OnlineBookingSettings.ValidSlug(slug);
        }
        catch (DomainException)
        {
            throw new NotFoundException();
        }
    }

    private async Task<PublicBookingTarget> ResolveEnabledAsync(string slug, CancellationToken ct)
    {
        return await RequireLicensedAsync(await catalog.FindEnabledBySlugAsync(slug, ct), ct);
    }

    private async Task<PublicBookingTarget> ResolvePublicPageAsync(string slug, CancellationToken ct)
    {
        return await RequireActiveAsync(
            await RequireLicensedAsync(await catalog.FindPublicPageBySlugAsync(slug, ct), ct),
            ct
        );
    }

    // Suspended establishments answer 404 like unknown slugs on every public read and booking write.
    // Portal-own-data resolvers stay open so customers keep session, requests, decline and consent rights.
    private async Task<PublicBookingTarget> RequireActiveAsync(
        PublicBookingTarget target,
        CancellationToken ct
    )
    {
        if (!await stores.IsActiveAsync(target.ClinicId, ct))
        {
            throw new NotFoundException();
        }

        return target;
    }

    private async Task<PublicBookingTarget> RequireLicensedAsync(
        PublicBookingTarget? target,
        CancellationToken ct
    )
    {
        if (
            target is null
            || !await modules.HasModuleAsync(target.OrganizationId, OnlineBookingModule.Code, ct)
        )
        {
            throw new NotFoundException();
        }

        return target;
    }
}
