using GabineteFlow.Application.Dtos;
using GabineteFlow.Application.Signing;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Domain.Exceptions;
using GabineteFlow.Infrastructure.Repositories;
using Microsoft.EntityFrameworkCore;

namespace GabineteFlow.Infrastructure.Services;

public sealed partial class DocumentSigningService
{
    // ---------------------------------------------------------------- proofs (leader)

    public async Task<SignedDocumentView> GetDocumentAsync(
        EstablishmentExecutionContext tenant,
        Guid id,
        CancellationToken ct
    )
    {
        RequireLeader(tenant);
        var document = await LoadDocumentAsync(tenant, id, ct);
        var revocations = await RevocationViews(tenant.EstablishmentId, [id], ct);
        await AuditReadAsync(tenant, "SignedDocument.Viewed", id, ct);
        var options = SigningDocumentRenderer.ParseChoices(document.OptionsJson);
        var scopes = revocations.Select(x => x.Scope).ToHashSet();
        return new(
            document.Id,
            document.ClinicId,
            document.PatientId,
            document.SigningRequestId,
            document.Kind,
            document.DocumentTitle,
            document.TemplateRevision,
            document.DocumentSha256,
            document.SignerName,
            options,
            document.SignedAtUtc,
            document.WitnessStaffMemberId,
            revocations,
            options.PromotionalSms == true
                && !scopes.Contains(DocumentRevocationScope.PromotionalSms)
                && !scopes.Contains(DocumentRevocationScope.PromotionalAll),
            options.PromotionalEmail == true
                && !scopes.Contains(DocumentRevocationScope.PromotionalEmail)
                && !scopes.Contains(DocumentRevocationScope.PromotionalAll)
        );
    }

    public async Task<SignedDocumentCopy> GetDocumentCopyAsync(
        EstablishmentExecutionContext tenant,
        Guid id,
        CancellationToken ct
    )
    {
        RequireLeader(tenant);
        var document = await LoadDocumentAsync(tenant, id, ct);
        await AuditReadAsync(tenant, "SignedDocument.CopyViewed", id, ct);
        return Copy(document, await ClinicNameAsync(document.ClinicId, ct));
    }

    public async Task<(DocumentRevocationView Revocation, bool Created)> RevokeAsync(
        EstablishmentExecutionContext tenant,
        Guid id,
        RevokeSignedDocument request,
        CancellationToken ct
    )
    {
        RequireLeader(tenant);
        var scope = request.Scope ?? throw new DomainException("Indique o âmbito da revogação.");
        var head =
            await db
                .SignedDocuments.Where(x => x.ClinicId == tenant.EstablishmentId && x.Id == id)
                .Select(x => new
                {
                    x.PatientId,
                    x.OrganizationId,
                    x.SignedAtUtc,
                    x.ProofSequence,
                    x.OptionsJson,
                })
                .SingleOrDefaultAsync(ct)
            ?? throw new NotFoundException();
        // A recorded revocation replays as-is: the stored event decides, so a repeat stays
        // successful even if the scope would not be granted today.
        var recorded = await db
            .DocumentRevocations.AsNoTracking()
            .Where(x => x.ClinicId == tenant.EstablishmentId && x.SignedDocumentId == id && x.Scope == scope)
            .SingleOrDefaultAsync(ct);
        if (recorded is not null)
            return (RevocationView(recorded), false);
        // A revocation can only reach the channels this proof actually granted.
        if (!ScopeGranted(SigningDocumentRenderer.ParseChoices(head.OptionsJson), scope))
            throw new DomainException("Este documento não concedeu o âmbito indicado.");
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await AvailabilityRepository.LockPatientAsync(db, tenant.EstablishmentId, head.PatientId, ct);
        var existing = await db
            .DocumentRevocations.AsNoTracking()
            .Where(x => x.ClinicId == tenant.EstablishmentId && x.SignedDocumentId == id && x.Scope == scope)
            .SingleOrDefaultAsync(ct);
        if (existing is not null)
            return (RevocationView(existing), false);
        var now = clock.GetUtcNow();
        var smsConsent = await ConsentAfterRevocationAsync(
            head.OrganizationId,
            head.PatientId,
            head.ProofSequence,
            scope,
            DocumentRevocationScope.PromotionalSms,
            ct
        );
        var emailConsent = await ConsentAfterRevocationAsync(
            head.OrganizationId,
            head.PatientId,
            head.ProofSequence,
            scope,
            DocumentRevocationScope.PromotionalEmail,
            ct
        );
        var revocation = new DocumentRevocation(
            tenant.EstablishmentId,
            head.OrganizationId,
            id,
            head.PatientId,
            scope,
            tenant.UserId,
            now
        );
        db.DocumentRevocations.Add(revocation);
        db.AuditEntries.Add(new(tenant.EstablishmentId, tenant.UserId, "SignedDocument.Revoked", id, now));
        // A channel only switches off when no newer, still-valid proof of the same patient grants it.
        await preferences.ApplyPromotionalConsentAsync(
            tenant.EstablishmentId,
            tenant.UserId,
            head.OrganizationId,
            head.PatientId,
            await KeepLaterConsentAsync(
                head.PatientId,
                head.SignedAtUtc,
                smsConsent,
                "PromotionalSmsConsent",
                ct
            ),
            await KeepLaterConsentAsync(
                head.PatientId,
                head.SignedAtUtc,
                emailConsent,
                "PromotionalEmailConsent",
                ct
            ),
            ct
        );
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return (RevocationView(revocation), true);
    }

    /// <summary>Null leaves the stored consent untouched; false withdraws it. A newer proof that still
    /// grants the channel keeps it on, so revoking an older document changes nothing for the patient.
    /// "Newer" is the per-patient proof sequence, never the timestamp: equal or skewed clocks cannot
    /// reorder the decision.</summary>
    private async Task<bool?> ConsentAfterRevocationAsync(
        Guid organizationId,
        Guid patientId,
        long proofSequence,
        DocumentRevocationScope revokedScope,
        DocumentRevocationScope channel,
        CancellationToken ct
    )
    {
        var covered = revokedScope == DocumentRevocationScope.PromotionalAll || revokedScope == channel;
        if (!covered)
            return null;
        return await NewerGrantingProofExistsAsync(organizationId, patientId, proofSequence, channel, ct)
            ? null
            : false;
    }

    /// <summary>A consent change audited after the revoked proof by another path — a staff edit through
    /// communication-preferences, for example — is newer evidence than the document: the stored value
    /// stays. Proof-driven writes share the patient actor and are already ordered by the proof
    /// sequence, so only foreign actors count here.</summary>
    private async Task<bool?> KeepLaterConsentAsync(
        Guid patientId,
        DateTimeOffset signedAtUtc,
        bool? consent,
        string channel,
        CancellationToken ct
    )
    {
        if (consent != false)
            return consent;
        var laterChange = await db.AuditEntries.AnyAsync(
            x =>
                x.ResourceId == patientId
                && x.At > signedAtUtc
                && x.ActorId != $"patient:{patientId:N}"
                && (x.Action == $"Patient.{channel}.Granted" || x.Action == $"Patient.{channel}.Revoked"),
            ct
        );
        return laterChange ? null : consent;
    }

    private async Task<bool> NewerGrantingProofExistsAsync(
        Guid organizationId,
        Guid patientId,
        long proofSequence,
        DocumentRevocationScope channel,
        CancellationToken ct
    )
    {
        var candidates = await db
            .SignedDocuments.AsNoTracking()
            .Where(x =>
                x.OrganizationId == organizationId
                && x.PatientId == patientId
                && x.ProofSequence > proofSequence
            )
            .Select(x => new { x.Id, x.OptionsJson })
            .ToListAsync(ct);
        var granting = candidates
            .Where(x => ChannelGranted(SigningDocumentRenderer.ParseChoices(x.OptionsJson), channel))
            .Select(x => x.Id)
            .ToList();
        if (granting.Count == 0)
            return false;
        var revoked = await db
            .DocumentRevocations.AsNoTracking()
            .Where(x =>
                x.OrganizationId == organizationId
                && granting.Contains(x.SignedDocumentId)
                && (x.Scope == channel || x.Scope == DocumentRevocationScope.PromotionalAll)
            )
            .Select(x => x.SignedDocumentId)
            .ToListAsync(ct);
        return granting.Except(revoked).Any();
    }

    private static bool ScopeGranted(SigningChoices choices, DocumentRevocationScope scope) =>
        scope == DocumentRevocationScope.PromotionalAll
            ? choices.PromotionalSms == true && choices.PromotionalEmail == true
            : ChannelGranted(choices, scope);

    private static bool ChannelGranted(SigningChoices choices, DocumentRevocationScope channel) =>
        channel == DocumentRevocationScope.PromotionalSms ? choices.PromotionalSms == true
        : channel == DocumentRevocationScope.PromotionalEmail ? choices.PromotionalEmail == true
        : choices.PromotionalSms == true && choices.PromotionalEmail == true;

    public async Task<IReadOnlyList<SignedDocumentExport>> ExportPatientAsync(
        Guid organizationId,
        Guid patientId,
        CancellationToken ct
    )
    {
        var documents = await db
            .SignedDocuments.AsNoTracking()
            .Where(x => x.OrganizationId == organizationId && x.PatientId == patientId)
            .OrderBy(x => x.SignedAtUtc)
            .ToListAsync(ct);
        if (documents.Count == 0)
            return [];
        var ids = documents.Select(x => x.Id).ToArray();
        var revocations = await db
            .DocumentRevocations.AsNoTracking()
            .Where(x => x.OrganizationId == organizationId && ids.Contains(x.SignedDocumentId))
            .OrderBy(x => x.RevokedAtUtc)
            .ToListAsync(ct);
        var clinicIds = documents.Select(x => x.ClinicId).Distinct().ToArray();
        var clinics = await db
            .Clinics.AsNoTracking()
            .Where(x => clinicIds.Contains(x.Id))
            .Select(x => new { x.Id, x.Name })
            .ToDictionaryAsync(x => x.Id, x => x.Name, ct);
        return documents
            .Select(x => new SignedDocumentExport(
                Copy(x, clinics.GetValueOrDefault(x.ClinicId, "")),
                revocations.Where(r => r.SignedDocumentId == x.Id).Select(RevocationView).ToList()
            ))
            .ToList();
    }

    private async Task<SignedDocument> LoadDocumentAsync(
        EstablishmentExecutionContext tenant,
        Guid id,
        CancellationToken ct
    ) =>
        await db
            .SignedDocuments.AsNoTracking()
            .Where(x => x.ClinicId == tenant.EstablishmentId && x.Id == id)
            .SingleOrDefaultAsync(ct)
        ?? throw new NotFoundException();

    private async Task AuditReadAsync(
        EstablishmentExecutionContext tenant,
        string action,
        Guid id,
        CancellationToken ct
    )
    {
        db.AuditEntries.Add(new(tenant.EstablishmentId, tenant.UserId, action, id, clock.GetUtcNow()));
        await db.SaveChangesAsync(ct);
    }

    private async Task<IReadOnlyList<DocumentRevocationView>> RevocationViews(
        Guid clinicId,
        Guid[] documentIds,
        CancellationToken ct
    ) =>
        (
            await db
                .DocumentRevocations.AsNoTracking()
                .Where(x => x.ClinicId == clinicId && documentIds.Contains(x.SignedDocumentId))
                .OrderBy(x => x.RevokedAtUtc)
                .ToListAsync(ct)
        )
            .Select(RevocationView)
            .ToList();

    private static DocumentRevocationView RevocationView(DocumentRevocation x) =>
        new(x.Id, x.SignedDocumentId, x.Scope, x.RevokedAtUtc, x.RevokedByUserId);

    private static SignedDocumentCopy Copy(SignedDocument x, string clinicName) =>
        new(
            1,
            x.Id,
            x.SigningRequestId,
            x.Kind,
            x.TemplateKey,
            x.TemplateRevision,
            x.RendererVersion,
            x.DocumentTitle,
            x.DocumentText,
            x.DocumentSha256,
            SigningDocumentRenderer.ParseChoices(x.OptionsJson),
            x.SignerName,
            x.StrokeFormatVersion,
            SignatureStrokes.FromJson(x.StrokesJson),
            x.SignedAtUtc,
            x.WitnessStaffMemberId,
            x.ClinicId,
            clinicName
        );
}
