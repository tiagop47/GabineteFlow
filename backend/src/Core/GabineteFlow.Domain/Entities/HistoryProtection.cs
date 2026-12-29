namespace GabineteFlow.Domain.Entities;

/// <summary>
///     Marker contract for append-only domain records that cannot be modified or deleted once persisted.
/// </summary>
public interface IImmutableRecord
{
    string ImmutabilityViolationMessage { get; }
}

/// <summary>
///     Marker contract for entities whose physical deletion is prohibited to preserve operational traceability.
/// </summary>
public interface INonDeletableEntity
{
    string DeletionViolationMessage =>
        "A eliminação física de registos não é permitida. Desative ou arquive para conservar a rastreabilidade.";
}
