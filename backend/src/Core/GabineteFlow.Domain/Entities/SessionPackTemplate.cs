using GabineteFlow.Domain.Exceptions;

namespace GabineteFlow.Domain.Entities;

/// <summary>
///     Sellable bundle of sessions bound to one local article (XD articles bill through the XD itself).
///     Buying the article grants <see cref="SessionCount" /> sessions per unit, optionally expiring.
/// </summary>
public sealed class SessionPackTemplate : ClinicEntity
{
    public const int MinSessionCount = 1;
    public const int MaxSessionCount = 200;
    public const int MaxValidityDays = 3650;

    private SessionPackTemplate() { }

    public SessionPackTemplate(
        Guid clinicId,
        Guid articleId,
        Guid? serviceId,
        int sessionCount,
        int? validityDays
    )
        : base(clinicId)
    {
        ArticleId = Rules.Identifier(articleId, "Artigo");
        ServiceId = serviceId;
        Apply(sessionCount, validityDays);
    }

    public Guid ArticleId { get; private set; }
    public Guid? ServiceId { get; private set; }
    public int SessionCount { get; private set; }
    public int? ValidityDays { get; private set; }
    public bool Active { get; private set; } = true;
    public int Version { get; private set; } = 1;

    public void Update(Guid? serviceId, int sessionCount, int? validityDays, bool active)
    {
        ServiceId = serviceId;
        Active = active;
        Apply(sessionCount, validityDays);
        Version++;
    }

    private void Apply(int sessionCount, int? validityDays)
    {
        if (sessionCount is < MinSessionCount or > MaxSessionCount)
        {
            throw new DomainException(
                $"O número de sessões deve estar entre {MinSessionCount} e {MaxSessionCount}."
            );
        }

        if (validityDays is < 1 or > MaxValidityDays)
        {
            throw new DomainException($"A validade deve estar entre 1 e {MaxValidityDays} dias.");
        }

        SessionCount = sessionCount;
        ValidityDays = validityDays;
    }
}
