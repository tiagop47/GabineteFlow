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
    ) => Assert.Equal(expected, FiscalPlanner.ChannelFor(source, total, pack, ready, xd));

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
            [new("Artigo", 1, 10m, 0m, "M07", 10m)]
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
            new(2031, 5, 1)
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
            new(2031, 5, 1),
            default
        );
        Assert.Equal(FiscalProviderOutcome.Unknown, result.Outcome);
        Assert.Equal(ProviderDocumentStatus.Draft, Assert.Single(provider.Documents).Status);
    }
}
