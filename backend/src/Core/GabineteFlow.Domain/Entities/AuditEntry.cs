namespace GabineteFlow.Domain.Entities;

public sealed class AuditEntry : ClinicEntity, IImmutableRecord
{
    private AuditEntry() { }

    public AuditEntry(Guid clinicId, string actorId, string action, Guid resourceId, DateTimeOffset at)
        : base(clinicId)
    {
        ActorId = Rules.Text(actorId, 450, "Utilizador");
        Action = Rules.Text(action, 100, "Ação");
        ResourceId = Rules.Identifier(resourceId, "Recurso");
        At = at.ToUniversalTime();
    }

    public string ActorId { get; private set; } = "";
    public string Action { get; private set; } = "";
    public Guid ResourceId { get; private set; }
    public DateTimeOffset At { get; private set; }

    string IImmutableRecord.ImmutabilityViolationMessage =>
        "A auditoria é imutável: não pode ser alterada nem eliminada.";
}
