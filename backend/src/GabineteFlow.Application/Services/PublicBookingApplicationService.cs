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

    public async Task<byte[]> GetPhotoAsync(string slug, Guid practitionerId, CancellationToken ct)
    {
        var target = await ResolveAsync(slug, ct);
        var page = await booking.GetPageAsync(target, ct);
        if (!page.Practitioners.Any(p => p.Id == practitionerId && p.ImageUrl is not null))
            throw new NotFoundException();
        return await photos.GetPublishedAsync(target.ClinicId, practitionerId, ct);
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

    public async Task<OnlineBookingReceipt> RequestAsync(
        string slug,
        OnlineBookingRequest request,
        string key,
        CancellationToken ct
    )
    {
        var target = await ResolveAsync(slug, ct);
        return await booking.RequestAsync(target, request, key, ct);
    }

    private async Task<PublicBookingTarget> ResolveAsync(string slug, CancellationToken ct)
    {
        string valid;
        try
        {
            valid = OnlineBookingSettings.ValidSlug(slug);
        }
        catch (DomainException)
        {
            throw new NotFoundException();
        }
        var target = await repository.FindEnabledBySlugAsync(valid, ct);
        if (
            target is null
            || !await modules.HasModuleAsync(target.OrganizationId, OnlineBookingModule.Code, ct)
        )
            throw new NotFoundException();
        return target;
    }
}
