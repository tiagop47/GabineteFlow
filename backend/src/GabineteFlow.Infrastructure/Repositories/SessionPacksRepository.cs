using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Domain;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Domain.Enums;
using GabineteFlow.Domain.Exceptions;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace GabineteFlow.Infrastructure.Repositories;

public sealed class SessionPacksRepository(ApplicationDbContext db, TimeProvider clock)
    : ISessionPacksRepository
{
    private const string SettledConflict = "A consulta já está liquidada ou não pode ser liquidada com pack.";

    public async Task<IReadOnlyList<SessionPackTemplateView>> ListTemplatesAsync(
        Guid clinic,
        CancellationToken ct
    )
    {
        var templates = await db
            .SessionPackTemplates.AsNoTracking()
            .Where(x => x.ClinicId == clinic)
            .OrderBy(x => x.Id)
            .ToListAsync(ct);
        var names = await NamesAsync(clinic, templates, ct);
        return templates.Select(x => View(x, names)).ToList();
    }

    public async Task<SessionPackTemplateView> AddTemplateAsync(
        ClinicContext context,
        SaveSessionPackTemplate request,
        CancellationToken ct
    )
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await ArticleCatalogLock.AcquireAsync(db, context.ClinicId, ct);
        var article =
            await db.Articles.SingleOrDefaultAsync(
                x => x.ClinicId == context.ClinicId && x.Id == request.ArticleId,
                ct
            ) ?? throw new NotFoundException();
        // The XD bills its own articles: a pack template only ever points at a local article.
        if (article.XdItemKey is not null)
            throw new DomainException(
                "Os packs de sessões só podem usar artigos locais. Os artigos do XD são faturados pelo XD."
            );
        await EnsureServiceAsync(context.ClinicId, request.ServiceId, ct);
        if (
            await db.SessionPackTemplates.AnyAsync(
                x => x.ClinicId == context.ClinicId && x.ArticleId == article.Id,
                ct
            )
        )
            throw new ConflictException("Este artigo já tem um modelo de pack de sessões.");
        var template = new SessionPackTemplate(
            context.ClinicId,
            article.Id,
            request.ServiceId,
            request.SessionCount,
            request.ValidityDays
        );
        db.SessionPackTemplates.Add(template);
        Audit(context, "SessionPackTemplate.Created", template.Id);
        await Save(ct);
        await transaction.CommitAsync(ct);
        var names = await NamesAsync(context.ClinicId, [template], ct);
        return View(template, names);
    }

    public async Task<SessionPackTemplateView> UpdateTemplateAsync(
        ClinicContext context,
        Guid id,
        UpdateSessionPackTemplate request,
        CancellationToken ct
    )
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await ArticleCatalogLock.AcquireAsync(db, context.ClinicId, ct);
        var template =
            await db.SessionPackTemplates.SingleOrDefaultAsync(
                x => x.ClinicId == context.ClinicId && x.Id == id,
                ct
            ) ?? throw new NotFoundException();
        if (template.Version != request.Version)
            throw new StaleVersionException();
        await EnsureServiceAsync(context.ClinicId, request.ServiceId, ct);
        template.Update(request.ServiceId, request.SessionCount, request.ValidityDays, request.Active);
        Audit(context, "SessionPackTemplate.Updated", id);
        await Save(ct);
        await transaction.CommitAsync(ct);
        var names = await NamesAsync(context.ClinicId, [template], ct);
        return View(template, names);
    }

    public async Task<IReadOnlyList<PatientSessionPackView>> ListPatientPacksAsync(
        Guid clinic,
        Guid patientId,
        CancellationToken ct
    )
    {
        var organization = await OrganizationAsync(clinic, ct);
        if (!await db.Patients.AnyAsync(x => x.OrganizationId == organization && x.Id == patientId, ct))
            throw new NotFoundException();
        return await ListPacksAsync([clinic], patientId, ct);
    }

    public Task<IReadOnlyList<PatientSessionPackView>> ListPatientPacksForClinicsAsync(
        IReadOnlyCollection<Guid> clinicIds,
        Guid patientId,
        CancellationToken ct
    ) => ListPacksAsync(clinicIds, patientId, ct);

    private async Task<IReadOnlyList<PatientSessionPackView>> ListPacksAsync(
        IReadOnlyCollection<Guid> clinicIds,
        Guid patientId,
        CancellationToken ct
    )
    {
        var now = clock.GetUtcNow();
        var packs = await db
            .PatientSessionPacks.AsNoTracking()
            .Where(x => clinicIds.Contains(x.ClinicId) && x.PatientId == patientId)
            .OrderBy(x => x.ClinicId)
            .ThenByDescending(x => x.PurchasedAtUtc)
            .ThenByDescending(x => x.Id)
            .ToListAsync(ct);
        var packIds = packs.Select(x => x.Id).ToList();
        var entries = await db
            .SessionPackLedgerEntries.AsNoTracking()
            .Where(x => packIds.Contains(x.PackId))
            .OrderByDescending(x => x.OccurredAtUtc)
            .ThenByDescending(x => x.Id)
            .ToListAsync(ct);
        var byPack = entries.GroupBy(x => x.PackId).ToDictionary(x => x.Key, x => x.ToList());
        // Service names are clinic-scoped: resolve each clinic's own catalog.
        var serviceNames = new Dictionary<Guid, string>();
        foreach (var group in packs.Where(x => x.ServiceId.HasValue).GroupBy(x => x.ClinicId))
        {
            var names = await ServiceNamesAsync(
                group.Key,
                group.Select(x => x.ServiceId!.Value).Distinct().ToList(),
                ct
            );
            foreach (var (id, name) in names)
                serviceNames[id] = name;
        }
        return packs
            .Select(pack => PackView(pack, byPack.GetValueOrDefault(pack.Id) ?? [], serviceNames, now))
            .ToList();
    }

    public async Task<PatientSessionPackView> AdjustPackAsync(
        ClinicContext context,
        Guid packId,
        AdjustSessionPack request,
        CancellationToken ct
    )
    {
        var reason = Rules.Text(request.Reason, SessionPackLedgerEntry.MaxReasonLength, "Motivo");
        if (reason.Length < 3)
            throw new DomainException("Indique o motivo do ajuste (mínimo 3 caracteres).");
        if (request.Delta == 0)
            throw new DomainException("O ajuste tem de alterar o saldo de sessões.");
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var probe =
            await db
                .PatientSessionPacks.AsNoTracking()
                .Where(x => x.ClinicId == context.ClinicId && x.Id == packId)
                .Select(x => new { x.PatientId })
                .SingleOrDefaultAsync(ct)
            ?? throw new NotFoundException();
        // Same patient lock as anonymization and booking writes: an adjust can never race an
        // anonymization that already validated the pack balances.
        await AvailabilityRepository.LockPatientAsync(db, context.ClinicId, probe.PatientId, ct);
        var organization = await OrganizationAsync(context.ClinicId, ct);
        var patient =
            await db
                .Patients.AsNoTracking()
                .Where(x => x.OrganizationId == organization && x.Id == probe.PatientId)
                .Select(x => new { x.Active, x.IsAnonymized })
                .SingleOrDefaultAsync(ct)
            ?? throw new NotFoundException();
        if (patient.IsAnonymized || !patient.Active)
            throw new ConflictException("O paciente tem de estar ativo para ajustar um pack de sessões.");
        var pack =
            await db.PatientSessionPacks.SingleOrDefaultAsync(
                x => x.ClinicId == context.ClinicId && x.Id == packId,
                ct
            ) ?? throw new NotFoundException();
        if (pack.VoidedAtUtc is not null)
            throw new ConflictException("Este pack foi anulado e já não pode ser ajustado.");
        if (pack.Version != request.Version)
            throw new StaleVersionException();
        pack.Adjust(request.Delta);
        var now = clock.GetUtcNow();
        db.SessionPackLedgerEntries.Add(
            SessionPackLedgerEntry.Adjust(
                context.ClinicId,
                pack.Id,
                pack.PatientId,
                request.Delta,
                pack.RemainingSessions,
                reason,
                context.ActorId,
                now
            )
        );
        Audit(context, "SessionPack.Adjusted", pack.Id);
        await Save(ct);
        await transaction.CommitAsync(ct);
        var serviceNames = await ServiceNamesAsync(
            context.ClinicId,
            pack.ServiceId is { } service ? [service] : [],
            ct
        );
        var entries = await db
            .SessionPackLedgerEntries.AsNoTracking()
            .Where(x => x.ClinicId == context.ClinicId && x.PackId == pack.Id)
            .OrderByDescending(x => x.OccurredAtUtc)
            .ThenByDescending(x => x.Id)
            .ToListAsync(ct);
        return PackView(pack, entries, serviceNames, now);
    }

    public async Task<SettleWithPackResponse> SettleAppointmentWithPackAsync(
        ClinicContext context,
        Guid appointmentId,
        Guid? packId,
        string? idempotencyKey,
        CancellationToken ct
    )
    {
        var key = Rules.Text(
            idempotencyKey,
            SessionPackLedgerEntry.MaxIdempotencyKeyLength,
            "Idempotency-Key"
        );
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var replay = await ReplayAsync(context.ClinicId, key, appointmentId, ct);
        if (replay is not null)
        {
            await transaction.CommitAsync(ct);
            return replay;
        }

        var now = clock.GetUtcNow();
        var appointment =
            await db
                .Appointments.AsNoTracking()
                .Where(x => x.ClinicId == context.ClinicId && x.Id == appointmentId)
                .Select(x => new
                {
                    x.PatientId,
                    x.ServiceId,
                    x.ExpectedPrice,
                    x.Status,
                    x.PendingApproval,
                })
                .SingleOrDefaultAsync(ct)
            ?? throw new NotFoundException();
        if (
            appointment.PendingApproval
            || appointment.Status == AppointmentStatus.Cancelled
            || appointment.ExpectedPrice <= 0
        )
            throw new ConflictException(SettledConflict);

        // Same atomic compare-and-set as cash movements and settle-free: only one settlement wins.
        var claimed = await db
            .Appointments.Where(x =>
                x.ClinicId == context.ClinicId
                && x.Id == appointmentId
                && !x.PaymentRecorded
                && !x.PendingApproval
                && x.Status != AppointmentStatus.Cancelled
                && x.ExpectedPrice > 0
            )
            .ExecuteUpdateAsync(
                set =>
                    set.SetProperty(x => x.PaymentRecorded, true)
                        .SetProperty(x => x.Version, x => x.Version + 1),
                ct
            );
        if (claimed != 1)
        {
            // A concurrent request with the same key may have won the claim and committed while
            // this one waited on the row lock: replay its stored result instead of a bare 409.
            var winner = await FindConsumeByKeyAsync(context.ClinicId, key, ct);
            if (winner is not null)
            {
                if (winner.AppointmentId != appointmentId)
                    throw new ConflictException("Idempotency-Key já usada noutra operação.");
                return await ReplayResponseAsync(
                    context.ClinicId,
                    appointmentId,
                    winner.PackId,
                    winner.BalanceAfter,
                    ct
                );
            }
            throw new ConflictException(SettledConflict);
        }

        var pack = await SelectPackAsync(
            context.ClinicId,
            appointment.PatientId,
            appointment.ServiceId,
            packId,
            now,
            ct
        );
        var consumed = await db
            .PatientSessionPacks.Where(x =>
                x.ClinicId == context.ClinicId
                && x.Id == pack.Id
                && x.RemainingSessions > 0
                && x.VoidedAtUtc == null
            )
            .ExecuteUpdateAsync(
                set =>
                    set.SetProperty(x => x.RemainingSessions, x => x.RemainingSessions - 1)
                        .SetProperty(x => x.ConsumedSessions, x => x.ConsumedSessions + 1)
                        .SetProperty(x => x.Version, x => x.Version + 1),
                ct
            );
        if (consumed != 1)
            throw new ConflictException("O pack já não tem sessões disponíveis. Atualize e tente novamente.");
        var after = await db
            .PatientSessionPacks.AsNoTracking()
            .Where(x => x.ClinicId == context.ClinicId && x.Id == pack.Id)
            .Select(x => new { x.RemainingSessions, x.ConsumedSessions })
            .SingleAsync(ct);

        db.SessionPackLedgerEntries.Add(
            SessionPackLedgerEntry.Consume(
                context.ClinicId,
                pack.Id,
                appointment.PatientId,
                appointmentId,
                key,
                after.RemainingSessions,
                context.ActorId,
                now
            )
        );
        db.AuditEntries.Add(
            new AuditEntry(context.ClinicId, context.ActorId, "SessionPack.Consumed", pack.Id, now)
        );
        try
        {
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
        }
        catch (DbUpdateException ex) when (IsUniqueViolation(ex))
        {
            await transaction.RollbackAsync(ct);
            db.ChangeTracker.Clear();
            var winner = await FindConsumeByKeyAsync(context.ClinicId, key, ct);
            if (winner is not null)
            {
                if (winner.AppointmentId != appointmentId)
                    throw new ConflictException("Idempotency-Key já usada noutra operação.");
                return await ReplayResponseAsync(
                    context.ClinicId,
                    appointmentId,
                    winner.PackId,
                    winner.BalanceAfter,
                    ct
                );
            }
            throw new ConflictException("Esta consulta já foi liquidada com pack.");
        }
        return new SettleWithPackResponse(
            appointmentId,
            pack.Id,
            pack.Name,
            after.RemainingSessions,
            pack.GrantedSessions,
            after.ConsumedSessions
        );
    }

    private async Task<PatientSessionPack> SelectPackAsync(
        Guid clinic,
        Guid patientId,
        Guid serviceId,
        Guid? packId,
        DateTimeOffset now,
        CancellationToken ct
    )
    {
        if (packId is { } requested)
        {
            var candidate =
                await db
                    .PatientSessionPacks.AsNoTracking()
                    .SingleOrDefaultAsync(x => x.ClinicId == clinic && x.Id == requested, ct)
                ?? throw new NotFoundException();
            if (candidate.PatientId != patientId)
                throw new NotFoundException();
            if (!Eligible(candidate, serviceId, now))
                throw new ConflictException("O pack indicado não está disponível para esta consulta.");
            return candidate;
        }
        return await db
                .PatientSessionPacks.AsNoTracking()
                .Where(x =>
                    x.ClinicId == clinic
                    && x.PatientId == patientId
                    && x.VoidedAtUtc == null
                    && x.RemainingSessions > 0
                    && (x.ExpiresAtUtc == null || x.ExpiresAtUtc > now)
                    && (x.ServiceId == null || x.ServiceId == serviceId)
                )
                // FEFO: earliest expiry first, packs without expiry last; ties by purchase order.
                .OrderBy(x => x.ExpiresAtUtc == null)
                .ThenBy(x => x.ExpiresAtUtc)
                .ThenBy(x => x.PurchasedAtUtc)
                .ThenBy(x => x.Id)
                .FirstOrDefaultAsync(ct)
            ?? throw new ConflictException("O paciente não tem packs de sessões disponíveis.");
    }

    private static bool Eligible(PatientSessionPack pack, Guid serviceId, DateTimeOffset now) =>
        pack.VoidedAtUtc == null
        && pack.RemainingSessions > 0
        && (pack.ExpiresAtUtc == null || pack.ExpiresAtUtc > now)
        && (pack.ServiceId == null || pack.ServiceId == serviceId);

    private async Task<SettleWithPackResponse?> ReplayAsync(
        Guid clinic,
        string key,
        Guid appointmentId,
        CancellationToken ct
    )
    {
        var entry = await db
            .SessionPackLedgerEntries.AsNoTracking()
            .Where(x => x.ClinicId == clinic && x.IdempotencyKey == key)
            .Select(x => new
            {
                x.Kind,
                x.AppointmentId,
                x.PackId,
                x.BalanceAfter,
            })
            .SingleOrDefaultAsync(ct);
        if (entry is null)
            return null;
        if (entry.Kind != SessionPackLedgerKind.Consume || entry.AppointmentId != appointmentId)
            throw new ConflictException("Idempotency-Key já usada noutra operação.");
        return await ReplayResponseAsync(clinic, appointmentId, entry.PackId, entry.BalanceAfter, ct);
    }

    private async Task<LedgerConsume?> FindConsumeByKeyAsync(Guid clinic, string key, CancellationToken ct) =>
        await db
            .SessionPackLedgerEntries.AsNoTracking()
            .Where(x => x.ClinicId == clinic && x.IdempotencyKey == key)
            .Select(x => new LedgerConsume(x.AppointmentId, x.PackId, x.BalanceAfter))
            .SingleOrDefaultAsync(ct);

    private async Task<SettleWithPackResponse> ReplayResponseAsync(
        Guid clinic,
        Guid appointmentId,
        Guid packId,
        int balanceAfter,
        CancellationToken ct
    )
    {
        var pack = await db
            .PatientSessionPacks.AsNoTracking()
            .Where(x => x.ClinicId == clinic && x.Id == packId)
            .Select(x => new
            {
                x.Name,
                x.GrantedSessions,
                x.ConsumedSessions,
            })
            .SingleAsync(ct);
        return new SettleWithPackResponse(
            appointmentId,
            packId,
            pack.Name,
            balanceAfter,
            pack.GrantedSessions,
            pack.ConsumedSessions
        );
    }

    private sealed record LedgerConsume(Guid? AppointmentId, Guid PackId, int BalanceAfter);

    private async Task EnsureServiceAsync(Guid clinic, Guid? serviceId, CancellationToken ct)
    {
        if (serviceId is { } id && !await db.Services.AnyAsync(x => x.ClinicId == clinic && x.Id == id, ct))
            throw new NotFoundException();
    }

    private async Task<Dictionary<Guid, string>> ServiceNamesAsync(
        Guid clinic,
        IReadOnlyCollection<Guid> serviceIds,
        CancellationToken ct
    ) =>
        serviceIds.Count == 0
            ? []
            : await db
                .Services.AsNoTracking()
                .Where(x => x.ClinicId == clinic && serviceIds.Contains(x.Id))
                .ToDictionaryAsync(x => x.Id, x => x.Name, ct);

    private async Task<TemplateNames> NamesAsync(
        Guid clinic,
        IReadOnlyCollection<SessionPackTemplate> templates,
        CancellationToken ct
    )
    {
        var articleIds = templates.Select(x => x.ArticleId).Distinct().ToList();
        var serviceIds = templates
            .Where(x => x.ServiceId.HasValue)
            .Select(x => x.ServiceId!.Value)
            .Distinct()
            .ToList();
        return new(
            await db
                .Articles.AsNoTracking()
                .Where(x => x.ClinicId == clinic && articleIds.Contains(x.Id))
                .ToDictionaryAsync(x => x.Id, x => x.Name, ct),
            await ServiceNamesAsync(clinic, serviceIds, ct)
        );
    }

    private sealed record TemplateNames(Dictionary<Guid, string> Articles, Dictionary<Guid, string> Services);

    private static SessionPackTemplateView View(SessionPackTemplate template, TemplateNames names) =>
        new(
            template.Id,
            template.ArticleId,
            names.Articles.GetValueOrDefault(template.ArticleId) ?? "",
            template.ServiceId,
            template.ServiceId is { } service ? names.Services.GetValueOrDefault(service) : null,
            template.SessionCount,
            template.ValidityDays,
            template.Active,
            template.Version
        );

    private static PatientSessionPackView PackView(
        PatientSessionPack pack,
        IReadOnlyList<SessionPackLedgerEntry> entries,
        IReadOnlyDictionary<Guid, string> serviceNames,
        DateTimeOffset now
    )
    {
        var status =
            pack.VoidedAtUtc is not null ? "Voided"
            : pack.ExpiresAtUtc is { } expires && expires <= now ? "Expired"
            : pack.RemainingSessions == 0 ? "Exhausted"
            : "Active";
        return new PatientSessionPackView(
            pack.Id,
            pack.Name,
            pack.TemplateId,
            pack.SaleId,
            pack.ServiceId,
            pack.ServiceId is { } service ? serviceNames.GetValueOrDefault(service) : null,
            pack.GrantedSessions,
            pack.ConsumedSessions,
            pack.RemainingSessions,
            status,
            pack.PurchasedAtUtc,
            pack.ExpiresAtUtc,
            pack.RemainingSessions is > 0 and <= 2,
            pack.Version,
            entries
                .Select(x => new SessionPackLedgerEntryView(
                    x.Id,
                    x.Kind,
                    x.Delta,
                    x.BalanceAfter,
                    x.AppointmentId,
                    x.Reason,
                    x.ActorId,
                    x.OccurredAtUtc
                ))
                .ToList()
        );
    }

    private async Task<Guid> OrganizationAsync(Guid clinic, CancellationToken ct) =>
        await db
            .ClinicOrganizations.Where(x => x.ClinicId == clinic)
            .Select(x => (Guid?)x.OrganizationId)
            .SingleOrDefaultAsync(ct)
        ?? throw new DomainException("O gabinete não tem organização operacional definida.");

    private void Audit(ClinicContext context, string action, Guid resource) =>
        db.AuditEntries.Add(new(context.ClinicId, context.ActorId, action, resource, clock.GetUtcNow()));

    private async Task Save(CancellationToken ct)
    {
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw new StaleVersionException();
        }
    }

    private static bool IsUniqueViolation(DbUpdateException ex) =>
        ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation };
}
