using GabineteFlow.Admin.Domain.Rules;

namespace GabineteFlow.Admin.Domain.Entities;

public sealed class CommercialAuditEntry
{
    private CommercialAuditEntry() { }

    public CommercialAuditEntry(
        Guid id,
        string actorId,
        string action,
        string targetType,
        Guid targetId,
        string? details,
        DateTimeOffset now
    )
    {
        Id = CommercialRules.Identifier(id, "Registo de auditoria");
        ActorId = CommercialRules.Text(actorId, 100, "Identificador do autor");
        Action = CommercialRules.Text(action, 100, "Ação auditada");
        TargetType = CommercialRules.Text(targetType, 50, "Tipo de recurso afetado");
        TargetId = CommercialRules.Identifier(targetId, "Identificador do alvo");
        Details = CommercialRules.Optional(details, 2000, "Detalhes da auditoria");
        CreatedAt = now.ToUniversalTime();
    }

    public Guid Id { get; private set; }
    public string ActorId { get; private set; } = "";
    public string Action { get; private set; } = "";
    public string TargetType { get; private set; } = "";
    public Guid TargetId { get; private set; }
    public string? Details { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
}
