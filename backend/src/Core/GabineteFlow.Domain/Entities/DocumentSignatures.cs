using GabineteFlow.Domain.Exceptions;

namespace GabineteFlow.Domain.Entities;

/// <summary>
///     Closed set of documents signed on the reception tablet. Slice A only issues RGPD/marketing consent;
///     the clinical kind exists for the next slice and has no endpoint yet.
/// </summary>
public enum DocumentKind
{
    RgpdMarketingConsent,
    ClinicalInformedConsent,
}

public enum DocumentTemplateStatus
{
    Published,
    Retired,
}

public enum SigningRequestStatus
{
    Pending,
    Signed,
    Cancelled,
    Expired,
}

public enum DocumentRevocationScope
{
    PromotionalSms,
    PromotionalEmail,
    PromotionalAll,
}

/// <summary>
///     One immutable published revision of an organization's document text. Publishing a new revision
///     retires the previous one; requests and proofs keep pointing at the exact revision they used.
/// </summary>
public sealed class DocumentTemplateVersion : INonDeletableEntity
{
    private DocumentTemplateVersion() { }

    public DocumentTemplateVersion(
        Guid organizationId,
        string templateKey,
        DocumentKind kind,
        int revision,
        string title,
        string bodyText,
        string optionsJson,
        DateTimeOffset at,
        string publishedByUserId
    )
    {
        if (revision < 1)
        {
            throw new DomainException("Revisão inválida.");
        }

        OrganizationId = Rules.Identifier(organizationId, "Organização");
        TemplateKey = Rules.Text(templateKey, 80, "Modelo");
        Kind = kind;
        Revision = revision;
        Title = Rules.PlainText(title, 160, "Título") ?? throw new DomainException("Indique o título.");
        BodyText =
            Rules.PlainText(bodyText, 20000, "Texto", true)
            ?? throw new DomainException("Indique o texto do documento.");
        OptionsJson = optionsJson;
        PublishedAtUtc = at.ToUniversalTime();
        PublishedByUserId = Rules.Text(publishedByUserId, 450, "Utilizador");
    }

    public Guid Id { get; private set; } = Guid.NewGuid();
    public Guid OrganizationId { get; private set; }
    public string TemplateKey { get; private set; } = "";
    public DocumentKind Kind { get; private set; }
    public int Revision { get; private set; }
    public string Title { get; private set; } = "";
    public string BodyText { get; private set; } = "";

    /// <summary>Declarative list of the optional choices ({key, label}); never pre-selected.</summary>
    public string OptionsJson { get; private set; } = "[]";

    public int RendererVersion { get; private set; } = 1;
    public DocumentTemplateStatus Status { get; private set; } = DocumentTemplateStatus.Published;
    public DateTimeOffset PublishedAtUtc { get; private set; }
    public string PublishedByUserId { get; private set; } = "";
    public DateTimeOffset? RetiredAtUtc { get; private set; }

    string INonDeletableEntity.DeletionViolationMessage =>
        "As versões publicadas de documentos não podem ser eliminadas.";

    public void Retire(DateTimeOffset at)
    {
        if (Status == DocumentTemplateStatus.Retired)
        {
            return;
        }

        Status = DocumentTemplateStatus.Retired;
        RetiredAtUtc = at.ToUniversalTime();
    }
}

/// <summary>
///     A single-use signing session for one patient and one document revision. Only the hash of the access
///     secret is stored; the secret is returned once at creation.
/// </summary>
public sealed class SigningRequest : ClinicEntity
{
    /// <summary>
    ///     Wrong exit-PIN guesses count on the request, never on the member: enough of them cancel a
    ///     pending request and refuse further unlocks of this session, without locking the PIN elsewhere.
    /// </summary>
    public const int MaxUnlockFailures = 5;

    public static readonly TimeSpan UnlockLockDuration = TimeSpan.FromMinutes(15);

    private SigningRequest() { }

    public SigningRequest(
        Guid clinicId,
        Guid organizationId,
        Guid patientId,
        Guid templateVersionId,
        DocumentKind kind,
        string accessSecretHash,
        DateTimeOffset createdAt,
        DateTimeOffset expiresAt,
        string createdByUserId,
        Guid? createdByStaffMemberId,
        Guid witnessStaffMemberId,
        string witnessUserId
    )
        : base(clinicId)
    {
        if (expiresAt <= createdAt)
        {
            throw new DomainException("Prazo inválido.");
        }

        if (accessSecretHash is not { Length: 64 })
        {
            throw new DomainException("Segredo inválido.");
        }

        OrganizationId = Rules.Identifier(organizationId, "Organização");
        PatientId = Rules.Identifier(patientId, "Cliente");
        TemplateVersionId = Rules.Identifier(templateVersionId, "Modelo");
        Kind = kind;
        AccessSecretHash = accessSecretHash;
        CreatedAtUtc = createdAt.ToUniversalTime();
        ExpiresAtUtc = expiresAt.ToUniversalTime();
        CreatedByUserId = Rules.Text(createdByUserId, 450, "Utilizador");
        CreatedByStaffMemberId = createdByStaffMemberId;
        WitnessStaffMemberId = Rules.Identifier(witnessStaffMemberId, "Testemunha");
        WitnessUserId = Rules.Text(witnessUserId, 450, "Testemunha");
    }

    public Guid OrganizationId { get; private set; }
    public Guid PatientId { get; private set; }
    public Guid TemplateVersionId { get; private set; }
    public DocumentKind Kind { get; private set; }
    public SigningRequestStatus Status { get; private set; } = SigningRequestStatus.Pending;

    /// <summary>Technical reason only (Cancelled, Superseded, Unlocked, Anonymized), never free text.</summary>
    public string? StatusReason { get; private set; }

    public DateTimeOffset CreatedAtUtc { get; private set; }
    public DateTimeOffset ExpiresAtUtc { get; private set; }
    public string CreatedByUserId { get; private set; } = "";
    public Guid? CreatedByStaffMemberId { get; private set; }
    public Guid WitnessStaffMemberId { get; private set; }
    public string WitnessUserId { get; private set; } = "";
    public string AccessSecretHash { get; private set; } = "";
    public DateTimeOffset? SecretRedeemedAtUtc { get; private set; }

    /// <summary>Bound into the isolated cookie at redemption; ending it invalidates copied cookies.</summary>
    public Guid? SessionId { get; private set; }

    public DateTimeOffset? SessionEndedAtUtc { get; private set; }

    /// <summary>
    ///     Set only when the tablet itself leaves signing mode (PIN unlock or abandon). Remote endings
    ///     never touch it, so a cancelled session keeps the team API locked until a member exits on the device.
    /// </summary>
    public DateTimeOffset? TabletExitedAtUtc { get; private set; }

    public Guid? SignedDocumentId { get; private set; }
    public DateTimeOffset? ClosedAtUtc { get; private set; }
    public string? ClosedByUserId { get; private set; }
    public int Version { get; private set; } = 1;
    public int UnlockFailedCount { get; private set; }
    public DateTimeOffset? UnlockLockedUntilUtc { get; private set; }

    public bool IsExpired(DateTimeOffset now)
    {
        return Status == SigningRequestStatus.Expired
            || (Status == SigningRequestStatus.Pending && now >= ExpiresAtUtc);
    }

    public bool IsUnlockLocked(DateTimeOffset now)
    {
        return UnlockLockedUntilUtc is { } until && until > now;
    }

    public void RegisterUnlockFailure(DateTimeOffset now)
    {
        if (IsUnlockLocked(now))
        {
            return;
        }

        UnlockFailedCount++;
        if (UnlockFailedCount >= MaxUnlockFailures)
        {
            UnlockFailedCount = 0;
            UnlockLockedUntilUtc = now.ToUniversalTime() + UnlockLockDuration;
        }

        Version++;
    }

    public Guid Redeem(DateTimeOffset now)
    {
        if (SecretRedeemedAtUtc is not null || Status != SigningRequestStatus.Pending)
        {
            throw new ConflictException("O pedido de assinatura já foi aberto.");
        }

        SecretRedeemedAtUtc = now.ToUniversalTime();
        SessionId = Guid.NewGuid();
        Version++;
        return SessionId.Value;
    }

    public void EndSession(DateTimeOffset now)
    {
        SessionEndedAtUtc ??= now.ToUniversalTime();
        Version++;
    }

    public void ExitTablet(DateTimeOffset now)
    {
        if (TabletExitedAtUtc is not null)
        {
            return;
        }

        TabletExitedAtUtc = now.ToUniversalTime();
        Version++;
    }

    public void MarkSigned(Guid signedDocumentId, DateTimeOffset now)
    {
        if (Status != SigningRequestStatus.Pending)
        {
            throw new ConflictException("O pedido de assinatura já não está pendente.");
        }

        Status = SigningRequestStatus.Signed;
        SignedDocumentId = Rules.Identifier(signedDocumentId, "Documento");
        ClosedAtUtc = now.ToUniversalTime();
        Version++;
    }

    public void Cancel(string reason, string? actorId, DateTimeOffset now)
    {
        if (Status != SigningRequestStatus.Pending)
        {
            throw new ConflictException("O pedido de assinatura já não está pendente.");
        }

        Status = SigningRequestStatus.Cancelled;
        StatusReason = Rules.Text(reason, 40, "Motivo");
        ClosedAtUtc = now.ToUniversalTime();
        ClosedByUserId = actorId is null ? null : Rules.Text(actorId, 450, "Utilizador");
        SessionEndedAtUtc ??= ClosedAtUtc;
        Version++;
    }

    public void Expire(DateTimeOffset now)
    {
        if (Status != SigningRequestStatus.Pending)
        {
            return;
        }

        Status = SigningRequestStatus.Expired;
        ClosedAtUtc = now.ToUniversalTime();
        Version++;
    }
}

/// <summary>
///     Immutable proof: exact rendered text, its SHA-256, the confirmed options, the signer's name and the
///     drawn strokes. Revocation is a separate event; nothing here changes after insertion.
/// </summary>
public sealed class SignedDocument : ClinicEntity, IImmutableRecord
{
    private SignedDocument() { }

    public SignedDocument(
        Guid clinicId,
        Guid organizationId,
        Guid signingRequestId,
        Guid patientId,
        DocumentTemplateVersion template,
        string documentText,
        string documentSha256,
        string optionsJson,
        string signerName,
        string strokesJson,
        int strokeCount,
        int pointCount,
        string submissionSha256,
        DateTimeOffset signedAt,
        long proofSequence,
        Guid witnessStaffMemberId,
        string witnessUserId
    )
        : base(clinicId)
    {
        OrganizationId = Rules.Identifier(organizationId, "Organização");
        SigningRequestId = Rules.Identifier(signingRequestId, "Pedido");
        PatientId = Rules.Identifier(patientId, "Cliente");
        TemplateVersionId = template.Id;
        TemplateKey = template.TemplateKey;
        TemplateRevision = template.Revision;
        Kind = template.Kind;
        DocumentTitle = template.Title;
        RendererVersion = template.RendererVersion;
        DocumentText = documentText;
        DocumentSha256 = documentSha256;
        OptionsJson = optionsJson;
        SignerName = signerName;
        StrokesJson = strokesJson;
        StrokeCount = strokeCount;
        PointCount = pointCount;
        SubmissionSha256 = submissionSha256;
        SignedAtUtc = signedAt.ToUniversalTime();
        // Order of the patient's proofs, assigned under the patient lock: revocations compare it,
        // never the clock, so equal or skewed timestamps cannot reorder consent decisions.
        ProofSequence = proofSequence;
        WitnessStaffMemberId = witnessStaffMemberId;
        WitnessUserId = witnessUserId;
    }

    public Guid OrganizationId { get; private set; }
    public Guid SigningRequestId { get; private set; }
    public Guid PatientId { get; private set; }
    public Guid TemplateVersionId { get; private set; }
    public string TemplateKey { get; private set; } = "";
    public int TemplateRevision { get; private set; }
    public DocumentKind Kind { get; private set; }
    public string DocumentTitle { get; private set; } = "";
    public int RendererVersion { get; private set; }
    public string DocumentText { get; private set; } = "";
    public string DocumentSha256 { get; private set; } = "";
    public string OptionsJson { get; private set; } = "{}";
    public string SignerName { get; private set; } = "";
    public int StrokeFormatVersion { get; private set; } = 1;
    public string StrokesJson { get; private set; } = "[]";
    public int StrokeCount { get; private set; }
    public int PointCount { get; private set; }
    public string SubmissionSha256 { get; private set; } = "";
    public DateTimeOffset SignedAtUtc { get; private set; }
    public long ProofSequence { get; private set; }
    public Guid WitnessStaffMemberId { get; private set; }
    public string WitnessUserId { get; private set; } = "";

    string IImmutableRecord.ImmutabilityViolationMessage =>
        "A prova assinada é imutável: não pode ser alterada nem eliminada.";
}

/// <summary>
///     Revocation event of a signed consent. The proof stays intact; the effective state is proof minus
///     revocations.
/// </summary>
public sealed class DocumentRevocation : ClinicEntity, IImmutableRecord
{
    private DocumentRevocation() { }

    public DocumentRevocation(
        Guid clinicId,
        Guid organizationId,
        Guid signedDocumentId,
        Guid patientId,
        DocumentRevocationScope scope,
        string revokedByUserId,
        DateTimeOffset at
    )
        : base(clinicId)
    {
        OrganizationId = Rules.Identifier(organizationId, "Organização");
        SignedDocumentId = Rules.Identifier(signedDocumentId, "Documento");
        PatientId = Rules.Identifier(patientId, "Cliente");
        Scope = scope;
        RevokedByUserId = Rules.Text(revokedByUserId, 450, "Utilizador");
        RevokedAtUtc = at.ToUniversalTime();
    }

    public Guid OrganizationId { get; private set; }
    public Guid SignedDocumentId { get; private set; }
    public Guid PatientId { get; private set; }
    public DocumentRevocationScope Scope { get; private set; }
    public string RevokedByUserId { get; private set; } = "";
    public DateTimeOffset RevokedAtUtc { get; private set; }

    string IImmutableRecord.ImmutabilityViolationMessage =>
        "A prova assinada é imutável: não pode ser alterada nem eliminada.";
}

/// <summary>
///     Exit PIN of one team member for the tablet signing mode. Only a hash is stored; it never
///     authenticates the team API. Wrong guesses also count here, across every request of the member, so
///     spraying the PIN over many tablets still locks the credential for a while.
/// </summary>
public sealed class StaffPinCredential
{
    /// <summary>
    ///     Aggregate cap per credential inside <see cref="UnlockFailureWindow" />: higher than the
    ///     per-request <see cref="SigningRequest.MaxUnlockFailures" />, so one locked request does not lock
    ///     the member elsewhere, but repeated guessing across requests does.
    /// </summary>
    public const int MaxUnlockFailures = 10;

    public static readonly TimeSpan UnlockFailureWindow = TimeSpan.FromMinutes(15);
    public static readonly TimeSpan UnlockLockDuration = TimeSpan.FromMinutes(15);

    private StaffPinCredential() { }

    public StaffPinCredential(Guid organizationId, Guid staffMemberId)
    {
        OrganizationId = Rules.Identifier(organizationId, "Organização");
        StaffMemberId = Rules.Identifier(staffMemberId, "Colaborador");
    }

    public Guid StaffMemberId { get; private set; }
    public Guid OrganizationId { get; private set; }
    public string PinHash { get; private set; } = "";
    public int FailedCount { get; private set; }
    public DateTimeOffset? FailureWindowStartedAtUtc { get; private set; }
    public DateTimeOffset? LockedUntilUtc { get; private set; }
    public DateTimeOffset UpdatedAtUtc { get; private set; }
    public string UpdatedByUserId { get; private set; } = "";
    public int Version { get; private set; }

    public static bool IsValidFormat(string? pin)
    {
        return pin is { Length: >= 4 and <= 8 } && pin.All(char.IsAsciiDigit);
    }

    public void Set(string pinHash, string actorId, DateTimeOffset now)
    {
        PinHash = Rules.Text(pinHash, 450, "PIN");
        FailedCount = 0;
        FailureWindowStartedAtUtc = null;
        LockedUntilUtc = null;
        UpdatedAtUtc = now.ToUniversalTime();
        UpdatedByUserId = Rules.Text(actorId, 450, "Utilizador");
        Version++;
    }

    public bool IsLocked(DateTimeOffset now)
    {
        return LockedUntilUtc is { } until && until > now;
    }

    /// <summary>
    ///     Counts one wrong guess inside the current window; reaching the cap locks every PIN
    ///     unlock of this credential for <see cref="UnlockLockDuration" />. Team login is unaffected.
    /// </summary>
    public void Failed(DateTimeOffset now)
    {
        var at = now.ToUniversalTime();
        if (FailureWindowStartedAtUtc is not { } start || at - start >= UnlockFailureWindow)
        {
            FailureWindowStartedAtUtc = at;
            FailedCount = 0;
        }

        if (++FailedCount >= MaxUnlockFailures)
        {
            FailedCount = 0;
            FailureWindowStartedAtUtc = null;
            LockedUntilUtc = at + UnlockLockDuration;
        }

        Version++;
    }

    public void Succeeded()
    {
        if (FailedCount == 0 && FailureWindowStartedAtUtc is null && LockedUntilUtc is null)
        {
            return;
        }

        FailedCount = 0;
        FailureWindowStartedAtUtc = null;
        LockedUntilUtc = null;
        Version++;
    }
}
