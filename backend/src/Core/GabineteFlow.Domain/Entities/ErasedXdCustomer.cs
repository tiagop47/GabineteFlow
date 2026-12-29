using GabineteFlow.Domain.Exceptions;

namespace GabineteFlow.Domain.Entities;

/// <summary>
///     An XD customer whose patient was anonymized. The XD is read-only and keeps the person's data, so
///     without this record the next import would bring them back. Deliberately holds no patient identifier: it says
///     which customer not to import, never who the anonymized patient was.
/// </summary>
public sealed class ErasedXdCustomer
{
    private ErasedXdCustomer() { }

    public ErasedXdCustomer(Guid organizationId, Guid connectionId, int customerId, DateTimeOffset erasedAt)
    {
        OrganizationId = Rules.Identifier(organizationId, "Organização");
        ConnectionId = Rules.Identifier(connectionId, "Ligação XD");
        if (customerId <= 0)
        {
            throw new DomainException("Identificador XD inválido.");
        }

        CustomerId = customerId;
        ErasedAt = erasedAt.ToUniversalTime();
    }

    public Guid OrganizationId { get; private set; }
    public Guid ConnectionId { get; private set; }
    public int CustomerId { get; private set; }
    public DateTimeOffset ErasedAt { get; private set; }
}
