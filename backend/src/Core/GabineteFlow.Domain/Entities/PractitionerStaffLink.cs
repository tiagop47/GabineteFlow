namespace GabineteFlow.Domain.Entities;

public sealed class PractitionerStaffLink : INonDeletableEntity
{
    private PractitionerStaffLink() { }

    public PractitionerStaffLink(Guid clinicId, Guid practitionerId, Guid organizationId, Guid staffMemberId)
    {
        ClinicId = Rules.Identifier(clinicId, "Gabinete");
        PractitionerId = Rules.Identifier(practitionerId, "Profissional");
        OrganizationId = Rules.Identifier(organizationId, "Organização");
        StaffMemberId = Rules.Identifier(staffMemberId, "Colaborador");
    }

    public Guid ClinicId { get; private set; }
    public Guid PractitionerId { get; private set; }
    public Guid OrganizationId { get; private set; }
    public Guid StaffMemberId { get; private set; }
}
