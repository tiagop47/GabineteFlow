namespace GabineteFlow.Application.Dtos;

public sealed record ActiveStaffProfile(Guid StaffMemberId, Guid PractitionerId, string[] Permissions)
{
    public bool Has(string permission)
    {
        return Permissions.Contains(permission, StringComparer.Ordinal);
    }
}
