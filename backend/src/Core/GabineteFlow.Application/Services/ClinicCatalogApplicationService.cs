using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Application.Mappers;
using GabineteFlow.Domain.Entities;

namespace GabineteFlow.Application.Services;

public sealed class ClinicCatalogApplicationService(IWorkspaceCatalogRepository store)
{
    public async Task<ServiceView> UpdateServiceAsync(
        ClinicContext context,
        Guid id,
        UpdateService request,
        CancellationToken ct
    )
    {
        return (await store.UpdateServiceAsync(context, id, request, ct)).ToDto();
    }

    public async Task<ServiceView> SetServiceActiveAsync(
        ClinicContext context,
        Guid id,
        ChangeActive request,
        CancellationToken ct
    )
    {
        return (await store.SetServiceActiveAsync(context, id, request, ct)).ToDto();
    }

    public async Task<CatalogTypeView> SetCatalogTypeActiveAsync(
        ClinicContext context,
        Guid id,
        ChangeActive request,
        CancellationToken ct
    )
    {
        return ToView(await store.SetCatalogTypeActiveAsync(context, id, request, ct));
    }

    private static CatalogTypeView ToView(CatalogType type)
    {
        return new CatalogTypeView(
            type.Id,
            type.Kind,
            type.Name,
            type.Version,
            type.Active,
            type.Description
        );
    }

    public async Task<PractitionerView> UpdatePractitionerAsync(
        ClinicContext context,
        Guid id,
        UpdatePractitioner request,
        CancellationToken ct
    )
    {
        return (await store.UpdatePractitionerAsync(context, id, request, ct)).ToDto();
    }

    public async Task<IReadOnlyList<CatalogTypeView>> ListCatalogTypesAsync(Guid clinic, CancellationToken ct)
    {
        return await store.ListCatalogTypesAsync(clinic, ct);
    }

    public async Task<CatalogTypeView> CreateCatalogTypeAsync(
        ClinicContext context,
        CreateCatalogType request,
        CancellationToken ct
    )
    {
        var type = new CatalogType(context.ClinicId, request.Kind, request.Name, request.Description);
        await store.AddCatalogTypeAsync(type, context.ActorId, ct);
        return ToView(type);
    }

    public async Task<CatalogTypeView> UpdateCatalogTypeAsync(
        ClinicContext context,
        Guid id,
        UpdateCatalogType request,
        CancellationToken ct
    )
    {
        var type = await store.UpdateCatalogTypeAsync(context, id, request, ct);
        return ToView(type);
    }

    public async Task<ServiceView> CreateServiceAsync(
        ClinicContext context,
        CreateService request,
        CancellationToken ct
    )
    {
        var service = request.ToEntity(context.ClinicId);
        await store.AddServiceAsync(service, context.ActorId, ct);
        return service.ToDto();
    }

    public async Task<PractitionerView> CreatePractitionerAsync(
        ClinicContext context,
        CreatePractitioner request,
        CancellationToken ct
    )
    {
        var practitioner = request.ToEntity(context.ClinicId);
        await store.AddPractitionerAsync(practitioner, context.ActorId, ct);
        return practitioner.ToDto();
    }

    public async Task<IReadOnlyList<ServiceView>> ListServicesAsync(Guid clinic, CancellationToken ct)
    {
        return await store.ListServicesAsync(clinic, ct);
    }

    public async Task<IReadOnlyList<PractitionerView>> ListPractitionersAsync(
        Guid clinic,
        CancellationToken ct
    )
    {
        return await store.ListPractitionersAsync(clinic, ct);
    }
}
