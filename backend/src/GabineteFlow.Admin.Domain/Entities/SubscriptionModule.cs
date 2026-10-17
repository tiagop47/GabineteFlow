using GabineteFlow.Admin.Domain.Enums;
using GabineteFlow.Admin.Domain.Rules;

namespace GabineteFlow.Admin.Domain.Entities;

public sealed class SubscriptionModule
{
    private SubscriptionModule() { }

    public SubscriptionModule(
        Guid id,
        Guid subscriptionId,
        string moduleCode,
        ModuleScope scope,
        Guid? establishmentId,
        DateTimeOffset now
    )
    {
        Id = CommercialRules.Identifier(id, "Módulo de subscrição");
        SubscriptionId = CommercialRules.Identifier(subscriptionId, "Subscrição");
        ModuleCode = CommercialRules.Text(moduleCode, 50, "Código do módulo");
        Scope = scope;
        EstablishmentId = establishmentId;
        Active = true;
        EnabledAt = now.ToUniversalTime();
    }

    public Guid Id { get; private set; }
    public Guid SubscriptionId { get; private set; }
    public string ModuleCode { get; private set; } = "";
    public ModuleScope Scope { get; private set; }
    public Guid? EstablishmentId { get; private set; }
    public bool Active { get; private set; } = true;
    public DateTimeOffset EnabledAt { get; private set; }

    public void Deactivate()
    {
        Active = false;
    }

    public void Activate()
    {
        Active = true;
    }
}
