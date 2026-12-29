using GabineteFlow.Domain.Exceptions;

namespace GabineteFlow.Domain.Entities;

public sealed class IdempotencyRecord : ClinicEntity
{
    private IdempotencyRecord() { }

    public IdempotencyRecord(
        Guid clinicId,
        string actorId,
        string key,
        string requestHash,
        Guid appointmentId
    )
        : base(clinicId)
    {
        ActorId = Rules.Text(actorId, 450, "Utilizador");
        Key = Rules.Text(key, 100, "Idempotency-Key");
        if (requestHash is null || requestHash.Length != 64 || !requestHash.All(Uri.IsHexDigit))
        {
            throw new DomainException("Hash do pedido inválido.");
        }

        RequestHash = requestHash;
        AppointmentId = Rules.Identifier(appointmentId, "Marcação");
    }

    public string ActorId { get; private set; } = "";
    public string Key { get; private set; } = "";
    public string RequestHash { get; private set; } = "";
    public Guid AppointmentId { get; private set; }

    /// <summary>Set by the database; used only to expire old keys (DataRetentionService).</summary>
    public DateTimeOffset CreatedAt { get; private set; }
}
