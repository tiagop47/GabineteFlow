using System.Security.Cryptography;
using System.Text;
using GabineteFlow.Domain.Enums;
using GabineteFlow.Invoicing;

namespace Application.Tests.Unitarios;

public sealed class InvoicingRulesTests
{
    [Theory]
    [InlineData(true, 10, false, true, true, FiscalChannel.Moloni)]
    [InlineData(true, 10, false, false, true, FiscalChannel.Xd)]
    [InlineData(true, 10, false, false, false, FiscalChannel.Externo)]
    [InlineData(true, 10, true, true, true, FiscalChannel.Externo)]
    [InlineData(true, 0, false, true, true, FiscalChannel.SemDocumento)]
    [InlineData(false, 10, false, true, true, FiscalChannel.SemDocumento)]
    public void Planning_only_routes_eligible_income_into_the_module(
        bool source,
        int total,
        bool pack,
        bool ready,
        bool xd,
        FiscalChannel expected
    )
    {
        Assert.Equal(expected, FiscalPlanner.ChannelFor(source, total, pack, ready, xd));
    }

    [Theory]
    [InlineData(FiscalState.Pending, FiscalState.Cancelled)]
    [InlineData(FiscalState.Blocked, FiscalState.Cancelled)]
    [InlineData(FiscalState.Failed, FiscalState.Cancelled)]
    [InlineData(FiscalState.Drafting, FiscalState.Drafting)]
    [InlineData(FiscalState.DraftUnknown, FiscalState.DraftUnknown)]
    [InlineData(FiscalState.Drafted, FiscalState.Drafted)]
    [InlineData(FiscalState.Closing, FiscalState.Closing)]
    [InlineData(FiscalState.CloseUnknown, FiscalState.CloseUnknown)]
    [InlineData(FiscalState.Review, FiscalState.Review)]
    [InlineData(FiscalState.Issued, FiscalState.Issued)]
    public void Void_table_preserves_drafts_and_uncertain_closes_until_they_are_resolved(
        FiscalState original,
        FiscalState expected
    )
    {
        var document = new FiscalDocument { State = original };
        Assert.Equal(expected, document.RequestVoid());
        Assert.True(document.VoidRequested);
    }

    [Fact]
    public void Verification_rejects_changes_to_reference_scope_and_fiscal_content()
    {
        var payload = new FiscalPayload(
            FiscalDocumentType.InvoiceReceipt,
            10m,
            PaymentMethod.Card,
            [new FiscalPayloadLine("Artigo", 1, 10m, 0m, "M07", 10m)]
        );
        var document = new FiscalDocument
        {
            ConnectionId = Guid.NewGuid(),
            ProviderCompanyId = 1,
            DocumentSetId = 2,
            PayloadJson = System.Text.Json.JsonSerializer.Serialize(payload),
            PayloadHash = FiscalDocument.Hash(payload),
        };
        var provider = new ProviderDocument(
            42,
            document.Scope,
            "GF-synthetic",
            payload,
            ProviderDocumentStatus.Draft,
            new DateOnly(2031, 5, 1)
        );
        Assert.True(document.Matches(provider, provider.Reference));
        Assert.False(document.Matches(provider with { Reference = "GF-different" }, provider.Reference));
        Assert.False(
            document.Matches(
                provider with
                {
                    Scope = document.Scope with { DocumentSetId = 4 },
                },
                provider.Reference
            )
        );
        Assert.False(
            document.Matches(
                provider with
                {
                    Payload = payload with { PaymentMethod = PaymentMethod.Cash },
                },
                provider.Reference
            )
        );
        Assert.False(
            document.Matches(
                provider with
                {
                    Payload = payload with { Lines = [payload.Lines[0] with { Total = 9.99m }] },
                },
                provider.Reference
            )
        );
    }

    [Fact]
    public void Payload_stored_before_the_credit_note_line_field_still_matches_its_hash()
    {
        // Serialized before FiscalPayloadLine gained RelatedProviderDocumentProductId.
        const string preUpgradeJson =
            "{\"Type\":0,\"Total\":10,\"PaymentMethod\":2,\"Lines\":[{\"Designation\":\"Artigo\",\"Quantity\":1,\"NetPrice\":10,\"TaxRate\":0,\"ExemptionReason\":\"M07\",\"Total\":10}],\"RelatedProviderDocumentId\":null}";
        var document = new FiscalDocument
        {
            ConnectionId = Guid.NewGuid(),
            ProviderCompanyId = 1,
            DocumentSetId = 2,
            DocumentType = FiscalDocumentType.InvoiceReceipt,
            PayloadJson = preUpgradeJson,
            PayloadHash = "743FBBBA33CC7BE02302DB66F5EA24DCE13F85A6969646CD928E6A083857D21C",
        };
        var remote = new ProviderDocument(
            42,
            document.Scope,
            "GF-synthetic",
            document.Payload,
            ProviderDocumentStatus.Draft,
            new DateOnly(2031, 5, 1)
        );
        Assert.True(document.Matches(remote, remote.Reference));
    }

    [Fact]
    public void Payload_stored_with_a_null_credit_note_line_field_still_matches_its_hash()
    {
        // Shape written between the credit note line field (c7419af7) and 12/12/2026: the null was serialized.
        const string nullFieldJson =
            "{\"Type\":0,\"Total\":10,\"PaymentMethod\":2,\"Lines\":[{\"Designation\":\"Artigo\",\"Quantity\":1,\"NetPrice\":10,\"TaxRate\":0,\"ExemptionReason\":\"M07\",\"Total\":10,\"RelatedProviderDocumentProductId\":null}],\"RelatedProviderDocumentId\":null}";
        var document = new FiscalDocument
        {
            ConnectionId = Guid.NewGuid(),
            ProviderCompanyId = 1,
            DocumentSetId = 2,
            DocumentType = FiscalDocumentType.InvoiceReceipt,
            PayloadJson = nullFieldJson,
            PayloadHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(nullFieldJson))),
        };
        var remote = new ProviderDocument(
            42,
            document.Scope,
            "GF-synthetic",
            document.Payload,
            ProviderDocumentStatus.Draft,
            new DateOnly(2031, 5, 1)
        );
        Assert.True(document.Matches(remote, remote.Reference));
        var tampered = new FiscalDocument
        {
            ConnectionId = document.ConnectionId,
            ProviderCompanyId = 1,
            DocumentSetId = 2,
            DocumentType = FiscalDocumentType.InvoiceReceipt,
            PayloadJson = nullFieldJson,
            PayloadHash = new string('0', 64),
        };
        Assert.False(tampered.Matches(remote, remote.Reference));
    }

    [Fact]
    public void Corrupted_payload_without_lines_is_rejected_instead_of_failing_the_comparison()
    {
        const string nullLinesJson =
            "{\"Type\":0,\"Total\":10,\"PaymentMethod\":2,\"Lines\":null,\"RelatedProviderDocumentId\":null}";
        var document = new FiscalDocument
        {
            ConnectionId = Guid.NewGuid(),
            ProviderCompanyId = 1,
            DocumentSetId = 2,
            DocumentType = FiscalDocumentType.InvoiceReceipt,
            PayloadJson = nullLinesJson,
            PayloadHash = new string('0', 64),
        };
        var remote = new ProviderDocument(
            42,
            document.Scope,
            "GF-synthetic",
            new FiscalPayload(
                FiscalDocumentType.InvoiceReceipt,
                10m,
                PaymentMethod.Card,
                [new FiscalPayloadLine("Artigo", 1, 10m, 0m, "M07", 10m)]
            ),
            ProviderDocumentStatus.Draft,
            new DateOnly(2031, 5, 1)
        );
        Assert.False(document.Matches(remote, remote.Reference));
    }

    [Fact]
    public async Task Simulated_provider_can_lose_a_successful_response_after_the_effect()
    {
        var provider = new SimulatedFiscalDocumentProvider
        {
            After = (_, _) => Task.FromResult<FiscalProviderOutcome?>(FiscalProviderOutcome.Unknown),
        };
        var scope = new FiscalProviderScope(Guid.NewGuid(), 1, 2);
        var payload = new FiscalPayload(FiscalDocumentType.InvoiceReceipt, 10m, PaymentMethod.Card, []);
        var result = await provider.InsertDraftAsync(
            scope,
            "GF-synthetic",
            payload,
            new DateOnly(2031, 5, 1),
            default
        );
        Assert.Equal(FiscalProviderOutcome.Unknown, result.Outcome);
        Assert.Equal(ProviderDocumentStatus.Draft, Assert.Single(provider.Documents).Status);
    }

    [Fact]
    public void Credit_payload_copies_each_original_provider_product_id_and_rejects_missing_or_mismatched_lines()
    {
        var originalPayload = new FiscalPayload(
            FiscalDocumentType.InvoiceReceipt,
            30m,
            PaymentMethod.Card,
            [
                new FiscalPayloadLine("Consulta", 1, 10m, 0m, "M07", 10m),
                new FiscalPayloadLine("Tratamento", 1, 20m, 0m, "M07", 20m),
            ]
        );
        var original = new FiscalDocument
        {
            ProviderDocumentId = 500,
            DocumentType = FiscalDocumentType.InvoiceReceipt,
            PayloadJson = System.Text.Json.JsonSerializer.Serialize(originalPayload),
            PayloadHash = FiscalDocument.Hash(originalPayload),
        };
        var lines = new[]
        {
            new FiscalDocumentLine
            {
                FiscalDocumentId = original.Id,
                Position = 1,
                Designation = "Consulta",
                Quantity = 1,
                NetPrice = 10m,
                TaxRate = 0m,
                ExemptionReason = "M07",
                Total = 10m,
                ProviderDocumentProductId = 7001,
            },
            new FiscalDocumentLine
            {
                FiscalDocumentId = original.Id,
                Position = 2,
                Designation = "Tratamento",
                Quantity = 1,
                NetPrice = 20m,
                TaxRate = 0m,
                ExemptionReason = "M07",
                Total = 20m,
                ProviderDocumentProductId = 7002,
            },
        };

        var creditPayload = FiscalPlanner.BuildCreditPayload(original, lines);
        Assert.Equal(FiscalDocumentType.CreditNote, creditPayload.Type);
        Assert.Null(creditPayload.PaymentMethod);
        Assert.Equal(500, creditPayload.RelatedProviderDocumentId);
        Assert.Equal(
            [7001L, 7002L],
            creditPayload.Lines.Select(x => x.RelatedProviderDocumentProductId).ToArray()
        );

        var missingLineId = new[]
        {
            lines[0],
            new FiscalDocumentLine
            {
                FiscalDocumentId = original.Id,
                Position = 2,
                Designation = "Tratamento",
                Quantity = 1,
                NetPrice = 20m,
                TaxRate = 0m,
                ExemptionReason = "M07",
                Total = 20m,
                ProviderDocumentProductId = null,
            },
        };
        Assert.Throws<InvalidOperationException>(() =>
            FiscalPlanner.BuildCreditPayload(original, missingLineId)
        );
    }

    [Fact]
    public async Task Simulated_provider_requires_matching_related_line_ids_for_credit_note_draft_and_close()
    {
        var provider = new SimulatedFiscalDocumentProvider();
        var scope = new FiscalProviderScope(Guid.NewGuid(), 1, 2);
        var date = new DateOnly(2031, 5, 1);
        var originalPayload = new FiscalPayload(
            FiscalDocumentType.InvoiceReceipt,
            30m,
            PaymentMethod.Card,
            [
                new FiscalPayloadLine("Artigo A", 1, 10m, 0m, "M07", 10m),
                new FiscalPayloadLine("Artigo B", 1, 20m, 0m, "M07", 20m),
            ]
        );
        var draftId = (
            await provider.InsertDraftAsync(scope, "GF-orig", originalPayload, date, default)
        ).Value;
        Assert.Equal(
            FiscalProviderOutcome.Success,
            (await provider.CloseAsync(scope, draftId, originalPayload, date, default)).Outcome
        );
        var issued = (await provider.GetOneAsync(scope, draftId, default)).Value!;
        Assert.Equal(2, issued.ProductIds!.Count);

        var withoutLineIds = originalPayload with
        {
            Type = FiscalDocumentType.CreditNote,
            PaymentMethod = null,
            RelatedProviderDocumentId = issued.Id,
        };
        Assert.Equal(
            FiscalProviderOutcome.ValidationRejected,
            (await provider.InsertDraftAsync(scope, "GF-cn-missing", withoutLineIds, date, default)).Outcome
        );

        var swappedLineIds = withoutLineIds with
        {
            Lines =
            [
                originalPayload.Lines[0] with
                {
                    RelatedProviderDocumentProductId = issued.ProductIds[1],
                },
                originalPayload.Lines[1] with
                {
                    RelatedProviderDocumentProductId = issued.ProductIds[0],
                },
            ],
        };
        Assert.Equal(
            FiscalProviderOutcome.ValidationRejected,
            (await provider.InsertDraftAsync(scope, "GF-cn-swapped", swappedLineIds, date, default)).Outcome
        );

        var validCreditPayload = withoutLineIds with
        {
            Lines =
            [
                originalPayload.Lines[0] with
                {
                    RelatedProviderDocumentProductId = issued.ProductIds[0],
                },
                originalPayload.Lines[1] with
                {
                    RelatedProviderDocumentProductId = issued.ProductIds[1],
                },
            ],
        };
        var creditDoc = new FiscalDocument
        {
            ConnectionId = scope.ConnectionId,
            ProviderCompanyId = scope.CompanyId,
            DocumentSetId = scope.DocumentSetId,
            DocumentType = FiscalDocumentType.CreditNote,
            PayloadJson = System.Text.Json.JsonSerializer.Serialize(validCreditPayload),
            PayloadHash = FiscalDocument.Hash(validCreditPayload),
        };
        Assert.True(creditDoc.HasValidCreditPayload());

        var creditDraft = await provider.InsertDraftAsync(
            scope,
            "GF-cn-ok",
            validCreditPayload,
            date,
            default
        );
        Assert.Equal(FiscalProviderOutcome.Success, creditDraft.Outcome);
        var remoteDraft = (await provider.GetOneAsync(scope, creditDraft.Value, default)).Value!;
        Assert.True(creditDoc.Matches(remoteDraft, "GF-cn-ok"));
        Assert.False(creditDoc.Matches(remoteDraft with { Payload = swappedLineIds }, "GF-cn-ok"));
        Assert.Equal(
            FiscalProviderOutcome.Success,
            (await provider.CloseAsync(scope, creditDraft.Value, validCreditPayload, date, default)).Outcome
        );
    }
}
