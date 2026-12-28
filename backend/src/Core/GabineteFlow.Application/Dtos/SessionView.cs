using System.Text.Json.Serialization;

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
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? HasSigningPin = null,
    SupportContactView? SupportContact = null
);

/// <summary>Sent only to the company leader and gabinete managers; phones are E.164.</summary>
public sealed record SupportContactView(
    string DisplayName,
    string? Phone,
    // The client contract is "whatsapp"; camelCase alone would emit "whatsApp".
    [property: JsonPropertyName("whatsapp")] string? WhatsApp,
    string? Email,
    string? Schedule
);
