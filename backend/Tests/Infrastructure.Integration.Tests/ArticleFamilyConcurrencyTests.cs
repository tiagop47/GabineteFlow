using GabineteFlow.Application.Dtos;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Domain.Exceptions;
using GabineteFlow.Infrastructure;
using GabineteFlow.Infrastructure.Repositories;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace GabineteFlow.Infrastructure.Integration.Tests;

public sealed class ArticleFamilyConcurrencyTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    private sealed class PauseSave : SaveChangesInterceptor
    {
        public TaskCompletionSource Reached { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource Continue { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData,
            InterceptionResult<int> result,
            CancellationToken ct = default
        )
        {
            Reached.TrySetResult();
            await Continue.Task.WaitAsync(ct);
            return result;
        }
    }

    private ApplicationDbContext Database(params IInterceptor[] interceptors)
    {
        return new ApplicationDbContext(
            new DbContextOptionsBuilder<ApplicationDbContext>()
                .UseNpgsql(fixture.Connection)
                .AddInterceptors(interceptors)
                .Options
        );
    }

    [PostgresFact]
    public async Task Opposing_moves_of_different_rows_cannot_create_a_cycle()
    {
        var context = new ClinicContext(fixture.ClinicId, "family-concurrency");
        await using var setup = Database();
        var catalog = new SalesRepository(setup, TimeProvider.System);
        var a = await catalog.AddFamilyAsync(context, new CreateArticleFamily("Root A"), default);
        var b = await catalog.AddFamilyAsync(context, new CreateArticleFamily("Root B"), default);
        var pause = new PauseSave();
        await using var firstDb = Database(pause);
        await using var secondDb = Database();
        var first = Record.ExceptionAsync(async () =>
            await new SalesRepository(firstDb, TimeProvider.System).UpdateFamilyAsync(
                context,
                a.Id,
                new UpdateArticleFamily(a.Name, b.Id, 0, a.Version),
                default
            )
        );
        await pause.Reached.Task.WaitAsync(TimeSpan.FromSeconds(10));
        var second = Record.ExceptionAsync(async () =>
            await new SalesRepository(secondDb, TimeProvider.System).UpdateFamilyAsync(
                context,
                b.Id,
                new UpdateArticleFamily(b.Name, a.Id, 0, b.Version),
                default
            )
        );
        try
        {
            // The first request has validated its tree but has not saved: the second must wait.
            await Task.Delay(200);
            Assert.False(second.IsCompleted);
        }
        finally
        {
            pause.Continue.TrySetResult();
            await Task.WhenAll(first, second).WaitAsync(TimeSpan.FromSeconds(10));
        }

        Assert.Null(await first);
        Assert.IsType<DomainException>(await second);
        await AssertTreeValid();
    }

    [PostgresFact]
    public async Task Import_waits_for_manual_moves_and_validates_the_committed_local_subtree()
    {
        var context = new ClinicContext(fixture.ClinicId, "family-import-concurrency");
        await using var setup = Database();

        XdArticleCatalog Snapshot(bool nested)
        {
            return new XdArticleCatalog(
                fixture.Xd.ConnectionId,
                Enumerable
                    .Range(1, 4)
                    .Select(id => new XdCatalogFamily(
                        id,
                        $"XD {id}",
                        true,
                        nested && id < 4 ? id + 1 : null,
                        0
                    ))
                    .ToArray(),
                [],
                new HashSet<string>(),
                0
            );
        }

        await new XdArticleImportRepository(setup, TimeProvider.System).ImportAsync(
            context,
            Snapshot(false),
            default
        );
        var importedRoot = await setup
            .ArticleFamilies.AsNoTracking()
            .SingleAsync(x => x.ClinicId == fixture.ClinicId && x.XdGroupId == 1);
        var catalog = new SalesRepository(setup, TimeProvider.System);
        var local = await catalog.AddFamilyAsync(context, new CreateArticleFamily("Local root"), default);
        await catalog.AddFamilyAsync(context, new CreateArticleFamily("Local child", local.Id), default);
        var pause = new PauseSave();
        await using var manualDb = Database(pause);
        await using var importDb = Database();
        var manual = Record.ExceptionAsync(async () =>
            await new SalesRepository(manualDb, TimeProvider.System).UpdateFamilyAsync(
                context,
                local.Id,
                new UpdateArticleFamily(local.Name, importedRoot.Id, 0, local.Version),
                default
            )
        );
        await pause.Reached.Task.WaitAsync(TimeSpan.FromSeconds(10));
        var import = Record.ExceptionAsync(async () =>
            await new XdArticleImportRepository(importDb, TimeProvider.System).ImportAsync(
                context,
                Snapshot(true),
                default
            )
        );
        try
        {
            await Task.Delay(200);
            Assert.False(import.IsCompleted);
        }
        finally
        {
            pause.Continue.TrySetResult();
            await Task.WhenAll(manual, import).WaitAsync(TimeSpan.FromSeconds(10));
        }

        Assert.Null(await manual);
        Assert.IsType<ConflictException>(await import);
        await AssertTreeValid();
    }

    private async Task AssertTreeValid()
    {
        await using var db = Database();
        var parents = await db
            .ArticleFamilies.AsNoTracking()
            .Where(x => x.ClinicId == fixture.ClinicId)
            .ToDictionaryAsync(x => x.Id, x => x.ParentId);
        foreach (var id in parents.Keys)
        {
            var path = new HashSet<Guid>();
            for (Guid? current = id; current.HasValue; current = parents[current.Value])
            {
                Assert.True(path.Add(current.Value), "A family cycle was persisted.");
                Assert.True(path.Count <= ArticleFamily.MaxDepth, "The family depth limit was exceeded.");
            }
        }
    }
}
