namespace GabineteFlow.Application.Dtos;

public sealed record UpdatePatient(string Name, string? Email, string? Phone, string? TaxNumber, int Version);

public sealed record UpdateService(
    string Name,
    int DurationMinutes,
    decimal Price,
    Guid? TypeId,
    int Version
);

public sealed record UpdatePractitioner(string Name, Guid? TypeId, int Version);

public sealed record CatalogTypeView(Guid Id, string Kind, string Name, int Version);

public sealed record CreateCatalogType(string Kind, string Name);

public sealed record UpdateCatalogType(string Name, int Version);
