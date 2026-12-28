namespace GabineteFlow.Infrastructure;

internal sealed record ClinicalRecordSubmission(
    Guid ClinicId,
    string ActorId,
    string KeyHash,
    string RequestHash,
    Guid ClinicalRecordId,
    DateTimeOffset CreatedAt
);
