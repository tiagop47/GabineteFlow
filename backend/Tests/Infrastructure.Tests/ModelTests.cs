using GabineteFlow.Infrastructure;
using GabineteFlow.Infrastructure.Repositories;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace GabineteFlow.Infrastructure.Tests;

public sealed class ModelTests
{
    [Fact]
    public void Refactored_model_matches_existing_migrations_without_schema_changes()
    {
        using var db = new ApplicationDbContext(
            new DbContextOptionsBuilder<ApplicationDbContext>()
                .UseNpgsql("Host=localhost;Database=model_validation;Username=unused")
                .Options
        );
        Assert.False(db.Database.HasPendingModelChanges());
        Assert.Contains(db.Database.GetMigrations(), name => name.EndsWith("_EditableCatalogs"));
        var submission = db.Model.FindEntityType(typeof(ClinicalRecordSubmission));
        Assert.NotNull(submission);
        var createdAt = submission.FindProperty(nameof(ClinicalRecordSubmission.CreatedAt));
        Assert.NotNull(createdAt);
        Assert.Equal("now()", createdAt.GetDefaultValueSql());
        Assert.Contains(
            submission.GetIndexes(),
            index => index.Properties.Any(p => p.Name == nameof(ClinicalRecordSubmission.CreatedAt))
        );
    }

    [Fact]
    public void Clinical_record_submission_unique_violation_maps_to_idempotency_conflict_message()
    {
        var clinicalViolation = new DbUpdateException(
            "duplicate",
            new PostgresException(
                "duplicate key value violates unique constraint",
                "ERROR",
                "ERROR",
                "23505",
                constraintName: "PK_ClinicalRecordSubmissions"
            )
        );
        var otherViolation = new DbUpdateException(
            "duplicate",
            new PostgresException(
                "duplicate key value violates unique constraint",
                "ERROR",
                "ERROR",
                "23505",
                constraintName: "IX_ExternalCustomerReferences_OrganizationId_ExternalCustomerId"
            )
        );

        Assert.True(ClinicPersistence.IsClinicalRecordSubmissionConflict(clinicalViolation));
        Assert.Equal(
            ClinicPersistence.ClinicalRecordIdempotencyConflictMessage,
            ClinicPersistence.UniqueConstraintMessage(clinicalViolation)
        );
        Assert.DoesNotContain(
            "ficha ou cliente XD",
            ClinicPersistence.UniqueConstraintMessage(clinicalViolation)
        );

        Assert.False(ClinicPersistence.IsClinicalRecordSubmissionConflict(otherViolation));
        Assert.Equal(
            "Já existe uma associação para esta ficha ou cliente XD.",
            ClinicPersistence.UniqueConstraintMessage(otherViolation)
        );
    }
}
