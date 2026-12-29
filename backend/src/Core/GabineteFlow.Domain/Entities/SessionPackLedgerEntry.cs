using GabineteFlow.Domain.Enums;
using GabineteFlow.Domain.Exceptions;

namespace GabineteFlow.Domain.Entities;

/// <summary>
///     Immutable movement of a patient session pack. Entries are never updated or deleted:
///     <see cref="ApplicationDbContext" /> rejects both in <c>ProtectHistory</c>.
/// </summary>
public sealed class SessionPackLedgerEntry : ClinicEntity, IImmutableRecord
{
    public const int MaxIdempotencyKeyLength = 128;
    public const int MaxReasonLength = 300;

    private SessionPackLedgerEntry() { }

    private SessionPackLedgerEntry(
        Guid clinicId,
        Guid packId,
        Guid patientId,
        SessionPackLedgerKind kind,
        int delta,
        int balanceAfter,
        string actorId,
        DateTimeOffset occurredAtUtc,
        Guid? appointmentId = null,
        string? idempotencyKey = null,
        string? reason = null,
        bool? settlementExplicitPack = null,
        int? grantedAfter = null,
        int? consumedAfter = null
    )
        : base(clinicId)
    {
        if (!Enum.IsDefined(kind))
        {
            throw new DomainException("Tipo de movimento de pack inválido.");
        }

        if (delta == 0)
        {
            throw new DomainException("O movimento tem de alterar o saldo de sessões.");
        }

        if (balanceAfter < 0)
        {
            throw new DomainException("O saldo de sessões não pode ser negativo.");
        }

        var hasAnySnapshot =
            settlementExplicitPack.HasValue || grantedAfter.HasValue || consumedAfter.HasValue;
        var hasFullSnapshot =
            settlementExplicitPack.HasValue && grantedAfter.HasValue && consumedAfter.HasValue;
        if (hasAnySnapshot && !hasFullSnapshot)
        {
            throw new DomainException("Os dados de liquidação do pack estão incompletos.");
        }

        if (hasAnySnapshot && kind != SessionPackLedgerKind.Consume)
        {
            throw new DomainException(
                "Os dados de liquidação só podem ser registados em movimentos de consumo."
            );
        }

        if (grantedAfter is < 1)
        {
            throw new DomainException("O total de sessões do pack tem de ser positivo.");
        }

        if (consumedAfter is < 0)
        {
            throw new DomainException("O número de sessões consumidas não pode ser negativo.");
        }

        PackId = Rules.Identifier(packId, "Pack");
        PatientId = Rules.Identifier(patientId, "Cliente");
        Kind = kind;
        Delta = delta;
        BalanceAfter = balanceAfter;
        AppointmentId = appointmentId;
        IdempotencyKey = Rules.Optional(idempotencyKey, MaxIdempotencyKeyLength, "Idempotency-Key");
        Reason = Rules.Optional(reason, MaxReasonLength, "Motivo");
        SettlementExplicitPack = settlementExplicitPack;
        GrantedAfter = grantedAfter;
        ConsumedAfter = consumedAfter;
        ActorId = Rules.Text(actorId, 450, "Utilizador");
        OccurredAtUtc = occurredAtUtc.ToUniversalTime();
    }

    public Guid PackId { get; private set; }
    public Guid PatientId { get; private set; }
    public SessionPackLedgerKind Kind { get; private set; }
    public int Delta { get; private set; }
    public int BalanceAfter { get; private set; }
    public Guid? AppointmentId { get; private set; }
    public string? IdempotencyKey { get; private set; }
    public string? Reason { get; private set; }
    public bool? SettlementExplicitPack { get; private set; }
    public int? GrantedAfter { get; private set; }
    public int? ConsumedAfter { get; private set; }
    public string ActorId { get; private set; } = "";
    public DateTimeOffset OccurredAtUtc { get; private set; }

    string IImmutableRecord.ImmutabilityViolationMessage =>
        "O extrato de sessões é imutável: não pode ser alterado nem eliminado.";

    public static SessionPackLedgerEntry Purchase(
        Guid clinicId,
        Guid packId,
        Guid patientId,
        int grantedSessions,
        string actorId,
        DateTimeOffset at
    )
    {
        return new SessionPackLedgerEntry(
            clinicId,
            packId,
            patientId,
            SessionPackLedgerKind.Purchase,
            grantedSessions,
            grantedSessions,
            actorId,
            at
        );
    }

    public static SessionPackLedgerEntry Consume(
        Guid clinicId,
        Guid packId,
        Guid patientId,
        Guid appointmentId,
        string idempotencyKey,
        int balanceAfter,
        string actorId,
        DateTimeOffset at,
        bool? settlementExplicitPack = null,
        int? grantedAfter = null,
        int? consumedAfter = null
    )
    {
        return new SessionPackLedgerEntry(
            clinicId,
            packId,
            patientId,
            SessionPackLedgerKind.Consume,
            -1,
            balanceAfter,
            actorId,
            at,
            appointmentId,
            idempotencyKey,
            settlementExplicitPack: settlementExplicitPack,
            grantedAfter: grantedAfter,
            consumedAfter: consumedAfter
        );
    }

    public static SessionPackLedgerEntry VoidPack(
        Guid clinicId,
        Guid packId,
        Guid patientId,
        int previousRemaining,
        string actorId,
        DateTimeOffset at
    )
    {
        return new SessionPackLedgerEntry(
            clinicId,
            packId,
            patientId,
            SessionPackLedgerKind.Void,
            -previousRemaining,
            0,
            actorId,
            at
        );
    }

    public static SessionPackLedgerEntry Restore(
        Guid clinicId,
        Guid packId,
        Guid patientId,
        Guid appointmentId,
        int balanceAfter,
        string actorId,
        DateTimeOffset at
    )
    {
        return new SessionPackLedgerEntry(
            clinicId,
            packId,
            patientId,
            SessionPackLedgerKind.Restore,
            1,
            balanceAfter,
            actorId,
            at,
            appointmentId,
            reason: "Cancelamento da marcação"
        );
    }

    public static SessionPackLedgerEntry Adjust(
        Guid clinicId,
        Guid packId,
        Guid patientId,
        int delta,
        int balanceAfter,
        string reason,
        string actorId,
        DateTimeOffset at
    )
    {
        return new SessionPackLedgerEntry(
            clinicId,
            packId,
            patientId,
            SessionPackLedgerKind.Adjust,
            delta,
            balanceAfter,
            actorId,
            at,
            reason: reason
        );
    }
}
