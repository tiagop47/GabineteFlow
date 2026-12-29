using System.Data.Common;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Domain.Enums;
using GabineteFlow.Infrastructure;
using GabineteFlow.Infrastructure.Repositories;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace GabineteFlow.Infrastructure.Integration.Tests;

public sealed class ArticleImportQueryTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    private sealed class Counter : DbCommandInterceptor
    {
        public int Reads { get; set; }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<DbDataReader> result,
            CancellationToken ct = default
        )
        {
            if (command.CommandText.TrimStart().StartsWith("SELECT", StringComparison.OrdinalIgnoreCase))
            {
                Reads++;
            }

            return ValueTask.FromResult(result);
        }
    }

    [PostgresFact]
    public async Task Ownership_lookups_do_not_grow_with_the_imported_catalog()
    {
        var counter = new Counter();
        await using var db = new ApplicationDbContext(
            new DbContextOptionsBuilder<ApplicationDbContext>()
                .UseNpgsql(fixture.Connection)
                .AddInterceptors(counter)
                .Options
        );
        var importer = new XdArticleImportRepository(db, TimeProvider.System);

        XdArticleCatalog Catalog(int count)
        {
            var rows = Enumerable
                .Range(1, count)
                .Select(i => new XdCatalogArticle(
                    $"ITEM-{i}",
                    $"Artigo {i}",
                    10m,
                    23m,
                    ArticleKind.Product,
                    null,
                    false
                ))
                .ToArray();
            return new XdArticleCatalog(
                fixture.Xd.ConnectionId,
                [],
                rows,
                rows.Select(x => x.Key).ToHashSet(),
                0
            );
        }

        Assert.Equal(
            1,
            (
                await importer.ImportAsync(new ClinicContext(fixture.ClinicId, "actor"), Catalog(1), default)
            ).ImportedArticles
        );
        var one = counter.Reads;
        counter.Reads = 0;
        Assert.Equal(
            9,
            (
                await importer.ImportAsync(new ClinicContext(fixture.ClinicId, "actor"), Catalog(10), default)
            ).ImportedArticles
        );
        Assert.Equal(3, one);
        Assert.Equal(one, counter.Reads);
    }
}
