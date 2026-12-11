namespace GabineteFlow.Application.Dtos;

public sealed record SearchPatientsRequest(
    string? Query = null,
    int Page = 1,
    int PageSize = 10,
    bool Archived = false
);

public sealed record SearchPatientOptionsRequest(string? Query = null);
