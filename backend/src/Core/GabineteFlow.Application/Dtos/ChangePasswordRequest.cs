namespace GabineteFlow.Application.Dtos;

public sealed record ChangePasswordRequest(string? CurrentPassword, string? NewPassword);
