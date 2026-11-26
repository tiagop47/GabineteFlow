using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Domain.Exceptions;

namespace GabineteFlow.Application.Services;

public sealed class PublicBookingApplicationService(
    IOnlineBookingRepository repository,
    IOrganizationModules modules,
    OnlineBookingService booking,
    OnlineBookingPhotoService photos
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
        return await booking.GetHomeAsync(target, valid, ct);
    }

    public async Task<byte[]> GetCoverAsync(string slug, CancellationToken ct)
    {
        var valid = NormalizeSlug(slug);
        var target = await ResolvePublicPageAsync(valid, ct);
        return await repository.GetCoverImageAsync(target.ClinicId, valid, ct) is { Length: > 0 } png
            ? png
            : throw new NotFoundException();
    }

    public async Task<byte[]> GetPhotoAsync(string slug, Guid subjectId, CancellationToken ct)
    {
        var target = await ResolvePublicAccessAsync(slug, ct);
        if (await booking.IsPublicPractitionerPhotoVisibleAsync(target, subjectId, ct))
            return await photos.GetPublishedAsync(target.ClinicId, subjectId, ct);
        if (await booking.IsPublicEquipmentPhotoVisibleAsync(target, subjectId, ct))
            return await photos.GetPublishedEquipmentAsync(target.ClinicId, subjectId, ct);
        throw new NotFoundException();
    }

    public async Task<PublicBookingPrivacy> GetPrivacyAsync(string slug, CancellationToken ct)
    {
        var target = await ResolvePublicAccessAsync(slug, ct);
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

    public Task<OnlineBookingReceipt> RequestAsync(
        PublicBookingTarget target,
        OnlineBookingRequest request,
        string key,
        string? portalOwnerId,
        CancellationToken ct
    ) => booking.RequestAsync(target, request, key, ct, portalOwnerId);

    public Task<PortalBookingRequests> ListPortalRequestsAsync(
        PublicBookingTarget target,
        string ownerId,
        int page,
        CancellationToken ct
    ) => booking.ListPortalRequestsAsync(target, ownerId, page, ct);

    public Task<PortalOwnContact?> GetPortalOwnContactAsync(
        PublicBookingTarget target,
        string ownerId,
        CancellationToken ct
    ) => repository.GetPortalOwnContactAsync(target, ownerId, ct);

    public Task<PortalBookingRequest> AcceptProposalAsync(
        PublicBookingTarget target,
        string ownerId,
        Guid appointmentId,
        int proposalVersion,
        CancellationToken ct
    ) =>
        booking.AcceptProposalAsync(
            target,
            ownerId,
            appointmentId,
            proposalVersion,
            token => modules.HasModuleAsync(target.OrganizationId, OnlineBookingModule.Code, token),
            ct
        );

    public Task<PortalBookingRequest> DeclineProposalAsync(
        PublicBookingTarget target,
        string ownerId,
        Guid appointmentId,
        int proposalVersion,
        CancellationToken ct
    ) =>
        booking.DeclineProposalAsync(
            target,
            ownerId,
            appointmentId,
            proposalVersion,
            token => modules.HasModuleAsync(target.OrganizationId, OnlineBookingModule.Code, token),
            ct
        );

    public async Task<PublicBookingTarget> ResolveAsync(string slug, CancellationToken ct) =>
        await ResolveEnabledAsync(NormalizeSlug(slug), ct);

    public async Task<PublicBookingTarget> ResolvePortalAccessAsync(string slug, CancellationToken ct) =>
        await RequireLicensedAsync(await repository.FindPortalAccessBySlugAsync(NormalizeSlug(slug), ct), ct);

    public Task<PortalPreIntakeView?> GetPortalPreIntakeAsync(
        PublicBookingTarget target,
        string ownerId,
        Guid appointmentId,
        CancellationToken ct
    ) => booking.GetPortalPreIntakeAsync(target, ownerId, appointmentId, ct);

    public Task<PortalPreIntakeView> SavePortalPreIntakeAsync(
        PublicBookingTarget target,
        string ownerId,
        Guid appointmentId,
        SavePortalPreIntakeRequest request,
        CancellationToken ct
    ) => booking.SavePortalPreIntakeAsync(target, ownerId, appointmentId, request, ct);

    public Task<PortalPreIntakeView> RevokePortalPreIntakeAsync(
        PublicBookingTarget target,
        string ownerId,
        Guid appointmentId,
        int? version,
        CancellationToken ct
    ) => booking.RevokePortalPreIntakeAsync(target, ownerId, appointmentId, version, ct);

    public async Task<PublicBookingTarget> ResolvePublicAccessAsync(string slug, CancellationToken ct) =>
        await RequireLicensedAsync(await repository.FindPublicAccessBySlugAsync(NormalizeSlug(slug), ct), ct);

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

    private async Task<PublicBookingTarget> ResolveEnabledAsync(string slug, CancellationToken ct) =>
        await RequireLicensedAsync(await repository.FindEnabledBySlugAsync(slug, ct), ct);

    private async Task<PublicBookingTarget> ResolvePublicPageAsync(string slug, CancellationToken ct) =>
        await RequireLicensedAsync(await repository.FindPublicPageBySlugAsync(slug, ct), ct);

    private async Task<PublicBookingTarget> RequireLicensedAsync(
        PublicBookingTarget? target,
        CancellationToken ct
    )
    {
        if (
            target is null
            || !await modules.HasModuleAsync(target.OrganizationId, OnlineBookingModule.Code, ct)
        )
            throw new NotFoundException();
        return target;
    }
}
