using GabineteFlow.Domain.Exceptions;

namespace GabineteFlow.Domain.Entities;

/// <summary>
///     Sessions granted to a patient by a till sale. The pack is a snapshot of what was bought: later
///     changes to the template or article never rewrite it. Voided, never deleted.
/// </summary>
public sealed class PatientSessionPack : ClinicEntity
{
    public const int MaxNameLength = 160;

    private PatientSessionPack() { }

    public PatientSessionPack(
        Guid clinicId,
        Guid patientId,
        Guid templateId,
        Guid saleId,
        Guid saleLineId,
        string name,
        Guid? serviceId,
        int grantedSessions,
        DateTimeOffset purchasedAtUtc,
        DateTimeOffset? expiresAtUtc
    )
        : base(clinicId)
    {
        PatientId = Rules.Identifier(patientId, "Cliente");
        TemplateId = Rules.Identifier(templateId, "Modelo de pack");
        SaleId = Rules.Identifier(saleId, "Venda");
        SaleLineId = Rules.Identifier(saleLineId, "Linha de venda");
        Name = Rules.Text(name, MaxNameLength, "Pack");
        ServiceId = serviceId;
        if (grantedSessions < 1)
        {
            throw new DomainException("O pack tem de conceder pelo menos uma sessão.");
        }

        GrantedSessions = grantedSessions;
        RemainingSessions = grantedSessions;
        PurchasedAtUtc = purchasedAtUtc.ToUniversalTime();
        ExpiresAtUtc = expiresAtUtc?.ToUniversalTime();
    }

    public Guid PatientId { get; private set; }
    public Guid TemplateId { get; private set; }
    public Guid SaleId { get; private set; }
    public Guid SaleLineId { get; private set; }
    public string Name { get; private set; } = "";

    /// <summary>Service restriction snapshotted at purchase; null means any service of the clinic.</summary>
    public Guid? ServiceId { get; private set; }

    public int GrantedSessions { get; private set; }
    public int RemainingSessions { get; private set; }
    public int ConsumedSessions { get; private set; }
    public DateTimeOffset PurchasedAtUtc { get; private set; }
    public DateTimeOffset? ExpiresAtUtc { get; private set; }
    public DateTimeOffset? VoidedAtUtc { get; private set; }
    public int Version { get; private set; } = 1;

    /// <summary>Manual correction by an admin: a positive delta also raises the granted total.</summary>
    public void Adjust(int delta)
    {
        if (VoidedAtUtc.HasValue)
        {
            throw new ConflictException("Este pack foi anulado e já não pode ser ajustado.");
        }

        if (delta == 0)
        {
            throw new DomainException("O ajuste tem de alterar o saldo de sessões.");
        }

        var remaining = RemainingSessions + delta;
        if (remaining < 0)
        {
            throw new DomainException("O saldo de sessões não pode ficar negativo.");
        }

        RemainingSessions = remaining;
        if (delta > 0)
        {
            GrantedSessions += delta;
        }

        Version++;
    }

    /// <summary>Voiding the sale retires the pack: nothing remains consumable.</summary>
    public void Void(DateTimeOffset at)
    {
        if (VoidedAtUtc.HasValue)
        {
            throw new ConflictException("Este pack já foi anulado.");
        }

        VoidedAtUtc = at.ToUniversalTime();
        RemainingSessions = 0;
        // Bumping the concurrency token makes any in-flight adjust lose with 412 instead of
        // restoring balance on a voided pack.
        Version++;
    }
}
