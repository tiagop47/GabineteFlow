namespace GabineteFlow.Domain.Entities;

public abstract class ClinicEntity : INonDeletableEntity
{
    protected ClinicEntity() { }

    protected ClinicEntity(Guid clinicId)
    {
        ClinicId = Rules.Identifier(clinicId, "Gabinete");
    }

    public Guid Id { get; private set; } = Guid.NewGuid();
    public Guid ClinicId { get; private set; }
}
