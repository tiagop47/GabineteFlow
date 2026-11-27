using System.Security.Cryptography;
using System.Text;
using GabineteFlow.Admin.Core.Persistence;
using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Application.Signing;
using GabineteFlow.Communications;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Domain.Exceptions;
using GabineteFlow.Infrastructure.Repositories;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;

namespace GabineteFlow.Infrastructure.Services;

/// <summary>Slice A of tablet signatures: RGPD/marketing consent. Every query filters explicitly by workspace
/// (ClinicId) or organization. Mutations on a request take the patient advisory lock first (global order in
/// <see cref="AvailabilityRepository"/>) and then the request row FOR UPDATE.</summary>
public sealed class DocumentSigningService(
    ApplicationDbContext db,
    IRecipientPreferencesService preferences,
    IEstablishmentAccessService access,
    IOrganizationModules modules,
    TimeProvider clock
) : IDocumentSigningService
{
    public static readonly TimeSpan RequestLifetime = TimeSpan.FromMinutes(30);

    /// <summary>The cookie outlives the request so the copy and the PIN exit still work after signing/expiry.</summary>
    public static readonly TimeSpan CookieGrace = TimeSpan.FromMinutes(30);

    private const string Core = "Core";
    private const string SystemActor = "system";
    private static readonly PasswordHasher<StaffPinCredential> PinHasher = new();

    private const string DefaultTitle = "Proteção de dados e comunicações promocionais";
    private const string DefaultBody =
        "Os seus dados pessoais são tratados por este gabinete para prestar os serviços que solicita, gerir as "
        + "marcações e cumprir obrigações legais. Pode pedir o acesso, a retificação, a portabilidade ou o "
        + "apagamento dos seus dados e apresentar reclamação à CNPD.\n\n"
        + "As opções abaixo são facultativas e independentes. Pode recusar ou retirar o consentimento a qualquer "
        + "momento, sem afetar os serviços prestados.";
    private static readonly DocumentTemplateOption[] DefaultOptions =
    [
        new(SigningDocumentRenderer.PromotionalSms, "Aceito receber comunicações promocionais por SMS."),
        new(SigningDocumentRenderer.PromotionalEmail, "Aceito receber comunicações promocionais por email."),
    ];

    // ---------------------------------------------------------------- templates

    public async Task<IReadOnlyList<DocumentTemplateView>> ListTemplatesAsync(
        EstablishmentExecutionContext tenant,
        DocumentKind? kind,
        CancellationToken ct
    )
    {
        if (kind is not (null or DocumentKind.RgpdMarketingConsent))
            return [];
        await EnsureDefaultTemplateAsync(tenant.OrganizationId, ct);
        var rows = await db
            .DocumentTemplateVersions.AsNoTracking()
            .Where(x =>
                x.OrganizationId == tenant.OrganizationId
                && x.Kind == DocumentKind.RgpdMarketingConsent
                && x.Status == DocumentTemplateStatus.Published
            )
            .OrderBy(x => x.TemplateKey)
            .ToListAsync(ct);
        return rows.Select(TemplateView).ToList();
    }

    public async Task<DocumentTemplateView> PublishTemplateAsync(
        EstablishmentExecutionContext tenant,
        string templateKey,
        PublishDocumentTemplate request,
        CancellationToken ct
    )
    {
        RequireLeader(tenant);
        if (templateKey != SigningDocumentRenderer.RgpdMarketingKey)
            throw new NotFoundException();
        var options = SigningDocumentRenderer.ValidateRgpdMarketingOptions(request.Options);
        await EnsureDefaultTemplateAsync(tenant.OrganizationId, ct);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await db.Database.AdvisoryLockAsync($"document-template:{tenant.OrganizationId}:{templateKey}", ct);
        var now = clock.GetUtcNow();
        var current = await db
            .DocumentTemplateVersions.Where(x =>
                x.OrganizationId == tenant.OrganizationId
                && x.TemplateKey == templateKey
                && x.Status == DocumentTemplateStatus.Published
            )
            .ToListAsync(ct);
        var revision =
            await db
                .DocumentTemplateVersions.Where(x =>
                    x.OrganizationId == tenant.OrganizationId && x.TemplateKey == templateKey
                )
                .MaxAsync(x => (int?)x.Revision, ct)
            ?? 0;
        var published = new DocumentTemplateVersion(
            tenant.OrganizationId,
            templateKey,
            DocumentKind.RgpdMarketingConsent,
            revision + 1,
            request.Title ?? "",
            request.BodyText ?? "",
            SigningDocumentRenderer.TemplateOptionsJson(options),
            now,
            tenant.UserId
        );
        foreach (var row in current)
            row.Retire(now);
        // Retire first: the filtered unique index allows one published revision.
        await db.SaveChangesAsync(ct);
        db.DocumentTemplateVersions.Add(published);
        db.AuditEntries.Add(
            new(tenant.EstablishmentId, tenant.UserId, "DocumentTemplate.Published", published.Id, now)
        );
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return TemplateView(published);
    }

    private async Task EnsureDefaultTemplateAsync(Guid organizationId, CancellationToken ct)
    {
        var key = SigningDocumentRenderer.RgpdMarketingKey;
        if (
            await db.DocumentTemplateVersions.AnyAsync(
                x => x.OrganizationId == organizationId && x.TemplateKey == key,
                ct
            )
        )
            return;
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await db.Database.AdvisoryLockAsync($"document-template:{organizationId}:{key}", ct);
        if (
            await db.DocumentTemplateVersions.AnyAsync(
                x => x.OrganizationId == organizationId && x.TemplateKey == key,
                ct
            )
        )
            return;
        // Seeded through the service on first use: a provisional text the leader replaces by publishing.
        db.DocumentTemplateVersions.Add(
            new DocumentTemplateVersion(
                organizationId,
                key,
                DocumentKind.RgpdMarketingConsent,
                1,
                DefaultTitle,
                DefaultBody,
                SigningDocumentRenderer.TemplateOptionsJson(DefaultOptions),
                clock.GetUtcNow(),
                SystemActor
            )
        );
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
    }

    // ---------------------------------------------------------------- requests (team)

    public async Task<SigningRequestCreated> CreateRequestAsync(
        EstablishmentExecutionContext tenant,
        CreateSigningRequest request,
        CancellationToken ct
    )
    {
        RequireIssuer(tenant);
        if (request.PatientId == Guid.Empty)
            throw new DomainException("Indique o cliente.");
        await EnsureDefaultTemplateAsync(tenant.OrganizationId, ct);
        var own = await db
            .StaffMembers.AsNoTracking()
            .Where(x => x.OrganizationId == tenant.OrganizationId && x.UserId == tenant.UserId && x.Active)
            .Select(x => (Guid?)x.Id)
            .SingleOrDefaultAsync(ct);
        var witnessId =
            request.WitnessStaffMemberId
            ?? own
            ?? throw new DomainException("Indique a testemunha da equipa.");
        var witness =
            await db
                .StaffMembers.AsNoTracking()
                .Where(x => x.OrganizationId == tenant.OrganizationId && x.Id == witnessId && x.Active)
                .Select(x => new { x.Id, x.UserId })
                .SingleOrDefaultAsync(ct)
            ?? throw new NotFoundException();
        var witnessAccess = await access.ResolveContextAsync(witness.UserId, tenant.EstablishmentId, ct);
        if (
            witnessAccess.Status != EstablishmentAccessStatus.Authorized
            || witnessAccess.Context?.EstablishmentId != tenant.EstablishmentId
        )
            throw new NotFoundException();

        var secret = WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(32));
        var now = clock.GetUtcNow();
        await EnsureExitPinAvailableAsync(
            tenant.OrganizationId,
            tenant.EstablishmentId,
            witness.Id,
            own,
            now,
            ct
        );
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await AvailabilityRepository.LockPatientAsync(db, tenant.EstablishmentId, request.PatientId, ct);
        var patient =
            await db
                .Patients.AsNoTracking()
                .Where(x => x.OrganizationId == tenant.OrganizationId && x.Id == request.PatientId)
                .Select(x => new { x.Active, x.IsAnonymized })
                .SingleOrDefaultAsync(ct)
            ?? throw new NotFoundException();
        if (!patient.Active || patient.IsAnonymized)
            throw new ConflictException("O cliente está arquivado ou anonimizado.", "PatientInactive");
        var template =
            await db
                .DocumentTemplateVersions.AsNoTracking()
                .Where(x =>
                    x.OrganizationId == tenant.OrganizationId
                    && x.Kind == DocumentKind.RgpdMarketingConsent
                    && x.Status == DocumentTemplateStatus.Published
                    && (request.TemplateVersionId == null || x.Id == request.TemplateVersionId)
                )
                .Select(x => new { x.Id })
                .FirstOrDefaultAsync(ct)
            ?? throw new NotFoundException();
        // A new request supersedes the open one (e.g. the secret was lost by a page reload).
        var open = await db
            .SigningRequests.Where(x =>
                x.OrganizationId == tenant.OrganizationId
                && x.PatientId == request.PatientId
                && x.Kind == DocumentKind.RgpdMarketingConsent
                && x.Status == SigningRequestStatus.Pending
            )
            .ForUpdate()
            .ToListAsync(ct);
        foreach (var previous in open)
        {
            if (previous.IsExpired(now))
                previous.Expire(now);
            else
                previous.Cancel("Superseded", tenant.UserId, now);
        }
        await db.SaveChangesAsync(ct);
        var created = new SigningRequest(
            tenant.EstablishmentId,
            tenant.OrganizationId,
            request.PatientId,
            template.Id,
            DocumentKind.RgpdMarketingConsent,
            SecretHash(secret),
            now,
            now + RequestLifetime,
            tenant.UserId,
            own,
            witness.Id,
            witness.UserId
        );
        db.SigningRequests.Add(created);
        db.AuditEntries.Add(
            new(tenant.EstablishmentId, tenant.UserId, "SigningRequest.Created", created.Id, now)
        );
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return new(created.Id, secret, created.ExpiresAtUtc);
    }

    public async Task<IReadOnlyList<SigningRequestView>> ListRequestsAsync(
        EstablishmentExecutionContext tenant,
        Guid patientId,
        CancellationToken ct
    )
    {
        RequireIssuer(tenant);
        if (
            !await db.Patients.AnyAsync(
                x => x.OrganizationId == tenant.OrganizationId && x.Id == patientId,
                ct
            )
        )
            throw new NotFoundException();
        var rows = await RequestViews(
                db.SigningRequests.Where(x =>
                        x.ClinicId == tenant.EstablishmentId && x.PatientId == patientId
                    )
                    .OrderByDescending(x => x.CreatedAtUtc)
                    .Take(50)
            )
            .ToListAsync(ct);
        var now = clock.GetUtcNow();
        return rows.Select(x => WithLazyExpiry(x, now)).ToList();
    }

    public async Task<SigningRequestView> GetRequestAsync(
        EstablishmentExecutionContext tenant,
        Guid id,
        CancellationToken ct
    )
    {
        RequireIssuer(tenant);
        var row =
            await RequestViews(
                    db.SigningRequests.Where(x => x.ClinicId == tenant.EstablishmentId && x.Id == id)
                )
                .SingleOrDefaultAsync(ct)
            ?? throw new NotFoundException();
        return WithLazyExpiry(row, clock.GetUtcNow());
    }

    public async Task CancelRequestAsync(EstablishmentExecutionContext tenant, Guid id, CancellationToken ct)
    {
        RequireIssuer(tenant);
        var patientId =
            await db
                .SigningRequests.Where(x => x.ClinicId == tenant.EstablishmentId && x.Id == id)
                .Select(x => (Guid?)x.PatientId)
                .SingleOrDefaultAsync(ct)
            ?? throw new NotFoundException();
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await AvailabilityRepository.LockPatientAsync(db, tenant.EstablishmentId, patientId, ct);
        var request = await db
            .SigningRequests.Where(x => x.ClinicId == tenant.EstablishmentId && x.Id == id)
            .ForUpdate()
            .SingleAsync(ct);
        var now = clock.GetUtcNow();
        if (request.IsExpired(now))
        {
            request.Expire(now);
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            throw new ConflictException("O pedido de assinatura já expirou.", "SigningRequestClosed");
        }
        if (request.Status != SigningRequestStatus.Pending)
            throw new ConflictException(
                "O pedido de assinatura já não está pendente.",
                "SigningRequestClosed"
            );
        request.Cancel("Cancelled", tenant.UserId, now);
        db.AuditEntries.Add(new(tenant.EstablishmentId, tenant.UserId, "SigningRequest.Cancelled", id, now));
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
    }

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
                .Select(x => new { x.PatientId, x.OrganizationId })
                .SingleOrDefaultAsync(ct)
            ?? throw new NotFoundException();
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await AvailabilityRepository.LockPatientAsync(db, tenant.EstablishmentId, head.PatientId, ct);
        var existing = await db
            .DocumentRevocations.AsNoTracking()
            .Where(x => x.ClinicId == tenant.EstablishmentId && x.SignedDocumentId == id && x.Scope == scope)
            .SingleOrDefaultAsync(ct);
        if (existing is not null)
            return (RevocationView(existing), false);
        var now = clock.GetUtcNow();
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
        await preferences.ApplyPromotionalConsentAsync(
            tenant.EstablishmentId,
            tenant.UserId,
            head.OrganizationId,
            head.PatientId,
            scope is DocumentRevocationScope.PromotionalSms or DocumentRevocationScope.PromotionalAll
                ? false
                : null,
            scope is DocumentRevocationScope.PromotionalEmail or DocumentRevocationScope.PromotionalAll
                ? false
                : null,
            ct
        );
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return (RevocationView(revocation), true);
    }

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

    // ---------------------------------------------------------------- PIN

    public async Task SetPinAsync(
        EstablishmentExecutionContext tenant,
        Guid staffMemberId,
        SetStaffPin request,
        CancellationToken ct
    )
    {
        await RequirePinManagerAsync(tenant, staffMemberId, ct);
        if (!StaffPinCredential.IsValidFormat(request.Pin))
            throw new DomainException("O PIN deve ter entre 4 e 8 algarismos.");
        var now = clock.GetUtcNow();
        var credential = await db
            .StaffPinCredentials.Where(x =>
                x.OrganizationId == tenant.OrganizationId && x.StaffMemberId == staffMemberId
            )
            .SingleOrDefaultAsync(ct);
        if (credential is null)
        {
            credential = new StaffPinCredential(tenant.OrganizationId, staffMemberId);
            db.StaffPinCredentials.Add(credential);
        }
        credential.Set(PinHasher.HashPassword(credential, request.Pin!), tenant.UserId, now);
        db.AuditEntries.Add(new(tenant.EstablishmentId, tenant.UserId, "StaffPin.Set", staffMemberId, now));
        await db.SaveChangesAsync(ct);
    }

    public async Task RemovePinAsync(
        EstablishmentExecutionContext tenant,
        Guid staffMemberId,
        CancellationToken ct
    )
    {
        await RequirePinManagerAsync(tenant, staffMemberId, ct);
        var credential = await db
            .StaffPinCredentials.Where(x =>
                x.OrganizationId == tenant.OrganizationId && x.StaffMemberId == staffMemberId
            )
            .SingleOrDefaultAsync(ct);
        if (credential is null)
            return;
        db.StaffPinCredentials.Remove(credential);
        db.AuditEntries.Add(
            new(tenant.EstablishmentId, tenant.UserId, "StaffPin.Removed", staffMemberId, clock.GetUtcNow())
        );
        await db.SaveChangesAsync(ct);
    }

    /// <summary>The leader manages every PIN of the organization; any other member only their own.</summary>
    private async Task RequirePinManagerAsync(
        EstablishmentExecutionContext tenant,
        Guid staffMemberId,
        CancellationToken ct
    )
    {
        var member =
            await db
                .StaffMembers.AsNoTracking()
                .Where(x => x.OrganizationId == tenant.OrganizationId && x.Id == staffMemberId)
                .Select(x => new { x.UserId })
                .SingleOrDefaultAsync(ct)
            ?? throw new NotFoundException();
        if (tenant.OrganizationRole != "Leader" && member.UserId != tenant.UserId)
            throw new UnauthorizedAccessException("Só o líder pode definir o PIN de outro colaborador.");
    }

    // ---------------------------------------------------------------- isolated session

    public async Task<SigningSessionTicket> OpenSessionAsync(OpenSigningSession request, CancellationToken ct)
    {
        if (
            request.RequestId == Guid.Empty
            || request.Secret is not { Length: 43 } secret
            || !secret.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_')
        )
            throw Session401();
        var hash = SecretHash(secret);
        var head = await db
            .SigningRequests.AsNoTracking()
            .Where(x => x.Id == request.RequestId)
            .Select(x => new
            {
                x.ClinicId,
                x.PatientId,
                x.AccessSecretHash,
            })
            .SingleOrDefaultAsync(ct);
        if (
            head is null
            || !CryptographicOperations.FixedTimeEquals(
                Encoding.ASCII.GetBytes(head.AccessSecretHash),
                Encoding.ASCII.GetBytes(hash)
            )
        )
            throw Session401();
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await AvailabilityRepository.LockPatientAsync(db, head.ClinicId, head.PatientId, ct);
        var row = await db
            .SigningRequests.Where(x => x.ClinicId == head.ClinicId && x.Id == request.RequestId)
            .ForUpdate()
            .SingleAsync(ct);
        // A redeemed secret is spent, whatever happened afterwards.
        if (row.SecretRedeemedAtUtc is not null)
            throw Session401();
        var now = clock.GetUtcNow();
        await EnsureOpenAsync(row, now, transaction, ct);
        await EnsurePatientAndModuleAsync(row, ct);
        await EnsureExitPinAvailableAsync(
            row.OrganizationId,
            row.ClinicId,
            row.WitnessStaffMemberId,
            row.CreatedByStaffMemberId,
            now,
            ct
        );
        var sessionId = row.Redeem(now);
        db.AuditEntries.Add(new(row.ClinicId, row.CreatedByUserId, "SigningSession.Opened", row.Id, now));
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return new(row.Id, row.ClinicId, sessionId, row.ExpiresAtUtc + CookieGrace);
    }

    public async Task<SigningSessionView> GetSessionAsync(
        SigningSessionClaims session,
        string csrfToken,
        CancellationToken ct
    )
    {
        var row = await SessionRequestAsync(session, ct);
        var now = clock.GetUtcNow();
        if (row.Status == SigningRequestStatus.Cancelled)
            throw new ConflictException("O pedido de assinatura foi cancelado.", "SigningRequestClosed");
        if (row.IsExpired(now))
            throw Session410();
        await EnsurePatientAndModuleAsync(row, ct);
        var template = await TemplateAsync(row, ct);
        var clinicName = await ClinicNameAsync(row.ClinicId, ct);
        var options = SigningDocumentRenderer.ParseTemplateOptions(template.OptionsJson);
        var hasDistinctIssuer =
            row.CreatedByStaffMemberId.HasValue
            && row.CreatedByStaffMemberId.Value != row.WitnessStaffMemberId;
        if (row.Status == SigningRequestStatus.Signed)
        {
            var signedAt = await db
                .SignedDocuments.Where(x => x.ClinicId == row.ClinicId && x.Id == row.SignedDocumentId)
                .Select(x => (DateTimeOffset?)x.SignedAtUtc)
                .SingleOrDefaultAsync(ct);
            return new(
                row.Status,
                csrfToken,
                row.Kind,
                template.Title,
                clinicName,
                options,
                null,
                null,
                template.RendererVersion,
                row.ExpiresAtUtc,
                row.SignedDocumentId,
                signedAt,
                hasDistinctIssuer
            );
        }
        var patientName = await PatientNameAsync(row, ct);
        var rendered = SigningDocumentRenderer.Render(
            clinicName,
            patientName,
            template.Title,
            template.Revision,
            template.BodyText,
            options,
            new(false, false)
        );
        return new(
            row.Status,
            csrfToken,
            row.Kind,
            template.Title,
            clinicName,
            options,
            rendered,
            SigningDocumentRenderer.Sha256(rendered),
            template.RendererVersion,
            row.ExpiresAtUtc,
            null,
            null,
            hasDistinctIssuer
        );
    }

    public async Task<SigningPreview> PreviewAsync(
        SigningSessionClaims session,
        SigningPreviewRequest request,
        CancellationToken ct
    )
    {
        var choices = SigningDocumentRenderer.RequireChoices(request.Options);
        var row = await SessionRequestAsync(session, ct);
        if (row.Status != SigningRequestStatus.Pending)
            throw new ConflictException("O documento já não pode ser alterado.", "SigningRequestClosed");
        if (row.IsExpired(clock.GetUtcNow()))
            throw Session410();
        await EnsurePatientAndModuleAsync(row, ct);
        var (text, hash, version) = await RenderAsync(row, choices, ct);
        return new(text, hash, version);
    }

    public async Task<(SigningReceipt Receipt, bool Created)> SignAsync(
        SigningSessionClaims session,
        SignDocumentRequest request,
        CancellationToken ct
    )
    {
        // Everything the client sends is validated before any lock or write.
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
        var now = clock.GetUtcNow();
        await EnsureOpenAsync(row, now, transaction, ct);
        await EnsurePatientAndModuleAsync(row, ct);
        if (
            !await db.StaffMembers.AnyAsync(
                x => x.OrganizationId == row.OrganizationId && x.Id == row.WitnessStaffMemberId && x.Active,
                ct
            )
        )
            throw new ConflictException("A testemunha já não está ativa.", "WitnessInactive");
        var template = await TemplateAsync(row, ct);
        var (text, hash, version) = await RenderAsync(row, choices, ct, template);
        if (hash != expected || (request.RendererVersion is { } requested && requested != version))
            throw new ConflictException(
                "O documento mudou desde que foi apresentado. Reveja-o e assine de novo.",
                "DocumentChanged"
            );
        var document = new SignedDocument(
            row.ClinicId,
            row.OrganizationId,
            row.Id,
            row.PatientId,
            template,
            text,
            hash,
            SigningDocumentRenderer.OptionsJson(choices),
            signerName,
            SignatureStrokes.ToJson(request.Strokes!),
            strokeCount,
            pointCount,
            submission,
            now,
            row.WitnessStaffMemberId,
            row.WitnessUserId
        );
        db.SignedDocuments.Add(document);
        row.MarkSigned(document.Id, now);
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
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return (new(document.Id, hash, document.SignedAtUtc), true);
    }

    public async Task<SignedDocumentCopy> GetSessionCopyAsync(
        SigningSessionClaims session,
        CancellationToken ct
    )
    {
        var row = await SessionRequestAsync(session, ct, tracked: false);
        if (row.Status != SigningRequestStatus.Signed)
            throw new ConflictException("O documento ainda não foi assinado.", "SigningRequestNotSigned");
        await EnsurePatientAndModuleAsync(row, ct);
        var document = await db
            .SignedDocuments.AsNoTracking()
            .Where(x => x.ClinicId == row.ClinicId && x.Id == row.SignedDocumentId)
            .SingleAsync(ct);
        return Copy(document, await ClinicNameAsync(row.ClinicId, ct));
    }

    public async Task UnlockAsync(
        SigningSessionClaims session,
        SigningUnlockRequest request,
        CancellationToken ct
    )
    {
        if (!StaffPinCredential.IsValidFormat(request.Pin))
            throw new DomainException("O PIN deve ter entre 4 e 8 algarismos.");
        // A session already ended elsewhere (cancelled, superseded, anonymized) still needs the PIN: its cookie keeps
        // the team API locked on this device until a team member clears it.
        var head =
            await db
                .SigningRequests.AsNoTracking()
                .Where(x =>
                    x.ClinicId == session.ClinicId
                    && x.Id == session.RequestId
                    && x.SessionId == session.SessionId
                )
                .SingleOrDefaultAsync(ct)
            ?? throw Session401();
        var staffId =
            request.StaffMemberId
            ?? (
                string.Equals(request.Actor, "issuer", StringComparison.OrdinalIgnoreCase)
                && head.CreatedByStaffMemberId is { } issuerId
                    ? issuerId
                    : head.WitnessStaffMemberId
            );
        var staff =
            await db
                .StaffMembers.AsNoTracking()
                .Where(x => x.OrganizationId == head.OrganizationId && x.Id == staffId && x.Active)
                .Select(x => new { x.Id, x.UserId })
                .SingleOrDefaultAsync(ct)
            ?? throw PinRefused();
        var staffAccess = await access.ResolveContextAsync(staff.UserId, head.ClinicId, ct);
        if (
            staffAccess.Status != EstablishmentAccessStatus.Authorized
            || staffAccess.Context is not { } context
            || context.EstablishmentId != head.ClinicId
            || (context.UserRole is not ("Admin" or "Reception") && context.OrganizationRole != "Leader")
        )
            throw PinRefused();

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await AvailabilityRepository.LockPatientAsync(db, head.ClinicId, head.PatientId, ct);
        var row = await db
            .SigningRequests.Where(x => x.ClinicId == session.ClinicId && x.Id == session.RequestId)
            .ForUpdate()
            .SingleAsync(ct);
        if (row.SessionId != session.SessionId)
            throw Session401();
        var credential =
            await db
                .StaffPinCredentials.Where(x =>
                    x.OrganizationId == head.OrganizationId && x.StaffMemberId == staff.Id
                )
                .ForUpdate()
                .SingleOrDefaultAsync(ct)
            ?? throw PinRefused();
        var now = clock.GetUtcNow();
        if (credential.IsLocked(now))
            throw PinRefused();
        if (
            PinHasher.VerifyHashedPassword(credential, credential.PinHash, request.Pin!)
            == PasswordVerificationResult.Failed
        )
        {
            // The failure counts even though the request is refused.
            credential.Failed(now);
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            throw PinRefused();
        }
        credential.Succeeded();
        // Leaving the mode ends this session for good; a request still open is cancelled with it.
        if (row.SessionEndedAtUtc is null)
        {
            if (row.Status == SigningRequestStatus.Pending && !row.IsExpired(now))
                row.Cancel("Unlocked", staff.UserId, now);
            else
                row.Expire(now);
            row.EndSession(now);
        }
        db.AuditEntries.Add(new(row.ClinicId, staff.UserId, "SigningSession.Unlocked", row.Id, now));
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
    }

    public async Task AbandonAsync(SigningSessionClaims session, CancellationToken ct)
    {
        var head =
            await db
                .SigningRequests.AsNoTracking()
                .Where(x =>
                    x.ClinicId == session.ClinicId
                    && x.Id == session.RequestId
                    && x.SessionId == session.SessionId
                )
                .Select(x => new { x.ClinicId, x.PatientId })
                .SingleOrDefaultAsync(ct)
            ?? throw Session401();

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await AvailabilityRepository.LockPatientAsync(db, head.ClinicId, head.PatientId, ct);
        var row = await db
            .SigningRequests.Where(x => x.ClinicId == session.ClinicId && x.Id == session.RequestId)
            .ForUpdate()
            .SingleAsync(ct);
        if (row.SessionId != session.SessionId)
            throw Session401();
        var now = clock.GetUtcNow();
        if (row.SessionEndedAtUtc is null)
        {
            if (row.Status == SigningRequestStatus.Pending && !row.IsExpired(now))
                row.Cancel("Abandoned", row.CreatedByUserId, now);
            else
                row.Expire(now);
            row.EndSession(now);
        }
        db.AuditEntries.Add(new(row.ClinicId, row.CreatedByUserId, "SigningSession.Abandoned", row.Id, now));
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
    }

    public Task<bool> IsSessionCookieCurrentAsync(SigningSessionClaims session, CancellationToken ct) =>
        db.SigningRequests.AnyAsync(
            x =>
                x.ClinicId == session.ClinicId
                && x.Id == session.RequestId
                && x.SessionId == session.SessionId,
            ct
        );

    // ---------------------------------------------------------------- helpers

    private async Task EnsureExitPinAvailableAsync(
        Guid organizationId,
        Guid clinicId,
        Guid witnessStaffMemberId,
        Guid? issuerStaffMemberId,
        DateTimeOffset now,
        CancellationToken ct
    )
    {
        if (await HasUsableExitPinAsync(organizationId, clinicId, witnessStaffMemberId, now, ct))
            return;
        if (
            issuerStaffMemberId.HasValue
            && issuerStaffMemberId.Value != witnessStaffMemberId
            && await HasUsableExitPinAsync(organizationId, clinicId, issuerStaffMemberId.Value, now, ct)
        )
            return;
        throw new ConflictException(
            "Defina um PIN de assinatura antes de iniciar o modo assinatura no tablet.",
            "SigningPinRequired"
        );
    }

    private async Task<bool> HasUsableExitPinAsync(
        Guid organizationId,
        Guid clinicId,
        Guid staffMemberId,
        DateTimeOffset now,
        CancellationToken ct
    )
    {
        var staff = await db
            .StaffMembers.AsNoTracking()
            .Where(x => x.OrganizationId == organizationId && x.Id == staffMemberId && x.Active)
            .Select(x => new { x.UserId })
            .SingleOrDefaultAsync(ct);
        if (staff is null)
            return false;
        var staffAccess = await access.ResolveContextAsync(staff.UserId, clinicId, ct);
        if (
            staffAccess.Status != EstablishmentAccessStatus.Authorized
            || staffAccess.Context is not { } context
            || context.EstablishmentId != clinicId
            || (context.UserRole is not ("Admin" or "Reception") && context.OrganizationRole != "Leader")
        )
            return false;
        var credential = await db
            .StaffPinCredentials.AsNoTracking()
            .Where(x => x.OrganizationId == organizationId && x.StaffMemberId == staffMemberId)
            .SingleOrDefaultAsync(ct);
        return credential is not null && !credential.IsLocked(now);
    }

    private static void RequireLeader(EstablishmentExecutionContext tenant)
    {
        if (tenant.OrganizationRole != "Leader")
            throw new UnauthorizedAccessException(
                "Só o líder pode consultar ou alterar documentos assinados."
            );
    }

    private static void RequireIssuer(EstablishmentExecutionContext tenant)
    {
        if (tenant.UserRole is not ("Admin" or "Reception") && tenant.OrganizationRole != "Leader")
            throw new UnauthorizedAccessException("Sem permissão para recolher assinaturas.");
    }

    private static string SecretHash(string secret) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.ASCII.GetBytes(secret)));

    private static SigningSessionException Session401() => new(401, "SigningSessionInvalid");

    private static SigningSessionException Session410() => new(410, "SigningRequestExpired");

    private static UnauthorizedAccessException PinRefused() => new("PIN inválido ou bloqueado.");

    private static void EnsureSession(SigningRequest row, SigningSessionClaims session)
    {
        if (row.SessionId != session.SessionId || row.SessionEndedAtUtc is not null)
            throw Session401();
    }

    private async Task<SigningRequest> SessionRequestAsync(
        SigningSessionClaims session,
        CancellationToken ct,
        bool tracked = false
    )
    {
        var query = db.SigningRequests.Where(x =>
            x.ClinicId == session.ClinicId && x.Id == session.RequestId
        );
        var row =
            await (tracked ? query : query.AsNoTracking()).SingleOrDefaultAsync(ct) ?? throw Session401();
        EnsureSession(row, session);
        return row;
    }

    /// <summary>Cancelled is a 409; an elapsed pending request is persisted as Expired and answered with 410.</summary>
    private async Task EnsureOpenAsync(
        SigningRequest row,
        DateTimeOffset now,
        Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction transaction,
        CancellationToken ct
    )
    {
        if (row.Status == SigningRequestStatus.Cancelled)
            throw new ConflictException("O pedido de assinatura foi cancelado.", "SigningRequestClosed");
        if (row.IsExpired(now))
        {
            if (row.Status == SigningRequestStatus.Pending)
            {
                row.Expire(now);
                await db.SaveChangesAsync(ct);
                await transaction.CommitAsync(ct);
            }
            throw Session410();
        }
        if (row.Status != SigningRequestStatus.Pending)
            throw new ConflictException(
                "O pedido de assinatura já não está pendente.",
                "SigningRequestClosed"
            );
    }

    private async Task EnsurePatientAndModuleAsync(SigningRequest row, CancellationToken ct)
    {
        if (!await modules.HasModuleAsync(row.OrganizationId, Core, ct))
            throw new UnauthorizedAccessException("ModuleNotLicensed");
        var patient = await db
            .Patients.AsNoTracking()
            .Where(x => x.OrganizationId == row.OrganizationId && x.Id == row.PatientId)
            .Select(x => new { x.Active, x.IsAnonymized })
            .SingleAsync(ct);
        if (!patient.Active || patient.IsAnonymized)
            throw new ConflictException("O cliente está arquivado ou anonimizado.", "PatientInactive");
    }

    private Task<DocumentTemplateVersion> TemplateAsync(SigningRequest row, CancellationToken ct) =>
        db
            .DocumentTemplateVersions.AsNoTracking()
            .Where(x => x.OrganizationId == row.OrganizationId && x.Id == row.TemplateVersionId)
            .SingleAsync(ct);

    private Task<string> ClinicNameAsync(Guid clinicId, CancellationToken ct) =>
        db.Clinics.Where(x => x.Id == clinicId).Select(x => x.Name).SingleAsync(ct);

    private Task<string> PatientNameAsync(SigningRequest row, CancellationToken ct) =>
        db
            .Patients.Where(x => x.OrganizationId == row.OrganizationId && x.Id == row.PatientId)
            .Select(x => x.Name)
            .SingleAsync(ct);

    private async Task<(string Text, string Hash, int Version)> RenderAsync(
        SigningRequest row,
        SigningChoices choices,
        CancellationToken ct,
        DocumentTemplateVersion? template = null
    )
    {
        template ??= await TemplateAsync(row, ct);
        var text = SigningDocumentRenderer.Render(
            await ClinicNameAsync(row.ClinicId, ct),
            await PatientNameAsync(row, ct),
            template.Title,
            template.Revision,
            template.BodyText,
            SigningDocumentRenderer.ParseTemplateOptions(template.OptionsJson),
            choices
        );
        return (text, SigningDocumentRenderer.Sha256(text), template.RendererVersion);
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

    private static DocumentTemplateView TemplateView(DocumentTemplateVersion x) =>
        new(
            x.Id,
            x.TemplateKey,
            x.Kind,
            x.Revision,
            x.Title,
            x.BodyText,
            SigningDocumentRenderer.ParseTemplateOptions(x.OptionsJson),
            x.Status,
            x.PublishedAtUtc
        );

    private IQueryable<SigningRequestView> RequestViews(IQueryable<SigningRequest> requests) =>
        requests.Select(r => new SigningRequestView(
            r.Id,
            r.PatientId,
            r.Kind,
            r.Status,
            r.StatusReason,
            db.DocumentTemplateVersions.Where(t =>
                    t.OrganizationId == r.OrganizationId && t.Id == r.TemplateVersionId
                )
                .Select(t => t.Revision)
                .First(),
            db.DocumentTemplateVersions.Where(t =>
                    t.OrganizationId == r.OrganizationId && t.Id == r.TemplateVersionId
                )
                .Select(t => t.Title)
                .First(),
            r.CreatedAtUtc,
            r.ExpiresAtUtc,
            r.WitnessStaffMemberId,
            r.SignedDocumentId,
            r.ClosedAtUtc
        ));

    private static SigningRequestView WithLazyExpiry(SigningRequestView view, DateTimeOffset now) =>
        view.Status == SigningRequestStatus.Pending && now >= view.ExpiresAtUtc
            ? view with
            {
                Status = SigningRequestStatus.Expired,
            }
            : view;
}
