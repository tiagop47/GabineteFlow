using GabineteFlow.Domain.Entities;
using GabineteFlow.Infrastructure;
using GabineteFlow.Infrastructure.Repositories;
using Microsoft.EntityFrameworkCore;

namespace GabineteFlow.Infrastructure.Integration.Tests;

public sealed class PatientSearchAccentTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    private ApplicationDbContext Database()
    {
        return new ApplicationDbContext(
            new DbContextOptionsBuilder<ApplicationDbContext>().UseNpgsql(fixture.Connection).Options
        );
    }

    [PostgresTheory]
    [InlineData("Joao")]
    [InlineData("JOÃO")]
    [InlineData("joão")]
    [InlineData("Gonçalves")]
    [InlineData("goncalves")]
    public async Task Search_finds_a_name_with_or_without_accents(string query)
    {
        await using var db = Database();
        var organization = await db
            .ClinicOrganizations.Where(x => x.ClinicId == fixture.ClinicId)
            .Select(x => x.OrganizationId)
            .SingleAsync();
        var mark = Guid.NewGuid().ToString("N")[..8];
        db.Patients.Add(new Patient(organization, $"João Gonçalves {mark}", DateTimeOffset.UtcNow));
        await db.SaveChangesAsync();
        var store = new ClinicRepository(db, TimeProvider.System);

        var page = await store.PatientsPageAsync(fixture.ClinicId, query, 1, 100, default);
        var search = await store.SearchPatientsAsync(fixture.ClinicId, query, 1, default);

        Assert.Contains(page.Items, x => x.Name.EndsWith(mark));
        Assert.Contains(search, x => x.Name.EndsWith(mark));
    }

    [PostgresFact]
    public async Task Other_names_are_not_returned()
    {
        await using var db = Database();
        var store = new ClinicRepository(db, TimeProvider.System);

        var page = await store.PatientsPageAsync(fixture.ClinicId, "nomequenaoexiste", 1, 10, default);

        Assert.Empty(page.Items);
    }

    [PostgresFact]
    public async Task The_accent_free_name_search_has_its_own_index()
    {
        await using var db = Database();
        await db.Database.OpenConnectionAsync();
        await using var command = db.Database.GetDbConnection().CreateCommand();
        command.CommandText =
            "SELECT count(*) FROM pg_indexes WHERE indexname = 'IX_Patients_Name_unaccent_trgm'";

        Assert.Equal(1L, await command.ExecuteScalarAsync());
    }
}
