using System.Text.Json;
using GabineteFlow.Domain.Commercial;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Domain.Enums;
using GabineteFlow.Domain.Exceptions;
using GabineteFlow.Persistence.Postgres;
using Microsoft.EntityFrameworkCore;

namespace GabineteFlow.Invoicing;

public sealed class FiscalPlanner(
    IInvoicingDatabase database,
    IInvoicingLicensing modules,
    InvoicingWakeup wakeup
) : IFiscalPlanner
{
    private DbContext Db => database.Context;

    public void SignalCommitted()
    {
        wakeup.Signal();
    }

    internal static FiscalChannel ChannelFor(bool source, decimal total, bool pack, bool ready, bool xd)
    {
        return !source || total <= 0 ? FiscalChannel.SemDocumento
            : pack ? FiscalChannel.Externo
            : ready ? FiscalChannel.Moloni
            : xd ? FiscalChannel.Xd
            : FiscalChannel.Externo;
    }

    public async Task PlanSaleAsync(
        Guid organization,
        Sale sale,
        CashMovement movement,
        bool pack,
        DateOnly localDay,
        string timeZone,
        CancellationToken ct
    )
    {
        var settings = pack || sale.Total <= 0 ? null : await GetReadyAsync(organization, ct);
        var channel = ChannelFor(
            true,
            sale.Total,
            pack,
            settings is not null,
            !pack && sale.Total > 0 && settings is null && await XdLicensedAsync(organization, ct)
        );
        movement.AssignFiscalChannel(channel);
        if (settings is null)
        {
            return;
        }

        var lines = sale
            .Lines.Select(x => new FiscalPayloadLine(
                "Artigo",
                x.Quantity,
                decimal.Round(x.UnitPrice / (1 + x.TaxRate / 100), 6),
                x.TaxRate,
                null,
                x.LineTotal
            ))
            .ToArray();
        AddIssue(
            settings,
            sale.ClinicId,
            FiscalSource.Sale,
            sale.Id,
            localDay,
            localDay,
            timeZone,
            sale.Method,
            sale.Total,
            lines,
            sale.CreatedAt,
            sale.CreatedBy
        );
    }

    public async Task PlanCashAsync(
        Guid organization,
        CashMovement movement,
        DateOnly paidOn,
        DateOnly? appointmentDay,
        string timeZone,
        CancellationToken ct
    )
    {
        if (movement.Type != CashMovementType.Income)
        {
            return;
        }

        var settings = await GetReadyAsync(organization, ct);
        if (appointmentDay is null)
        {
            if (settings is not null && movement.PatientId is not null)
            {
                throw new DomainException("Registe este recebimento na consulta ou no ponto de venda.");
            }

            return;
        }

        movement.AssignFiscalChannel(
            ChannelFor(
                true,
                movement.Amount,
                false,
                settings is not null,
                settings is null && await XdLicensedAsync(organization, ct)
            )
        );
        if (settings is null)
        {
            return;
        }

        // Service fiscal classification is supplied in F2. The simulator accepts this neutral line.
        AddIssue(
            settings,
            movement.ClinicId,
            FiscalSource.CashMovement,
            movement.Id,
            appointmentDay.Value,
            paidOn,
            timeZone,
            movement.Method,
            movement.Amount,
            [new FiscalPayloadLine("Consulta", 1, movement.Amount, null, null, movement.Amount)],
            movement.CreatedAt,
            movement.CreatedBy
        );
    }

    // The channel is informational without app invoicing; a licence lookup failure must not fail the sale.
    private async Task<bool> XdLicensedAsync(Guid organization, CancellationToken ct)
    {
        try
        {
            return await modules.HasModuleAsync(organization, ModuleCatalog.XdSync, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return false;
        }
    }

    private async Task<InvoicingSettings?> GetReadyAsync(Guid organization, CancellationToken ct)
    {
        var settings = await Db.Set<InvoicingSettings>()
            .AsNoTracking()
            .SingleOrDefaultAsync(x => x.OrganizationId == organization, ct);
        return
            settings is { Ready: true }
            && await modules.HasModuleAsync(organization, ModuleCatalog.Invoicing, ct)
            ? settings
            : null;
    }

    private void AddIssue(
        InvoicingSettings settings,
        Guid clinic,
        FiscalSource source,
        Guid sourceId,
        DateOnly factDate,
        DateOnly paymentDate,
        string timeZone,
        PaymentMethod method,
        decimal total,
        FiscalPayloadLine[] lines,
        DateTimeOffset now,
        string actor
    )
    {
        var payload = new FiscalPayload(FiscalDocumentType.InvoiceReceipt, total, method, lines);
        var document = new FiscalDocument
        {
            OrganizationId = settings.OrganizationId,
            ClinicId = clinic,
            SourceType = source,
            SourceId = sourceId,
            ConnectionId = settings.ConnectionId,
            ProviderCompanyId = settings.ProviderCompanyId,
            DocumentSetId = settings.DocumentSetId,
            DocumentType = payload.Type,
            FactDate = factDate,
            PaymentDate = paymentDate,
            TimeZone = timeZone,
            Total = total,
            NextRunAt = now,
            PayloadJson = JsonSerializer.Serialize(payload),
            PayloadHash = FiscalDocument.Hash(payload),
        };
        AddDocument(Db, document, payload, now, actor);
    }

    public async Task RequestSaleVoidAsync(
        Guid organization,
        Guid clinic,
        Guid sale,
        DateTimeOffset now,
        string actor,
        CancellationToken ct
    )
    {
        var document = await Db.Set<FiscalDocument>()
            .Where(x =>
                x.OrganizationId == organization
                && x.ClinicId == clinic
                && x.SourceType == FiscalSource.Sale
                && x.SourceId == sale
                && x.Action == FiscalAction.Issue
            )
            .OrderByDescending(x => x.Revision)
            .ForUpdate()
            .FirstOrDefaultAsync(ct);
        if (document is null)
        {
            return;
        }

        var state = document.RequestVoid();
        if (state == FiscalState.Cancelled)
        {
            document.LeaseUntil = null;
        }

        if (state == FiscalState.Drafted)
        {
            document.NextRunAt = now;
        }

        // A live lease remains fenced even when a void records its request during a provider call.
        Transition(Db, document, state, "VoidRequested", now, actor);
        if (state == FiscalState.Issued)
        {
            var originalLines = await Db.Set<FiscalDocumentLine>()
                .AsNoTracking()
                .Where(x => x.FiscalDocumentId == document.Id)
                .OrderBy(x => x.Position)
                .ToListAsync(ct);
            AddCredit(Db, document, originalLines, now, actor);
        }
    }

    internal static FiscalPayload BuildCreditPayload(
        FiscalDocument original,
        IReadOnlyList<FiscalDocumentLine> originalLines
    )
    {
        if (original.ProviderDocumentId is not long relatedDocumentId || relatedDocumentId <= 0)
        {
            throw new InvalidOperationException(
                "Cannot plan a credit note without the original provider document id."
            );
        }

        var originalPayload = original.Payload;
        if (originalPayload.Lines.Length == 0 || originalLines.Count != originalPayload.Lines.Length)
        {
            throw new InvalidOperationException(
                "The saved fiscal lines do not match the original fiscal payload."
            );
        }

        var seenProductIds = new HashSet<long>();
        var creditLines = new FiscalPayloadLine[originalPayload.Lines.Length];
        for (var i = 0; i < originalPayload.Lines.Length; i++)
        {
            var stored = originalLines[i];
            var sourceLine = originalPayload.Lines[i];
            if (
                stored.Position != i + 1
                || stored.ProviderDocumentProductId is not long relatedProductId
                || relatedProductId <= 0
                || !seenProductIds.Add(relatedProductId)
                || !FiscalDocument.MatchesLine(sourceLine, stored)
            )
            {
                throw new InvalidOperationException(
                    "The original fiscal lines do not carry valid, unique provider product ids."
                );
            }

            creditLines[i] = sourceLine with { RelatedProviderDocumentProductId = relatedProductId };
        }

        return originalPayload with
        {
            Type = FiscalDocumentType.CreditNote,
            PaymentMethod = null,
            RelatedProviderDocumentId = relatedDocumentId,
            Lines = creditLines,
        };
    }

    internal static void AddCredit(
        DbContext db,
        FiscalDocument original,
        IReadOnlyList<FiscalDocumentLine> originalLines,
        DateTimeOffset now,
        string actor
    )
    {
        var payload = BuildCreditPayload(original, originalLines);
        var credit = new FiscalDocument
        {
            OrganizationId = original.OrganizationId,
            ClinicId = original.ClinicId,
            SourceType = original.SourceType,
            SourceId = original.SourceId,
            Action = FiscalAction.Credit,
            RelatedDocumentId = original.Id,
            Revision = original.Revision,
            ConnectionId = original.ConnectionId,
            ProviderCompanyId = original.ProviderCompanyId,
            DocumentSetId = original.DocumentSetId,
            DocumentType = payload.Type,
            FactDate = original.LocalDate(now),
            PaymentDate = original.LocalDate(now),
            TimeZone = original.TimeZone,
            Total = original.Total,
            NextRunAt = now,
            PayloadJson = JsonSerializer.Serialize(payload),
            PayloadHash = FiscalDocument.Hash(payload),
        };
        AddDocument(db, credit, payload, now, actor);
    }

    private static void AddDocument(
        DbContext db,
        FiscalDocument document,
        FiscalPayload payload,
        DateTimeOffset now,
        string actor
    )
    {
        db.Add(document);
        db.AddRange(
            payload.Lines.Select(
                (x, i) =>
                    new FiscalDocumentLine
                    {
                        FiscalDocumentId = document.Id,
                        Position = i + 1,
                        Designation = x.Designation,
                        Quantity = x.Quantity,
                        NetPrice = x.NetPrice,
                        TaxRate = x.TaxRate,
                        ExemptionReason = x.ExemptionReason,
                        Total = x.Total,
                    }
            )
        );
        db.Add(
            new FiscalDocumentEvent
            {
                FiscalDocumentId = document.Id,
                State = document.State,
                Code = "Planned",
                Actor = actor,
                OccurredAt = now,
            }
        );
    }

    internal static void Transition(
        DbContext db,
        FiscalDocument document,
        FiscalState state,
        string code,
        DateTimeOffset now,
        string actor = "Invoicing",
        string? reason = null
    )
    {
        db.Add(
            new FiscalDocumentEvent
            {
                FiscalDocumentId = document.Id,
                PreviousState = document.State,
                State = state,
                Code = code,
                Actor = actor,
                OccurredAt = now,
                Reason = reason,
            }
        );
        document.Version++;
        document.State = state;
    }
}
