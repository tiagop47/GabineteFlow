namespace GabineteFlow.Application.Dtos;

public sealed record CreatePractitioner(string Name, Guid? TypeId = null);
