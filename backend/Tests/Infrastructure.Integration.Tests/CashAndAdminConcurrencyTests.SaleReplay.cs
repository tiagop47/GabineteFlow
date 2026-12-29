using System.Data.Common;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Application.Services;
using GabineteFlow.Domain.Enums;
using GabineteFlow.Domain.Exceptions;
using GabineteFlow.Infrastructure.Repositories;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace GabineteFlow.Infrastructure.Integration.Tests;

public sealed partial class CashAndAdminConcurrencyTests
{
    [PostgresTheory]
    [InlineData(PaymentMethod.Card, true)]
    [InlineData(PaymentMethod.Cash, false)]
    public async Task Cash_close_between_sale_lookup_and_lock_preserves_idempotent_intent(
        PaymentMethod method,
        bool sameIntent
    )
    {
        var scenario = await PackSaleScenarioAsync();
        var context = new ClinicContext(fixture.ClinicId, "sale-replay-after-close");
        var request = new CreateSale(
            method,
            scenario.Sale.Lines.Select(x => new SaleItem(x.ArticleId, x.Quantity)).ToArray(),
            scenario.Patient.Id
        );
        var commitAndClose = new BeforeCashDayLock(async () =>
        {
            await using var winnerDb = AppDb();
            var winner = new SalesRepository(winnerDb, scenario.Clock);
            Assert.True(
                await winner.AddSaleAsync(context, scenario.Sale, scenario.Movement, scenario.Day, default)
            );
            await new ClinicRepository(winnerDb, scenario.Clock).CloseCashDayAsync(
                context,
                new BlindCashCloseRequest(
                    scenario.Day.ToString("yyyy-MM-dd"),
                    0m,
                    scenario.Sale.Total,
                    0m,
                    null
                ),
                scenario.Clock.GetUtcNow(),
                "Fechado",
                default
            );
        });
        await using var retryDb = AppDb(commitAndClose);
        var retry = new SalesService(
            new SalesRepository(retryDb, scenario.Clock),
            new ClinicRepository(retryDb, scenario.Clock),
            scenario.Clock
        );
        if (sameIntent)
        {
            var result = await retry.SellAsync(context, request, scenario.Sale.IdempotencyKey, default);
            Assert.True(result.Replayed);
            Assert.Equal(scenario.Sale.Id, result.Sale.Id);
        }
        else
        {
            var conflict = await Assert.ThrowsAsync<ConflictException>(() =>
                retry.SellAsync(context, request, scenario.Sale.IdempotencyKey, default)
            );
            Assert.Contains("chave já foi usada", conflict.Message);
        }

        Assert.Equal(1, await retryDb.CashMovements.CountAsync(x => x.PatientId == scenario.Patient.Id));
    }

    private sealed class BeforeCashDayLock(Func<Task> commitAndClose) : DbCommandInterceptor
    {
        public override async ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<int> result,
            CancellationToken cancellationToken = default
        )
        {
            if (
                command.CommandText.Contains("pg_advisory_xact_lock", StringComparison.Ordinal)
                && command
                    .Parameters.Cast<DbParameter>()
                    .Any(x => x.Value is string key && key.StartsWith("cash-day:", StringComparison.Ordinal))
            )
            {
                await commitAndClose();
            }

            return result;
        }
    }
}
