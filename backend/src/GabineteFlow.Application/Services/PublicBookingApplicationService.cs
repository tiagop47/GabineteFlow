using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Domain.Exceptions;

namespace GabineteFlow.Application.Services;

public sealed class PublicBookingApplicationService(
    IOnlineBookingRepository repository,
    IOrganizationModules modules,
    OnlineBookingService booking,
    IOrganizationDataScope scope
)
{
    public async Task<PublicBookingPage> GetPageAsync(string slug, CancellationToken ct)
    {
        var target = await ResolveAsync(slug, ct);
        using (scope.BeginOrganization(target.OrganizationId))
            return await booking.GetPageAsync(target, ct);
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
        using (scope.BeginOrganization(target.OrganizationId))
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
        using (scope.BeginOrganization(target.OrganizationId))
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
        PublicBookingTarget? target;
        using (scope.BeginSystem())
            target = await repository.FindEnabledBySlugAsync(valid, ct);
        if (
            target is null
            || !await modules.HasModuleAsync(target.OrganizationId, OnlineBookingModule.Code, ct)
        )
            throw new NotFoundException();
        return target;
    }
}
