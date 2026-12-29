using GabineteFlow.Domain.Entities;
using GabineteFlow.Domain.Enums;
using GabineteFlow.Infrastructure.Repositories;
using Microsoft.EntityFrameworkCore;
using Moq;

namespace GabineteFlow.Infrastructure.Integration.Tests;

/// <summary>The GDPR export reads purchases and XD contact state from every authorized clinic,
/// never from a clinic outside the requested scope, and without the 1000-row cap of the screen lists.</summary>
public sealed class PatientExportScopeTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    private ApplicationDbContext AppDb()
    {
        return new ApplicationDbContext(
            new DbContextOptionsBuilder<ApplicationDbContext>().UseNpgsql(fixture.Connection).Options
        );
    }

    [PostgresFact]
    public async Task Export_lists_every_purchase_of_the_authorized_clinics_and_none_outside_them()
    {
        var now = new DateTimeOffset(2031, 5, 4, 10, 0, 0, TimeSpan.Zero);
        await using var setup = AppDb();
        var (patient, authorized, outside) = await ClinicsWithPatientAsync(setup, now);
        var current = fixture.ClinicId;
        var currentArticle = new Article(current, "Artigo export A", 5m, 23m, ArticleKind.Product);
        var authorizedArticle = new Article(authorized, "Artigo export B", 7m, 23m, ArticleKind.Product);
        var outsideArticle = new Article(outside, "Artigo export C", 9m, 23m, ArticleKind.Product);
        setup.AddRange(currentArticle, authorizedArticle, outsideArticle);
        // More purchases than the screen list returns: the export must not cut them silently.
        var currentSales = Enumerable
            .Range(0, 1001)
            .Select(i => PatientSale(current, currentArticle, patient.Id, now.AddMinutes(-i)))
            .ToList();
        var authorizedSale = PatientSale(authorized, authorizedArticle, patient.Id, now);
        var outsideSale = PatientSale(outside, outsideArticle, patient.Id, now);
        setup.AddRange(currentSales);
        setup.AddRange(authorizedSale, outsideSale);
        await setup.SaveChangesAsync();

        await using var db = AppDb();
        var exported = await new SalesRepository(db, TimeProvider.System).ExportPatientSalesAsync(
            [current, authorized],
            patient.Id,
            default
        );

        var ids = exported.Select(x => x.Id).ToHashSet();
        Assert.Equal(1002, exported.Count);
        Assert.Contains(authorizedSale.Id, ids);
        Assert.True(currentSales.All(x => ids.Contains(x.Id)));
        Assert.DoesNotContain(outsideSale.Id, ids);
    }

    [PostgresFact]
    public async Task Export_lists_xd_contact_state_of_the_authorized_clinics_and_none_outside_them()
    {
        var now = new DateTimeOffset(2031, 5, 4, 10, 0, 0, TimeSpan.Zero);
        await using var setup = AppDb();
        var (patient, authorized, outside) = await ClinicsWithPatientAsync(setup, now);
        var connection = Guid.NewGuid();
        var baseCustomer = Random.Shared.Next(100_000, 800_000);
        foreach (var (clinic, offset) in new[] { (fixture.ClinicId, 0), (authorized, 1), (outside, 2) })
        {
            var customer = baseCustomer + offset;
            var reference = new ExternalCustomerReference(
                clinic,
                patient.Id,
                connection,
                customer,
                $"K{customer}",
                now
            );
            setup.AddRange(reference, new XdContactState(clinic, reference.Id, XdContactField.Phone));
        }

        await setup.SaveChangesAsync();

        await using var db = AppDb();
        var exported = await new PatientPrivacyRepository(
            db,
            TimeProvider.System,
            new Mock<Communications.ICommunicationPrivacyService>().Object,
            new Mock<Communications.IRecipientPreferencesService>().Object
        ).XdContactsAsync([fixture.ClinicId, authorized], patient.Id, default);

        Assert.Equal([baseCustomer, baseCustomer + 1], exported.Select(x => x.XdCustomerId).Order());
    }

    // Two more clinics of the same company: one the user may read, one outside the requested scope.
    private async Task<(Patient Patient, Guid Authorized, Guid Outside)> ClinicsWithPatientAsync(
        ApplicationDbContext setup,
        DateTimeOffset now
    )
    {
        var organization = await setup
            .ClinicOrganizations.Where(x => x.ClinicId == fixture.ClinicId)
            .Select(x => x.OrganizationId)
            .SingleAsync();
        var marker = Guid.NewGuid().ToString("N")[..8];
        var authorized = new Clinic(Guid.NewGuid(), $"Gabinete autorizado {marker}");
        var outside = new Clinic(Guid.NewGuid(), $"Gabinete fora {marker}");
        var patient = new Patient(organization, "Cliente Exportação", now, null, "912000333");
        setup.AddRange(
            authorized,
            outside,
            new ClinicOrganization(authorized.Id, organization),
            new ClinicOrganization(outside.Id, organization),
            patient
        );
        await setup.SaveChangesAsync();
        return (patient, authorized.Id, outside.Id);
    }

    private static Sale PatientSale(Guid clinic, Article article, Guid patient, DateTimeOffset at)
    {
        return Sale.Create(
            clinic,
            [(article, 1)],
            PaymentMethod.Cash,
            patient,
            "export-test",
            at,
            Guid.NewGuid().ToString("N")
        );
    }
}
