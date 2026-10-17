namespace GabineteFlow.Application.Dtos;

public sealed record PractitionerView(Guid Id, Guid ClinicId, string Name, bool Active);
