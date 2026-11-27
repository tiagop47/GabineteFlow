namespace GabineteFlow.Application.Dtos;

public sealed record SessionView(
    string Id,
    string? Name,
    IReadOnlyList<string> Roles,
    Guid ClinicId,
    string ClinicName,
    string TimeZone,
    IReadOnlyList<string>? ActiveModules = null,
    Guid? OrganizationId = null,
    string OrganizationRole = "Member",
    Guid? StaffMemberId = null,
    Guid? PractitionerId = null,
    IReadOnlyList<string>? Capabilities = null,
    bool StaffProfileRequired = false,
    bool MustChangePassword = false,
    bool HasSigningPin = false
);
