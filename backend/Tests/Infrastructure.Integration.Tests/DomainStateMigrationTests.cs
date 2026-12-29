using GabineteFlow.Domain.Entities;
using GabineteFlow.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;

namespace GabineteFlow.Infrastructure.Integration.Tests;

public sealed class DomainStateMigrationTests
{
    [PostgresFact]
    public Task Upgrade_recovers_only_audited_state_in_the_same_organization()
    {
        return WithLegacyDatabase(
            async (db, seed) =>
            {
                var otherClinicId = Guid.NewGuid();
                db.Clinics.Add(new Clinic(otherClinicId, "Outro gabinete"));
                db.ClinicOrganizations.Add(new ClinicOrganization(otherClinicId, Guid.NewGuid()));
                db.AuditEntries.AddRange(
                    new AuditEntry(seed.ClinicId, seed.UserId, "Team.MemberDeleted", seed.StaffId, seed.At),
                    new AuditEntry(
                        seed.ClinicId,
                        seed.UserId,
                        "Team.MemberDeleted",
                        seed.StaffId,
                        seed.At.AddDays(1)
                    ),
                    new AuditEntry(
                        seed.ClinicId,
                        seed.UserId,
                        "Patient.CreatedOnline",
                        seed.PatientId,
                        seed.At
                    ),
                    new AuditEntry(
                        otherClinicId,
                        seed.UserId,
                        "Team.MemberDeleted",
                        seed.OtherStaffId,
                        seed.At
                    ),
                    new AuditEntry(
                        otherClinicId,
                        seed.UserId,
                        "Patient.CreatedOnline",
                        seed.OtherPatientId,
                        seed.At
                    )
                );
                await db.SaveChangesAsync();

                await db.Database.MigrateAsync();
                var staff = await db.StaffMembers.ToDictionaryAsync(x => x.Id);
                Assert.Equal(seed.At, staff[seed.StaffId].RemovedAtUtc);
                Assert.Null(staff[seed.OtherStaffId].RemovedAtUtc);
                var patients = await db.Patients.ToDictionaryAsync(x => x.Id);
                Assert.True(patients[seed.PatientId].CreatedOnline);
                Assert.False(patients[seed.OtherPatientId].CreatedOnline);
                Assert.Equal(5, await db.AuditEntries.CountAsync());
                Assert.False(db.Database.HasPendingModelChanges());
            }
        );
    }

    [PostgresFact]
    public Task Upgrade_reports_duplicate_proof_sequences_and_the_index_rejects_new_duplicates()
    {
        return WithLegacyDatabase(
            async (db, seed) =>
            {
                var template = new DocumentTemplateVersion(
                    seed.OrganizationId,
                    "rgpd-marketing",
                    DocumentKind.RgpdMarketingConsent,
                    1,
                    "Consentimento",
                    "Texto de teste",
                    "[]",
                    seed.At,
                    seed.UserId
                );
                db.DocumentTemplateVersions.Add(template);
                await db.SaveChangesAsync();
                await StoreProof(db, seed, template, seed.PatientId);
                var duplicate = await StoreProof(db, seed, template, seed.PatientId);
                await StoreProof(db, seed, template, seed.OtherPatientId);

                var migrationError = await Assert.ThrowsAsync<PostgresException>(() =>
                    db.Database.MigrateAsync()
                );
                Assert.Equal(PostgresErrorCodes.UniqueViolation, migrationError.SqlState);
                Assert.Contains("duplicate ProofSequence", migrationError.MessageText);
                Assert.Equal(3, await db.SignedDocuments.CountAsync());

                await db.SignedDocuments.Where(x => x.Id == duplicate.Id).ExecuteDeleteAsync();
                await db.Database.MigrateAsync();
                var insertionError = await Assert.ThrowsAsync<DbUpdateException>(() =>
                    StoreProof(db, seed, template, seed.PatientId)
                );
                var indexError = Assert.IsType<PostgresException>(insertionError.InnerException);
                Assert.Equal(PostgresErrorCodes.UniqueViolation, indexError.SqlState);
                Assert.Equal(
                    "IX_SignedDocuments_OrganizationId_PatientId_ProofSequence",
                    indexError.ConstraintName
                );
                Assert.Equal(2, await db.SignedDocuments.CountAsync());
            }
        );
    }

    [PostgresFact]
    public Task Upgrade_reports_case_collisions_and_the_xd_index_rejects_new_collisions()
    {
        return WithLegacyDatabase(
            async (db, seed) =>
            {
                var connectionId = Guid.NewGuid();
                await StoreXdReference(db, seed, seed.PatientId, connectionId, 1, "ABC");
                var duplicateId = await StoreXdReference(
                    db,
                    seed,
                    seed.OtherPatientId,
                    connectionId,
                    2,
                    "abc"
                );

                var migrationError = await Assert.ThrowsAsync<PostgresException>(() =>
                    db.Database.MigrateAsync()
                );
                Assert.Equal(PostgresErrorCodes.UniqueViolation, migrationError.SqlState);
                Assert.Contains("case-insensitive CustomerKey collision", migrationError.MessageText);
                Assert.Equal(2, await db.CustomerReferences.CountAsync());

                await db.CustomerReferences.Where(x => x.Id == duplicateId).ExecuteDeleteAsync();
                await db.Database.MigrateAsync();
                var insertionError = await Assert.ThrowsAsync<DbUpdateException>(() =>
                    StoreXdReference(db, seed, seed.OtherPatientId, connectionId, 2, "aBc")
                );
                var indexError = Assert.IsType<PostgresException>(insertionError.InnerException);
                Assert.Equal(PostgresErrorCodes.UniqueViolation, indexError.SqlState);
                Assert.Equal(
                    "IX_CustomerReferences_ClinicId_ConnectionId_CustomerKeyLower",
                    indexError.ConstraintName
                );
                Assert.Equal(1, await db.CustomerReferences.CountAsync());
            }
        );
    }

    private static async Task<SignedDocument> StoreProof(
        ApplicationDbContext db,
        LegacyRows seed,
        DocumentTemplateVersion template,
        Guid patientId
    )
    {
        var digest = Guid.NewGuid().ToString("N") + Guid.NewGuid().ToString("N");
        var request = new SigningRequest(
            seed.ClinicId,
            seed.OrganizationId,
            patientId,
            template.Id,
            template.Kind,
            digest,
            seed.At,
            seed.At.AddMinutes(30),
            seed.UserId,
            seed.StaffId,
            seed.StaffId,
            seed.UserId
        );
        var proof = new SignedDocument(
            seed.ClinicId,
            seed.OrganizationId,
            request.Id,
            patientId,
            template,
            template.BodyText,
            digest,
            "{}",
            "Cliente teste",
            "[]",
            0,
            0,
            digest,
            seed.At,
            1,
            seed.StaffId,
            seed.UserId
        );
        request.MarkSigned(proof.Id, seed.At);
        db.AddRange(request, proof);
        await db.SaveChangesAsync();
        return proof;
    }

    private static async Task<Guid> StoreXdReference(
        ApplicationDbContext db,
        LegacyRows seed,
        Guid patientId,
        Guid connectionId,
        int customerId,
        string key
    )
    {
        var reference = new ExternalCustomerReference(
            seed.ClinicId,
            patientId,
            connectionId,
            customerId,
            key,
            seed.At
        );
        db.CustomerReferences.Add(reference).Property("OrganizationId").CurrentValue = seed.OrganizationId;
        await db.SaveChangesAsync();
        return reference.Id;
    }

    private static async Task WithLegacyDatabase(Func<ApplicationDbContext, LegacyRows, Task> check)
    {
        var database = "gabineteflow_test_domain_state_" + Guid.NewGuid().ToString("N");
        var created = false;
        await using var server = new NpgsqlConnection(TestPostgres.ConnectionString);
        await server.OpenAsync();
        await using (var create = new NpgsqlCommand($"CREATE DATABASE \"{database}\"", server))
        {
            await create.ExecuteNonQueryAsync();
            created = true;
        }

        try
        {
            var connection = new NpgsqlConnectionStringBuilder(TestPostgres.ConnectionString)
            {
                Database = database,
                Pooling = false,
            }.ConnectionString;
            await using var db = new ApplicationDbContext(
                new DbContextOptionsBuilder<ApplicationDbContext>().UseNpgsql(connection).Options
            );
            await db.GetService<IMigrator>().MigrateAsync("20261211012101_RecordOutboxSubmissionStart");
            await check(db, await SeedLegacyRows(db));
        }
        finally
        {
            if (created && database.StartsWith("gabineteflow_test_", StringComparison.Ordinal))
            {
                await using var drop = new NpgsqlCommand(
                    $"DROP DATABASE \"{database}\" WITH (FORCE)",
                    server
                );
                await drop.ExecuteNonQueryAsync();
            }
        }
    }

    private static async Task<LegacyRows> SeedLegacyRows(ApplicationDbContext db)
    {
        var seed = new LegacyRows();
        db.Clinics.Add(new Clinic(seed.ClinicId, "Gabinete teste"));
        db.ClinicOrganizations.Add(new ClinicOrganization(seed.ClinicId, seed.OrganizationId));
        db.Users.AddRange(
            new AppUser
            {
                Id = seed.UserId,
                ClinicId = seed.ClinicId,
                UserName = "removed-user",
                NormalizedUserName = "REMOVED-USER",
            },
            new AppUser
            {
                Id = seed.OtherUserId,
                ClinicId = seed.ClinicId,
                UserName = "inactive-user",
                NormalizedUserName = "INACTIVE-USER",
            }
        );
        await db.SaveChangesAsync();
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"""
            INSERT INTO "StaffMembers" ("Id", "OrganizationId", "UserId", "Name", "Active", "TransferBufferMinutes", "Version")
            VALUES ({seed.StaffId}, {seed.OrganizationId}, {seed.UserId}, 'Removed', false, 0, 2),
                   ({seed.OtherStaffId}, {seed.OrganizationId}, {seed.OtherUserId}, 'Inactive', false, 0, 2);
            INSERT INTO "Patients" ("Id", "OrganizationId", "Name", "Active", "CreatedAt", "Version")
            VALUES ({seed.PatientId}, {seed.OrganizationId}, 'Provisional', true, {seed.At}, 1),
                   ({seed.OtherPatientId}, {seed.OrganizationId}, 'Manual', true, {seed.At}, 1);
            """
        );
        return seed;
    }

    private sealed class LegacyRows
    {
        public Guid ClinicId { get; } = Guid.NewGuid();
        public Guid OrganizationId { get; } = Guid.NewGuid();
        public Guid PatientId { get; } = Guid.NewGuid();
        public Guid OtherPatientId { get; } = Guid.NewGuid();
        public Guid StaffId { get; } = Guid.NewGuid();
        public Guid OtherStaffId { get; } = Guid.NewGuid();

        public string UserId { get; } = Guid.NewGuid().ToString("N");

        public string OtherUserId { get; } = Guid.NewGuid().ToString("N");

        public DateTimeOffset At { get; } = new(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);
    }
}
