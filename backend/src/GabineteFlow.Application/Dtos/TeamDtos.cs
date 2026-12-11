namespace GabineteFlow.Application.Dtos;

public sealed record CreateTeamMember(
    string Name,
    string? Username = null,
    string? Password = null,
    string? ExistingUserId = null,
    int TransferBufferMinutes = 0,
    Guid? EstablishmentId = null,
    string? Email = null,
    string? Role = null
);

public sealed record UpdateTeamMember(string Name, bool Active, int TransferBufferMinutes, int Version);

public sealed record SetTeamMemberPermissions(IReadOnlyList<string>? Permissions, int Version);

public sealed record AssignTeamMember(
    string Role,
    Guid? PractitionerId = null,
    int Version = 0,
    bool CreateNewProfile = false
);

public sealed record CreateOrganizationEstablishment(string Name, string? TimeZone = null);

public sealed record UpdateOrganizationEstablishment(
    string Name,
    string TimeZone,
    bool Active,
    string PreviousName,
    string PreviousTimeZone,
    bool PreviousActive
);

public sealed record TeamAssignmentView(
    Guid EstablishmentId,
    string EstablishmentName,
    string Role,
    bool Active,
    Guid? PractitionerId,
    int Version
);

public sealed record AgendaProfileView(
    Guid Id,
    string Name,
    bool Active,
    Guid? StaffMemberId,
    string? StaffMemberName,
    int Appointments,
    int UpcomingAppointments
);

public sealed record TeamMemberView(
    Guid Id,
    string UserId,
    string Name,
    string? Username,
    bool Active,
    int TransferBufferMinutes,
    int Version,
    IReadOnlyList<TeamAssignmentView> Assignments,
    bool CanHoldSigningPin,
    string? Email = null,
    bool EmailConfirmed = false,
    IReadOnlyList<string>? Permissions = null
);

public sealed record OrganizationEstablishmentView(
    Guid Id,
    Guid OrganizationId,
    string Name,
    string TimeZone,
    bool Active,
    DateTimeOffset CreatedAt
);
