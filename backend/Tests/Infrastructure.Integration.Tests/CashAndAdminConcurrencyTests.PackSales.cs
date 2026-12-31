using GabineteFlow.Application.Dtos;
using GabineteFlow.Communications;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Domain.Enums;
using GabineteFlow.Domain.Exceptions;
using GabineteFlow.Infrastructure.Repositories;
using Microsoft.EntityFrameworkCore;
using Moq;

namespace GabineteFlow.Infrastructure.Integration.Tests;

// A pack sale and the anonymization of its patient share the patient lock: whichever commits first wins,
// and no active pack balance can be left on an anonymized patient.
public sealed partial class CashAndAdminConcurrencyTests
{
    private sealed record PackSaleScenario(
        Guid OrganizationId,
        Patient Patient,
        Sale Sale,
        CashMovement Movement,
        DateOnly Day,
        FixedClock Clock
    );

    [PostgresFact]
    public async Task A_pack_sale_waiting_for_the_anonymization_is_refused_and_grants_no_sessions()
    {
        var scenario = await PackSaleScenarioAsync();
        var context = new ClinicContext(fixture.ClinicId, "pack-anonymize-first");
        var pause = new PauseSave();
        await using var anonDb = AppDb(pause);
        await using var saleDb = AppDb();

        var anonTask = Record.ExceptionAsync(() => AnonymizeAsync(anonDb, scenario, context));
        await pause.Reached.Task.WaitAsync(TimeSpan.FromSeconds(10));
        var saleTask = Record.ExceptionAsync(() =>
            new SalesRepository(saleDb, scenario.Clock).AddSaleAsync(
                context,
                scenario.Sale,
                scenario.Movement,
                scenario.Day,
                default
            )
        );

        try
        {
            await Task.Delay(200);
            Assert.False(saleTask.IsCompleted);
        }
        finally
        {
            pause.Continue.TrySetResult();
            await Task.WhenAll(anonTask, saleTask).WaitAsync(TimeSpan.FromSeconds(10));
        }

        Assert.Null(await anonTask);
        Assert.IsType<ConflictException>(await saleTask);
        await using var verify = AppDb();
        Assert.False(await verify.PatientSessionPacks.AnyAsync(x => x.PatientId == scenario.Patient.Id));
        Assert.False(await verify.Sales.AnyAsync(x => x.Id == scenario.Sale.Id));
    }

    [PostgresFact]
    public async Task An_anonymization_waiting_for_a_pack_sale_sees_the_new_pack_and_is_refused()
    {
        var scenario = await PackSaleScenarioAsync();
        var context = new ClinicContext(fixture.ClinicId, "pack-sale-first");
        var pause = new PauseSave();
        await using var saleDb = AppDb(pause);
        await using var anonDb = AppDb();

        var saleTask = Record.ExceptionAsync(() =>
            new SalesRepository(saleDb, scenario.Clock).AddSaleAsync(
                context,
                scenario.Sale,
                scenario.Movement,
                scenario.Day,
                default
            )
        );
        await pause.Reached.Task.WaitAsync(TimeSpan.FromSeconds(10));
        var anonTask = Record.ExceptionAsync(() => AnonymizeAsync(anonDb, scenario, context));

        try
        {
            await Task.Delay(200);
            Assert.False(anonTask.IsCompleted);
        }
        finally
        {
            pause.Continue.TrySetResult();
            await Task.WhenAll(saleTask, anonTask).WaitAsync(TimeSpan.FromSeconds(10));
        }

        Assert.Null(await saleTask);
        Assert.IsType<ConflictException>(await anonTask);
        await using var verify = AppDb();
        Assert.False(
            await verify
                .Patients.Where(x => x.Id == scenario.Patient.Id)
                .Select(x => x.IsAnonymized)
                .SingleAsync()
        );
        Assert.Equal(
            3,
            await verify
                .PatientSessionPacks.Where(x => x.PatientId == scenario.Patient.Id)
                .Select(x => x.RemainingSessions)
                .SingleAsync()
        );
    }

    private static Task<int> AnonymizeAsync(
        ApplicationDbContext db,
        PackSaleScenario scenario,
        ClinicContext context
    )
    {
        var comms = new Mock<ICommunicationPrivacyService>();
        comms
            .Setup(x =>
                x.ErasePatientMessagesAsync(
                    scenario.OrganizationId,
                    scenario.Patient.Id,
                    It.IsAny<CancellationToken>()
                )
            )
            .Returns(Task.CompletedTask);
        var prefs = new Mock<IRecipientPreferencesService>();
        prefs
            .Setup(x =>
                x.WithdrawAllAsync(
                    scenario.OrganizationId,
                    scenario.Patient.Id,
                    It.IsAny<string>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .Returns(Task.CompletedTask);
        return new PatientPrivacyRepository(db, scenario.Clock, comms.Object, prefs.Object).AnonymizeAsync(
            context,
            scenario.OrganizationId,
            scenario.Patient.Id,
            scenario.Patient.Version,
            default
        );
    }

    // A fresh day per scenario keeps these sales away from days closed by other tests.
    private async Task<PackSaleScenario> PackSaleScenarioAsync()
    {
        var day = new DateOnly(2036, 1, 1).AddDays(Random.Shared.Next(0, 3000));
        var noon = new DateTimeOffset(day.ToDateTime(new TimeOnly(12, 0)), TimeSpan.Zero);
        var clock = new FixedClock(noon);
        var context = new ClinicContext(fixture.ClinicId, "pack-race-setup");
        await using var setup = AppDb();
        var organization = await setup
            .ClinicOrganizations.Where(x => x.ClinicId == fixture.ClinicId)
            .Select(x => x.OrganizationId)
            .SingleAsync();
        var article = await new SalesRepository(setup, clock).AddArticleAsync(
            context,
            new CreateArticle($"Pack corrida {Guid.NewGuid():N}"[..20], 30m, 23m, ArticleKind.Service),
            default
        );
        var patient = new Patient(organization, "Cliente Pack Corrida", noon, null, "912000222");
        setup.AddRange(new SessionPackTemplate(fixture.ClinicId, article.Id, null, 3, null), patient);
        await setup.SaveChangesAsync();

        var items = await new SalesRepository(setup, clock).LoadSaleItemsAsync(
            fixture.ClinicId,
            [new SaleItem(article.Id, 1)],
            default
        );
        var sale = Sale.Create(
            fixture.ClinicId,
            items,
            PaymentMethod.Card,
            patient.Id,
            context.ActorId,
            noon,
            $"key-{Guid.NewGuid():N}"
        );
        var movement = CashMovement.Create(
            fixture.ClinicId,
            CashMovementType.Income,
            PaymentMethod.Card,
            sale.Total,
            $"Venda {sale.Reference}",
            context.ActorId,
            noon,
            patientId: patient.Id,
            saleId: sale.Id
        );
        return new PackSaleScenario(organization, patient, sale, movement, day, clock);
    }
}
