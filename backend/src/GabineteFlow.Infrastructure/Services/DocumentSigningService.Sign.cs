using GabineteFlow.Admin.Core.Persistence;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Application.Signing;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Domain.Exceptions;
using GabineteFlow.Infrastructure.Repositories;
using Microsoft.EntityFrameworkCore;

namespace GabineteFlow.Infrastructure.Services;

public sealed partial class DocumentSigningService
{
    // ---------------------------------------------------------------- signing (tablet)

    public async Task<(SigningReceipt Receipt, bool Created)> SignAsync(
        SigningSessionClaims session,
        SignDocumentRequest request,
        CancellationToken ct
    )
    {
        // Everything the client sends is validated before any lock or write.
        var input = ValidateSignInput(request);
        var head = await SessionRequestAsync(session, ct, tracked: false);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await AvailabilityRepository.LockPatientAsync(db, head.ClinicId, head.PatientId, ct);
        var row = await db
            .SigningRequests.Where(x => x.ClinicId == session.ClinicId && x.Id == session.RequestId)
            .ForUpdate()
            .SingleAsync(ct);
        EnsureSession(row, session);
        if (row.Status == SigningRequestStatus.Signed)
        {
            // A replay is still a session call: module and patient are revalidated like every other read.
            await EnsurePatientAndModuleAsync(row, ct);
            return await RepeatSignAsync(row, input.Submission, ct);
        }
        var now = clock.GetUtcNow();
        await EnsureOpenAsync(row, now, transaction, ct);
        await EnsurePatientAndModuleAsync(row, ct);
        await EnsureWitnessActiveAsync(row, ct);
        var template = await TemplateAsync(row, ct);
        var (text, hash, version) = await RenderAsync(row, input.Choices, ct, template);
        if (hash != input.Expected || (request.RendererVersion is { } requested && requested != version))
            throw new ConflictException(
                "O documento mudou desde que foi apresentado. Reveja-o e assine de novo.",
                "DocumentChanged"
            );
        // The patient lock serializes signs, so max+1 is a gapless per-patient proof order.
        var proofSequence =
            (
                await db
                    .SignedDocuments.Where(x =>
                        x.OrganizationId == row.OrganizationId && x.PatientId == row.PatientId
                    )
                    .Select(x => (long?)x.ProofSequence)
                    .MaxAsync(ct)
            ) ?? 0;
        var document = new SignedDocument(
            row.ClinicId,
            row.OrganizationId,
            row.Id,
            row.PatientId,
            template,
            text,
            hash,
            SigningDocumentRenderer.OptionsJson(input.Choices),
            input.SignerName,
            input.StrokesJson,
            input.StrokeCount,
            input.PointCount,
            input.Submission,
            now,
            proofSequence + 1,
            row.WitnessStaffMemberId,
            row.WitnessUserId
        );
        db.SignedDocuments.Add(document);
        row.MarkSigned(document.Id, now);
        await RecordSignatureAsync(row, document, input.Choices, now, ct);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return (new(document.Id, hash, document.SignedAtUtc), true);
    }

    /// <summary>The validated submission, hashed once so the idempotent replay compares like with like.</summary>
    private sealed record SignInput(
        SigningChoices Choices,
        string SignerName,
        string StrokesJson,
        int StrokeCount,
        int PointCount,
        string Submission,
        string Expected
    );

    private SignInput ValidateSignInput(SignDocumentRequest request)
    {
        var choices = SigningDocumentRenderer.RequireChoices(request.Options);
        var signerName = SigningDocumentRenderer.SignerName(request.SignerName);
        var (strokeCount, pointCount) = SignatureStrokes.Validate(request.Strokes);
        var expected = request.ExpectedRenderedSha256?.Trim().ToLowerInvariant();
        if (expected is not { Length: 64 } || !expected.All(Uri.IsHexDigit))
            throw new DomainException("Falta a confirmação do documento apresentado.");
        var submission = SigningDocumentRenderer.SubmissionSha256(
            expected,
            choices,
            signerName,
            request.Strokes!
        );
        return new(
            choices,
            signerName,
            SignatureStrokes.ToJson(request.Strokes!),
            strokeCount,
            pointCount,
            submission,
            expected
        );
    }

    /// <summary>An identical resubmission replays the stored receipt; anything else on a signed request is a
    /// conflict, never a second proof.</summary>
    private async Task<(SigningReceipt Receipt, bool Created)> RepeatSignAsync(
        SigningRequest row,
        string submission,
        CancellationToken ct
    )
    {
        var signed = await db
            .SignedDocuments.AsNoTracking()
            .Where(x => x.ClinicId == row.ClinicId && x.Id == row.SignedDocumentId)
            .Select(x => new
            {
                x.Id,
                x.DocumentSha256,
                x.SignedAtUtc,
                x.SubmissionSha256,
            })
            .SingleAsync(ct);
        if (signed.SubmissionSha256 != submission)
            throw new ConflictException("Este documento já foi assinado.", "SigningRequestClosed");
        return (new(signed.Id, signed.DocumentSha256, signed.SignedAtUtc), false);
    }

    private async Task EnsureWitnessActiveAsync(SigningRequest row, CancellationToken ct)
    {
        var witness = await db
            .StaffMembers.AsNoTracking()
            .Where(x => x.OrganizationId == row.OrganizationId && x.Id == row.WitnessStaffMemberId)
            .Select(x => new { x.Active, x.UserId })
            .SingleOrDefaultAsync(ct);
        if (witness is null || !witness.Active)
            throw new ConflictException("A testemunha já não está ativa.", "WitnessInactive");
        // Same revalidation as ResolveWitnessAsync: access to this workspace may have been revoked
        // after the request was created.
        var witnessAccess = await access.ResolveContextAsync(witness.UserId, row.ClinicId, ct);
        if (
            witnessAccess.Status != EstablishmentAccessStatus.Authorized
            || witnessAccess.Context?.EstablishmentId != row.ClinicId
        )
            throw new ConflictException("A testemunha já não está ativa.", "WitnessInactive");
    }

    private async Task RecordSignatureAsync(
        SigningRequest row,
        SignedDocument document,
        SigningChoices choices,
        DateTimeOffset now,
        CancellationToken ct
    )
    {
        // The client signed: consent changes are attributed to the patient, never to the operator.
        var actor = $"patient:{row.PatientId:N}";
        db.AuditEntries.Add(new(row.ClinicId, actor, "SignedDocument.Signed", document.Id, now));
        await preferences.ApplyPromotionalConsentAsync(
            row.ClinicId,
            actor,
            row.OrganizationId,
            row.PatientId,
            choices.PromotionalSms,
            choices.PromotionalEmail,
            ct
        );
    }
}
