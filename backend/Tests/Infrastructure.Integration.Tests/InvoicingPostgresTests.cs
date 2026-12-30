using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Application.Services;
using GabineteFlow.Domain.Commercial;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Domain.Enums;
using GabineteFlow.Infrastructure;
using GabineteFlow.Infrastructure.Repositories;
using GabineteFlow.Invoicing;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace GabineteFlow.Infrastructure.Integration.Tests;

public sealed class InvoicingPostgresTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    private sealed class Clock : TimeProvider
    {
        private DateTimeOffset now = new(2033, 5, 1, 12, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow()
        {
            return now;
        }

        public void Advance(int minutes)
        {
            now = now.AddMinutes(minutes);
        }
    }

    private sealed class Licence : IInvoicingLicensing
    {
        public bool Active { get; set; } = true;

        public Task<bool> HasModuleAsync(Guid organizationId, string module, CancellationToken ct)
        {
            return Task.FromResult(Active && module == ModuleCatalog.Invoicing);
        }
    }

    private readonly Clock clock = new();
    private readonly Licence licence = new();
    private readonly SimulatedFiscalDocumentProvider provider = new();
    private readonly InvoicingWakeup wakeup = new();
    private static readonly TimeSpan BarrierTimeout = TimeSpan.FromSeconds(15);

    private ApplicationDbContext AppDb(string? connection = null)
    {
        return new ApplicationDbContext(
            new DbContextOptionsBuilder<ApplicationDbContext>()
                .UseNpgsql(connection ?? fixture.Connection)
                .Options
        );
    }

    private sealed class TestDatabase(ApplicationDbContext db) : IInvoicingDatabase
    {
        public DbContext Context => db;
    }

    private FiscalPlanner Planner(ApplicationDbContext db)
    {
        return new FiscalPlanner(new TestDatabase(db), licence, wakeup);
    }

    private FiscalProcessor Processor(ApplicationDbContext db)
    {
        return new FiscalProcessor(new TestDatabase(db), licence, clock, provider);
    }

    private ClinicContext Context => new(fixture.ClinicId, "fiscal-test");

    private async Task<Guid> ConfigureAsync(bool paused = false, bool autoRedraft = false)
    {
        await using var db = AppDb();
        var organization = await db
            .ClinicOrganizations.Where(x => x.ClinicId == fixture.ClinicId)
            .Select(x => x.OrganizationId)
            .SingleAsync();
        var settings = await db.Set<InvoicingSettings>().FindAsync(organization);
        if (settings is null)
        {
            settings = new InvoicingSettings { OrganizationId = organization };
            db.Add(settings);
        }

        settings.Active = true;
        settings.Paused = paused;
        settings.AutomaticRedraft = autoRedraft;
        settings.ConnectionId = Guid.NewGuid();
        settings.ProviderCompanyId = 1;
        settings.DocumentSetId = 2;
        await db.SaveChangesAsync();
        return organization;
    }

    private async Task<(Guid Organization, Guid Source)> SeedAsync(
        bool paused = false,
        bool autoRedraft = false
    )
    {
        var organization = await ConfigureAsync(paused, autoRedraft);
        var source = await SellAsync();
        return (organization, source);
    }

    private async Task<Guid> SellAsync(string? connection = null, bool replay = false)
    {
        var key = Guid.NewGuid().ToString("N");
        await using var db = AppDb(connection);
        var sales = new SalesRepository(db, clock, Planner(db));
        var clinic = new ClinicRepository(db, clock);
        var article = await sales.AddArticleAsync(
            Context,
            new CreateArticle($"Artigo {key}", 20m, 23m, ArticleKind.Product),
            default
        );
        var service = new SalesService(sales, clinic, clock);
        var request = new CreateSale(PaymentMethod.Card, [new SaleItem(article.Id, 1)]);
        var first = await service.SellAsync(Context, request, key, default);
        Assert.False(first.Replayed);
        if (replay)
        {
            await using var second = AppDb(connection);
            var secondService = new SalesService(
                new SalesRepository(second, clock, Planner(second)),
                new ClinicRepository(second, clock),
                clock
            );
            var reused = await secondService.SellAsync(Context, request, key, default);
            Assert.True(reused.Replayed);
            Assert.Equal(first.Sale.Id, reused.Sale.Id);
        }

        return first.Sale.Id;
    }

    private async Task<FiscalDocument> ReadAsync(Guid source, FiscalAction action = FiscalAction.Issue)
    {
        await using var db = AppDb();
        return await db.Set<FiscalDocument>()
            .AsNoTracking()
            .SingleAsync(x => x.ClinicId == fixture.ClinicId && x.SourceId == source && x.Action == action);
    }

    private async Task<bool> TickAsync(CancellationToken ct = default, string? connection = null)
    {
        await using var db = AppDb(connection);
        return await Processor(db).ProcessOneAsync(ct);
    }

    private async Task VoidAsync(Guid sale, string? connection = null)
    {
        await using var db = AppDb(connection);
        await new SalesRepository(db, clock, Planner(db)).VoidSaleAsync(
            Context,
            sale,
            "Devolução integral",
            clock.GetUtcNow(),
            new DateOnly(2033, 5, 1),
            default
        );
    }

    private async Task ForceExpiredDraftingAsync(Guid source)
    {
        await using var db = AppDb();
        var doc = await db.Set<FiscalDocument>()
            .SingleAsync(x =>
                x.ClinicId == fixture.ClinicId && x.SourceId == source && x.Action == FiscalAction.Issue
            );
        var claimedAt = clock.GetUtcNow().AddMinutes(-20);
        doc.State = FiscalState.Drafting;
        doc.ActiveAttemptNumber = 1;
        doc.LeaseId = Guid.NewGuid();
        doc.LeaseUntil = clock.GetUtcNow().AddMinutes(-1);
        db.Add(
            new FiscalDocumentAttempt
            {
                FiscalDocumentId = doc.Id,
                AttemptNumber = 1,
                ClaimedAt = claimedAt,
                LeaseUntil = doc.LeaseUntil,
            }
        );
        await db.SaveChangesAsync();
    }

    [PostgresFact]
    public async Task Two_processors_share_one_attempt_and_one_close()
    {
        var (_, source) = await SeedAsync();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        provider.Before = async (operation, ct) =>
        {
            if (operation == FiscalProviderOperation.Insert)
            {
                entered.SetResult();
                await release.Task.WaitAsync(ct);
            }

            return null;
        };
        var first = TickAsync();
        try
        {
            await entered.Task.WaitAsync(BarrierTimeout);
            using var timeout = new CancellationTokenSource(BarrierTimeout);
            Assert.False(await TickAsync(timeout.Token));
        }
        finally
        {
            release.TrySetResult();
            await first.WaitAsync(BarrierTimeout);
        }

        Assert.True(await TickAsync());
        Assert.Equal(FiscalState.Issued, (await ReadAsync(source)).State);
        Assert.Equal(1, provider.Count(FiscalProviderOperation.Insert));
        Assert.Equal(1, provider.Count(FiscalProviderOperation.Close));
    }

    [PostgresFact]
    public async Task Idempotent_sale_replay_has_one_intent()
    {
        await ConfigureAsync();
        var sale = await SellAsync(replay: true);
        Assert.Equal(FiscalState.Pending, (await ReadAsync(sale)).State);
        await using var db = AppDb();
        Assert.Equal(
            FiscalChannel.Moloni,
            await db
                .CashMovements.Where(x =>
                    x.ClinicId == fixture.ClinicId && x.SaleId == sale && x.Type == CashMovementType.Income
                )
                .Select(x => x.FiscalChannel)
                .SingleAsync()
        );
    }

    [PostgresFact]
    public async Task Restart_after_send_reconciles_the_original_draft_after_the_lease()
    {
        var (_, source) = await SeedAsync();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var abandoned = new CancellationTokenSource();
        provider.After = async (operation, ct) =>
        {
            if (operation == FiscalProviderOperation.Insert)
            {
                entered.SetResult();
                await Task.Delay(Timeout.InfiniteTimeSpan, ct);
            }

            return null;
        };
        var first = TickAsync(abandoned.Token);
        try
        {
            await entered.Task.WaitAsync(BarrierTimeout);
            var doc = await ReadAsync(source);
            Assert.Equal(FiscalState.Drafting, doc.State);
            await using var db = AppDb();
            var attempt = await db.Set<FiscalDocumentAttempt>()
                .SingleAsync(x => x.FiscalDocumentId == doc.Id);
            Assert.NotNull(attempt.SendStartedAt);
        }
        finally
        {
            await abandoned.CancelAsync();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first.WaitAsync(BarrierTimeout));
        }

        Assert.False(await TickAsync());
        clock.Advance(16);
        Assert.True(await TickAsync());
        Assert.Equal(FiscalState.Drafted, (await ReadAsync(source)).State);
        Assert.True(await TickAsync());
        Assert.Equal(FiscalState.Issued, (await ReadAsync(source)).State);
        Assert.Equal(1, provider.Count(FiscalProviderOperation.Insert));
    }

    [PostgresFact]
    public async Task Empty_search_does_not_authorize_another_insert_by_default()
    {
        var (_, source) = await SeedAsync();
        provider.Before = (op, _) =>
            Task.FromResult<FiscalProviderOutcome?>(
                op == FiscalProviderOperation.Insert ? FiscalProviderOutcome.Unknown : null
            );
        Assert.True(await TickAsync());
        for (var i = 0; i < 3; i++)
        {
            clock.Advance(65);
            Assert.True(await TickAsync());
            Assert.Equal(FiscalState.DraftUnknown, (await ReadAsync(source)).State);
        }

        Assert.Equal(1, provider.Count(FiscalProviderOperation.Insert));
        Assert.Equal(0, provider.Count(FiscalProviderOperation.Close));
    }

    [PostgresFact]
    public async Task Lost_close_reconciles_only_by_authorized_id()
    {
        var (_, source) = await SeedAsync();
        provider.After = (op, _) =>
            Task.FromResult<FiscalProviderOutcome?>(
                op == FiscalProviderOperation.Close ? FiscalProviderOutcome.Unknown : null
            );
        Assert.True(await TickAsync());
        Assert.True(await TickAsync());
        var uncertain = await ReadAsync(source);
        Assert.Equal(FiscalState.CloseUnknown, uncertain.State);
        Assert.True(uncertain.CloseUncertain);
        clock.Advance(2);
        Assert.True(await TickAsync());
        var issued = await ReadAsync(source);
        Assert.Equal(FiscalState.Issued, issued.State);
        Assert.Equal(uncertain.AuthorizedDraftId, issued.ProviderDocumentId);
        Assert.Equal(1, provider.Count(FiscalProviderOperation.Insert));
        Assert.Equal(1, provider.Count(FiscalProviderOperation.Close));
        Assert.Equal(0, provider.Count(FiscalProviderOperation.Search));
    }

    [PostgresFact]
    public async Task Close_review_keeps_reconciling_and_accepts_a_late_issue_after_void()
    {
        var (_, source) = await SeedAsync();
        provider.Before = (op, _) =>
            Task.FromResult<FiscalProviderOutcome?>(
                op == FiscalProviderOperation.Close ? FiscalProviderOutcome.Unknown : null
            );
        Assert.True(await TickAsync());
        Assert.True(await TickAsync());
        clock.Advance(31);
        Assert.True(await TickAsync());
        var review = await ReadAsync(source);
        Assert.Equal(FiscalState.Review, review.State);
        Assert.True(review.CloseUncertain);
        await VoidAsync(source);
        Assert.Equal(1, provider.Count(FiscalProviderOperation.Close));
        Assert.Equal(0, provider.Count(FiscalProviderOperation.DeleteDraft));

        // Model the original request eventually taking effect at the provider.
        provider.Before = null;
        var late = await provider.CloseAsync(
            review.Scope,
            review.AuthorizedDraftId!.Value,
            review.Payload,
            review.LocalDate(review.CloseStartedAt!.Value),
            default
        );
        Assert.Equal(FiscalProviderOutcome.Success, late.Outcome);
        clock.Advance(65);
        Assert.True(await TickAsync());
        Assert.Equal(FiscalState.Issued, (await ReadAsync(source)).State);
        Assert.Equal(FiscalState.Pending, (await ReadAsync(source, FiscalAction.Credit)).State);
        Assert.Equal(1, provider.Count(FiscalProviderOperation.Insert));
        Assert.Equal(2, provider.Count(FiscalProviderOperation.Close));
    }

    [PostgresFact]
    public async Task Void_during_close_commits_one_credit_intent_with_issuance()
    {
        var (_, sale) = await SeedAsync();
        Assert.True(await TickAsync());
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        provider.Before = async (op, ct) =>
        {
            if (op == FiscalProviderOperation.Close)
            {
                entered.SetResult();
                await release.Task.WaitAsync(ct);
            }

            return null;
        };
        var closing = TickAsync();
        try
        {
            await entered.Task.WaitAsync(BarrierTimeout);
            await VoidAsync(sale).WaitAsync(BarrierTimeout);
            Assert.True((await ReadAsync(sale)).VoidRequested);
        }
        finally
        {
            release.TrySetResult();
            await closing.WaitAsync(BarrierTimeout);
        }

        var original = await ReadAsync(sale);
        var credit = await ReadAsync(sale, FiscalAction.Credit);
        Assert.Equal(FiscalState.Issued, original.State);
        Assert.Equal(FiscalState.Pending, credit.State);
        Assert.Equal(original.Id, credit.RelatedDocumentId);
        Assert.Equal(original.ProviderDocumentId, credit.Payload.RelatedProviderDocumentId);
    }

    [PostgresTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Late_abandoned_draft_is_deleted_or_flagged_if_issued_outside_the_app(bool issuedOutside)
    {
        var (organization, source) = await SeedAsync();
        provider.Before = (op, _) =>
            Task.FromResult<FiscalProviderOutcome?>(
                op == FiscalProviderOperation.Insert ? FiscalProviderOutcome.Unknown : null
            );
        Assert.True(await TickAsync());
        clock.Advance(16);
        Assert.True(await TickAsync());
        var unknown = await ReadAsync(source);
        string reference;
        await using (var db = AppDb())
        {
            reference = await db.Set<FiscalDocumentAttempt>()
                .Where(x => x.FiscalDocumentId == unknown.Id)
                .Select(x => x.Reference)
                .SingleAsync();
            await Processor(db)
                .RequestRedraftAsync(
                    organization,
                    fixture.ClinicId,
                    unknown.Id,
                    unknown.Version,
                    "leader-test",
                    "Pesquisa sem resultado",
                    default
                );
        }

        provider.Before = null;
        Assert.True(await TickAsync());
        Assert.True(await TickAsync());
        var current = await ReadAsync(source);
        Assert.Equal(FiscalState.Issued, current.State);
        var orphan = await provider.InsertDraftAsync(
            unknown.Scope,
            reference,
            unknown.Payload,
            new DateOnly(2033, 5, 1),
            default
        );
        Assert.NotEqual(current.ProviderDocumentId, orphan.Value);
        if (issuedOutside)
        {
            var external = await provider.CloseAsync(
                unknown.Scope,
                orphan.Value,
                unknown.Payload,
                new DateOnly(2033, 5, 1),
                default
            );
            Assert.Equal(FiscalProviderOutcome.Success, external.Outcome);
            clock.Advance(2);
            Assert.True(await TickAsync());
            var review = await ReadAsync(source);
            Assert.Equal(FiscalState.Review, review.State);
            Assert.True(review.DuplicateDetected);
            Assert.Equal(current.AuthorizedDraftId, review.AuthorizedDraftId);
            Assert.Equal(0, provider.Count(FiscalProviderOperation.DeleteDraft));
            return;
        }

        provider.After = (op, _) =>
            Task.FromResult<FiscalProviderOutcome?>(
                op == FiscalProviderOperation.DeleteDraft ? FiscalProviderOutcome.Unknown : null
            );
        clock.Advance(2);
        Assert.True(await TickAsync());
        Assert.Equal(current.ProviderDocumentId, Assert.Single(provider.Documents).Id);
        Assert.Equal(1, provider.Count(FiscalProviderOperation.Close));
        Assert.Equal(1, provider.Count(FiscalProviderOperation.DeleteDraft));

        clock.Advance(6);
        Assert.True(await TickAsync());
        await using var check = AppDb();
        Assert.Empty(
            await check
                .Set<FiscalDocumentAttempt>()
                .Where(x => x.FiscalDocumentId == current.Id && x.Reference == reference)
                .Select(x => x.OrphanDraftIds)
                .SingleAsync()
        );
    }

    [PostgresFact]
    public async Task Result_after_lease_expiry_cannot_overwrite_the_document()
    {
        var (_, source) = await SeedAsync();
        provider.After = (op, _) =>
        {
            if (op == FiscalProviderOperation.Insert)
            {
                clock.Advance(16);
            }

            return Task.FromResult<FiscalProviderOutcome?>(null);
        };
        Assert.True(await TickAsync());
        var expired = await ReadAsync(source);
        Assert.Equal(FiscalState.Drafting, expired.State);
        Assert.Null(expired.AuthorizedDraftId);
        Assert.True(await TickAsync());
        var recovered = await ReadAsync(source);
        Assert.Equal(FiscalState.Drafted, recovered.State);
        Assert.Equal(Assert.Single(provider.Documents).Id, recovered.AuthorizedDraftId);
        Assert.Equal(1, provider.Count(FiscalProviderOperation.Insert));
    }

    [PostgresFact]
    public async Task Expired_draft_claim_before_dispatch_retries_without_a_duplicate()
    {
        var (_, source) = await SeedAsync();
        await ForceExpiredDraftingAsync(source);
        Assert.True(await TickAsync());
        var drafted = await ReadAsync(source);
        Assert.Equal(FiscalState.Drafted, drafted.State);
        Assert.Equal(1, provider.Count(FiscalProviderOperation.Insert));
        Assert.Single(provider.Documents);
        Assert.True(await TickAsync());
        Assert.Equal(FiscalState.Issued, (await ReadAsync(source)).State);
        Assert.Equal(1, provider.Count(FiscalProviderOperation.Close));

        await using var db = AppDb();
        var attempts = await db.Set<FiscalDocumentAttempt>()
            .Where(x => x.FiscalDocumentId == drafted.Id)
            .OrderBy(x => x.AttemptNumber)
            .ToListAsync();
        Assert.Equal(2, attempts.Count);
        Assert.Null(attempts[0].SendStartedAt);
        Assert.Equal(FiscalProviderOutcome.NotAttempted, attempts[0].Result);
        Assert.NotNull(attempts[1].SendStartedAt);
    }

    [PostgresFact]
    public async Task Expired_draft_claim_before_dispatch_cancels_a_voided_document()
    {
        var (_, source) = await SeedAsync();
        await ForceExpiredDraftingAsync(source);
        await VoidAsync(source);
        Assert.True(await TickAsync());
        var doc = await ReadAsync(source);
        Assert.Equal(FiscalState.Cancelled, doc.State);
        Assert.True(doc.VoidRequested);
        Assert.Equal(0, provider.Count(FiscalProviderOperation.Insert));
        Assert.Empty(provider.Documents);

        await using var db = AppDb();
        var attempt = await db.Set<FiscalDocumentAttempt>()
            .SingleAsync(x => x.FiscalDocumentId == doc.Id);
        Assert.Null(attempt.SendStartedAt);
        Assert.Equal(FiscalProviderOutcome.NotAttempted, attempt.Result);
    }

    [PostgresFact]
    public async Task Expired_draft_claim_without_an_attempt_fails_closed_to_review()
    {
        var (_, source) = await SeedAsync();
        await ForceExpiredDraftingAsync(source);
        await using (var db = AppDb())
        {
            var doc = await db.Set<FiscalDocument>()
                .SingleAsync(x =>
                    x.ClinicId == fixture.ClinicId && x.SourceId == source && x.Action == FiscalAction.Issue
                );
            doc.ActiveAttemptNumber = 2;
            await db.SaveChangesAsync();
        }

        Assert.False(await TickAsync());
        var review = await ReadAsync(source);
        Assert.Equal(FiscalState.Review, review.State);
        Assert.Equal(0, provider.Count(FiscalProviderOperation.Insert));
        Assert.Empty(provider.Documents);
        Assert.False(await TickAsync());
    }

    [PostgresFact]
    public async Task Runtime_grants_allow_sale_payment_void_and_processing_and_protect_history()
    {
        var organization = await ConfigureAsync();
        var role = $"gf_fiscal_{Guid.NewGuid():N}";
        var password = Guid.NewGuid().ToString("N");
        await using var owner = new NpgsqlConnection(fixture.Connection);
        await owner.OpenAsync();
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(directory.FullName, "GabineteFlow.slnx")))
        {
            directory = directory.Parent ?? throw new InvalidOperationException("Repository root not found.");
        }

        var grants = await File.ReadAllTextAsync(
            Path.Combine(directory.FullName, "deploy/vps/app-runtime-role.sql")
        );
        var firstGrant = grants.IndexOf("GRANT USAGE ON SCHEMA public", StringComparison.Ordinal);
        await using (
            var command = new NpgsqlCommand(
                $"""
                 CREATE ROLE "{role}" LOGIN PASSWORD '{password}' NOSUPERUSER NOBYPASSRLS;
                 {grants[firstGrant..].Replace(
                     "gabineteflow_runtime",
                     $"\"{role}\"",
                     StringComparison.Ordinal
                 )}
                 """,
                owner
            )
        )
        {
            await command.ExecuteNonQueryAsync();
        }

        try
        {
            var runtime = new NpgsqlConnectionStringBuilder(fixture.Connection)
            {
                Username = role,
                Password = password,
                Pooling = false,
            }.ConnectionString;
            var sale = await SellAsync(runtime);
            var paid = await PayAsync(organization, runtime);
            Assert.Equal(FiscalDocumentType.InvoiceReceipt, (await ReadAsync(paid)).DocumentType);
            for (var i = 0; i < 4; i++)
            {
                Assert.True(await TickAsync(connection: runtime));
            }

            Assert.Equal(FiscalState.Issued, (await ReadAsync(paid)).State);
            await VoidAsync(sale, runtime);
            Assert.Equal(FiscalState.Pending, (await ReadAsync(sale, FiscalAction.Credit)).State);

            await using var runtimeDb = AppDb(runtime);
            var denied = await Assert.ThrowsAsync<PostgresException>(() =>
                runtimeDb
                    .Set<FiscalDocument>()
                    .Where(x => x.OrganizationId == organization && x.SourceId == sale)
                    .ExecuteDeleteAsync()
            );
            Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, denied.SqlState);
            await using var ownerDb = AppDb();
            var protectedHistory = await Assert.ThrowsAsync<PostgresException>(() =>
                ownerDb
                    .Set<FiscalDocument>()
                    .Where(x => x.OrganizationId == organization && x.SourceId == sale)
                    .ExecuteDeleteAsync()
            );
            Assert.Equal(PostgresErrorCodes.CheckViolation, protectedHistory.SqlState);
        }
        finally
        {
            await using var cleanup = new NpgsqlCommand(
                $"DROP OWNED BY \"{role}\"; DROP ROLE \"{role}\";",
                owner
            );
            await cleanup.ExecuteNonQueryAsync();
        }
    }

    private async Task<Guid> PayAsync(Guid organization, string connection)
    {
        var now = clock.GetUtcNow();
        var patient = new Patient(organization, "Utente sintético", now);
        var service = new Service(fixture.ClinicId, "Consulta sintética", 30, 35m);
        var practitioner = new Practitioner(fixture.ClinicId, "Profissional sintético");
        var appointment = Appointment.Schedule(
            fixture.ClinicId,
            patient,
            service,
            practitioner,
            now.AddDays(1),
            null,
            null,
            null
        );
        await using (var setup = AppDb())
        {
            setup.AddRange(patient, service, practitioner, appointment);
            await setup.SaveChangesAsync();
        }

        await using var db = AppDb(connection);
        var clinic = new ClinicRepository(db, clock, fiscalPlanner: Planner(db));
        var movement = CashMovement.Create(
            fixture.ClinicId,
            CashMovementType.Income,
            PaymentMethod.Card,
            35m,
            "Pagamento sintético",
            Context.ActorId,
            now,
            appointment.Id,
            patient.Id
        );
        await clinic.AddCashMovementAsync(Context, movement, default);
        return movement.Id;
    }

    [PostgresFact]
    public async Task Paused_plans_without_sending_and_revocation_stops_existing_work()
    {
        var (organization, source) = await SeedAsync(true);
        Assert.False(await TickAsync());
        Assert.Equal(FiscalState.Pending, (await ReadAsync(source)).State);
        await using (var db = AppDb())
        {
            var settings = await db.Set<InvoicingSettings>()
                .SingleAsync(x => x.OrganizationId == organization);
            settings.Paused = false;
            await db.SaveChangesAsync();
        }

        licence.Active = false;
        Assert.False(await TickAsync());
        Assert.Equal(0, provider.Count(FiscalProviderOperation.Insert));
        licence.Active = true;
        Assert.True(await TickAsync());
        Assert.Equal(1, provider.Count(FiscalProviderOperation.Insert));
    }

    [PostgresFact]
    public async Task Credit_note_carries_original_line_ids_and_closes_when_correspondence_matches()
    {
        await ConfigureAsync();
        var key = Guid.NewGuid().ToString("N");
        Guid sale;
        await using (var db = AppDb())
        {
            var sales = new SalesRepository(db, clock, Planner(db));
            var clinic = new ClinicRepository(db, clock);
            var firstArticle = await sales.AddArticleAsync(
                Context,
                new CreateArticle($"Artigo A {key}", 15m, 23m, ArticleKind.Product),
                default
            );
            var secondArticle = await sales.AddArticleAsync(
                Context,
                new CreateArticle($"Artigo B {key}", 25m, 23m, ArticleKind.Product),
                default
            );
            var service = new SalesService(sales, clinic, clock);
            var created = await service.SellAsync(
                Context,
                new CreateSale(
                    PaymentMethod.Card,
                    [new SaleItem(firstArticle.Id, 1), new SaleItem(secondArticle.Id, 2)]
                ),
                key,
                default
            );
            sale = created.Sale.Id;
        }

        // Draft and close original FR.
        Assert.True(await TickAsync());
        Assert.True(await TickAsync());
        var original = await ReadAsync(sale, FiscalAction.Issue);
        Assert.Equal(FiscalState.Issued, original.State);

        List<long?> originalProductIds;
        await using (var db = AppDb())
        {
            originalProductIds = await db.Set<FiscalDocumentLine>()
                .AsNoTracking()
                .Where(x => x.FiscalDocumentId == original.Id)
                .OrderBy(x => x.Position)
                .Select(x => x.ProviderDocumentProductId)
                .ToListAsync();
        }

        Assert.Equal(2, originalProductIds.Count);
        Assert.All(originalProductIds, id => Assert.True(id > 0));

        // Void the issued sale -> plans CreditNote with each original line's provider product id.
        await VoidAsync(sale);
        var creditPlanned = await ReadAsync(sale, FiscalAction.Credit);
        Assert.Equal(FiscalState.Pending, creditPlanned.State);
        Assert.Equal(original.ProviderDocumentId, creditPlanned.Payload.RelatedProviderDocumentId);
        Assert.Equal(
            originalProductIds,
            creditPlanned.Payload.Lines.Select(x => x.RelatedProviderDocumentProductId).ToList()
        );

        // Draft and close the credit note through the simulated provider.
        Assert.True(await TickAsync());
        Assert.True(await TickAsync());
        var creditIssued = await ReadAsync(sale, FiscalAction.Credit);
        Assert.Equal(FiscalState.Issued, creditIssued.State);
        Assert.Equal(2, provider.Count(FiscalProviderOperation.Close));
    }
}
