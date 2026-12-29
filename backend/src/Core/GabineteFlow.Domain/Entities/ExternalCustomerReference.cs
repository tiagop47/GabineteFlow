using GabineteFlow.Domain.Exceptions;

namespace GabineteFlow.Domain.Entities;

public sealed class ExternalCustomerReference : ClinicEntity
{
    private ExternalCustomerReference() { }

    public ExternalCustomerReference(
        Guid clinicId,
        Guid patientId,
        Guid connectionId,
        int customerId,
        string customerKey,
        DateTimeOffset verifiedAt
    )
        : base(clinicId)
    {
        PatientId = Rules.Identifier(patientId, "Cliente");
        ConnectionId = Rules.Identifier(connectionId, "Ligação XD");
        if (customerId <= 0)
        {
            throw new DomainException("Identificador XD inválido.");
        }

        CustomerId = customerId;
        CustomerKey = Rules.Text(customerKey, 50, "Chave XD");
        VerifiedAt = verifiedAt.ToUniversalTime();
    }

    public Guid PatientId { get; private set; }
    public Guid ConnectionId { get; private set; }
    public int CustomerId { get; private set; }
    public string CustomerKey { get; private set; } = "";
    public DateTimeOffset VerifiedAt { get; private set; }
    public Patient Patient { get; private set; } = null!;
    public List<XdContactState> ContactStates { get; private set; } = [];
}
