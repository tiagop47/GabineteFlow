using GabineteFlow.Communications;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Infrastructure;
using GabineteFlow.Infrastructure.Access;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace GabineteFlow.Infrastructure.Integration.Tests;

public sealed class OutboxIntegrityTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    // Direct fixture inserts verify dormant schema safeguards; application enqueue remains disabled.
    [PostgresFact]
    public async Task Concurrent_duplicate_events_across_workspaces_allow_only_one_row_per_organization_and_channel()
    {
        var (organization, a, b, _, _) = await SeedClinics();
        var eventKey = Guid.NewGuid().ToString();
        var outcomes = await Task.WhenAll(
            new[] { a, b }.Select(async clinic =>
            {
                await using var scope = fixture.Factory.Services.CreateAsyncScope();
                var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
                db.Set<OutboxMessage>().Add(Message(clinic, organization, eventKey));
                try
                {
                    await db.SaveChangesAsync();
                    return "saved";
                }
                catch (DbUpdateException ex) when (ex.InnerException is PostgresException pg)
                {
                    return pg.SqlState;
                }
            })
        );
        Assert.Single(outcomes, outcome => outcome == "saved");
        Assert.Single(outcomes, outcome => outcome == PostgresErrorCodes.UniqueViolation);
    }

    [PostgresFact]
    public async Task Database_rejects_a_message_whose_workspace_belongs_to_another_organization()
    {
        var (organization, a, _, foreignOrganization, _) = await SeedClinics();
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var message = Message(a, organization, Guid.NewGuid().ToString());
        db.Set<OutboxMessage>().Add(message);
        await db.SaveChangesAsync();
        // Raw SQL proves the database constraint independently of EF write guards.
        var error = await Assert.ThrowsAsync<PostgresException>(() =>
            db.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE communications.outbox_messages SET \"OrganizationId\" = {foreignOrganization} WHERE \"Id\" = {message.Id}"
            )
        );
        Assert.Equal(PostgresErrorCodes.ForeignKeyViolation, error.SqlState);
    }

    [PostgresFact]
    public async Task Outbox_query_filter_hides_foreign_messages_without_an_explicit_where()
    {
        var (organization, a, _, foreignOrganization, foreignClinic) = await SeedClinics();
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var own = Message(a, organization, Guid.NewGuid().ToString());
        var foreign = Message(foreignClinic, foreignOrganization, Guid.NewGuid().ToString());
        db.Set<OutboxMessage>().AddRange(own, foreign);
        await db.SaveChangesAsync();
        Assert.True(await db.Set<OutboxMessage>().AnyAsync(x => x.Id == foreign.Id));
        db.ChangeTracker.Clear();
        using (
            scope.ServiceProvider.GetRequiredService<OrganizationDataScope>().BeginOrganization(organization)
        )
        {
            var visible = await db.Set<OutboxMessage>().AsNoTracking().ToListAsync();
            Assert.Contains(visible, row => row.Id == own.Id);
            Assert.DoesNotContain(visible, row => row.Id == foreign.Id);
            Assert.All(visible, row => Assert.Equal(organization, row.OrganizationId));
        }
    }

    private async Task<(
        Guid Organization,
        Guid A,
        Guid B,
        Guid ForeignOrganization,
        Guid ForeignClinic
    )> SeedClinics()
    {
        var organization = Guid.NewGuid();
        var foreignOrganization = Guid.NewGuid();
        var a = Guid.NewGuid();
        var b = Guid.NewGuid();
        var foreign = Guid.NewGuid();
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        db.Clinics.AddRange(
            new Clinic(a, "Outbox A"),
            new Clinic(b, "Outbox B"),
            new Clinic(foreign, "Foreign")
        );
        db.ClinicOrganizations.AddRange(
            new ClinicOrganization(a, organization),
            new ClinicOrganization(b, organization),
            new ClinicOrganization(foreign, foreignOrganization)
        );
        await db.SaveChangesAsync();
        return (organization, a, b, foreignOrganization, foreign);
    }

    private static OutboxMessage Message(Guid clinic, Guid organization, string eventKey) =>
        OutboxMessage.Create(
            clinic,
            organization,
            "sms",
            "+351900000000",
            null,
            null,
            "Fixture only",
            eventKey
        );
}
