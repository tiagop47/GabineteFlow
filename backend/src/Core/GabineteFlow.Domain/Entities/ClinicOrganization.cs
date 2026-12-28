namespace GabineteFlow.Domain.Entities;

// Operational ownership is immutable: a clinic cannot contain staff from two organizations.
public sealed class ClinicOrganization : INonDeletableEntity
{
    private ClinicOrganization() { }

    public ClinicOrganization(Guid clinicId, Guid organizationId)
    {
        ClinicId = Rules.Identifier(clinicId, "Gabinete");
        OrganizationId = Rules.Identifier(organizationId, "Organização");
    }

    public Guid ClinicId { get; private set; }
    public Guid OrganizationId { get; private set; }
}
