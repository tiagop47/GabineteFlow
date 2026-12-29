using System.Data.Common;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Domain.Enums;
using GabineteFlow.Infrastructure;
using GabineteFlow.Infrastructure.Repositories;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace GabineteFlow.Infrastructure.Integration.Tests;

// Reads must not grow with the data: an N+1 fails here, with the real SQL.
public sealed class ReadQueryShapeTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    private sealed class Counter : DbCommandInterceptor
    {
        public List<string> Reads { get; } = [];

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<DbDataReader> result,
            CancellationToken ct = default
        )
        {
            if (command.CommandText.TrimStart().StartsWith("SELECT", StringComparison.OrdinalIgnoreCase))
            {
                Reads.Add(command.CommandText);
            }

            return ValueTask.FromResult(result);
        }
    }

    private ApplicationDbContext Database(Counter counter)
    {
        return new ApplicationDbContext(
            new DbContextOptionsBuilder<ApplicationDbContext>()
                .UseNpgsql(fixture.Connection)
                .AddInterceptors(counter)
                .Options
        );
    }

    private async Task<int> CountReadsAsync(Func<ClinicRepository, Task> read)
    {
        var counter = new Counter();
        await using var db = Database(counter);
        await read(new ClinicRepository(db, TimeProvider.System));
        return counter.Reads.Count;
    }

    private async Task<(Guid Organization, string Prefix)> SeedPatientsAsync(int count)
    {
        await using var db = Database(new Counter());
        var organization = await db
            .ClinicOrganizations.Where(x => x.ClinicId == fixture.ClinicId)
            .Select(x => x.OrganizationId)
            .SingleAsync();
        var prefix = "Forma-" + Guid.NewGuid().ToString("N");
        for (var i = 0; i < count; i++)
        {
            db.Patients.Add(new Patient(organization, $"{prefix} {i}", DateTimeOffset.UtcNow));
        }

        await db.SaveChangesAsync();
        return (organization, prefix);
    }

    [PostgresFact]
    public async Task Patient_lists_do_not_query_more_with_more_rows()
    {
        var (_, few) = await SeedPatientsAsync(1);
        var (_, many) = await SeedPatientsAsync(30);

        var pageFew = await CountReadsAsync(s => s.PatientsPageAsync(fixture.ClinicId, few, 1, 30, default));
        var pageMany = await CountReadsAsync(s =>
            s.PatientsPageAsync(fixture.ClinicId, many, 1, 30, default)
        );
        var searchFew = await CountReadsAsync(s => s.SearchPatientsAsync(fixture.ClinicId, few, 1, default));
        var searchMany = await CountReadsAsync(s =>
            s.SearchPatientsAsync(fixture.ClinicId, many, 1, default)
        );

        Assert.Equal(pageFew, pageMany);
        Assert.Equal(searchFew, searchMany);
        Assert.Equal(1, searchMany);
    }

    [PostgresFact]
    public async Task Clinical_timeline_does_not_query_per_record()
    {
        await using var seed = Database(new Counter());
        var (organization, _) = await SeedPatientsAsync(0);
        var practitioner = new Practitioner(fixture.ClinicId, "Forma");
        var few = new Patient(organization, "Poucos registos", DateTimeOffset.UtcNow);
        var many = new Patient(organization, "Muitos registos", DateTimeOffset.UtcNow);
        seed.AddRange(practitioner, few, many);

        ClinicalRecord Record(Patient patient)
        {
            return ClinicalRecord.Create(
                fixture.ClinicId,
                patient.Id,
                practitioner.Id,
                practitioner.Name,
                ClinicalRecordType.Evolution,
                "Registo",
                "Notas",
                null,
                null,
                false,
                DateTimeOffset.UtcNow,
                DateTimeOffset.UtcNow,
                "teste"
            );
        }

        seed.Add(Record(few));
        seed.AddRange(Enumerable.Range(0, 20).Select(_ => Record(many)));
        await seed.SaveChangesAsync();

        var one = await CountReadsAsync(s =>
            s.ListClinicalRecordsByPatientAsync(fixture.ClinicId, few.Id, true, default)
        );
        var twenty = await CountReadsAsync(s =>
            s.ListClinicalRecordsByPatientAsync(fixture.ClinicId, many.Id, true, default)
        );

        Assert.Equal(one, twenty);
    }

    [PostgresFact]
    public async Task Patient_list_reads_only_the_returned_columns()
    {
        var (_, prefix) = await SeedPatientsAsync(1);
        var counter = new Counter();
        await using var db = Database(counter);

        var found = await new ClinicRepository(db, TimeProvider.System).SearchPatientsAsync(
            fixture.ClinicId,
            prefix,
            1,
            default
        );

        Assert.Single(found);
        Assert.Empty(db.ChangeTracker.Entries());
        var sql = Assert.Single(counter.Reads);
        Assert.DoesNotContain("SELECT *", sql);
    }
}
