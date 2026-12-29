using System.Security.Cryptography;
using System.Text;
using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Application.Signing;
using GabineteFlow.Communications;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Domain.Exceptions;
using GabineteFlow.Infrastructure.Repositories;
using GabineteFlow.Persistence.Postgres;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace GabineteFlow.Infrastructure.Services;

public sealed partial class SigningSessionService(
    ApplicationDbContext db,
    IRecipientPreferencesService preferences,
    IEstablishmentAccessService access,
    IOrganizationModules modules,
    TimeProvider clock
) : ISigningSessionService
{
    private const string SessionUnlocked = DocumentSigningSupport.SessionUnlocked;
    private const string SessionAbandoned = DocumentSigningSupport.SessionAbandoned;
    private const string Core = DocumentSigningSupport.Core;

    private static PasswordHasher<StaffPinCredential> PinHasher => DocumentSigningSupport.PinHasher;

    // ---------------------------------------------------------------- isolated session

    public async Task<SigningSessionTicket> OpenSessionAsync(OpenSigningSession request, CancellationToken ct)
    {
        if (
            request.RequestId == Guid.Empty
            || request.Secret is not { Length: 43 } secret
            || !secret.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_')
        )
        {
            throw Session401();
        }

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
        {
            throw Session401();
        }

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await AvailabilityRepository.LockPatientAsync(db, head.ClinicId, head.PatientId, ct);
        var row = await db
            .SigningRequests.Where(x => x.ClinicId == head.ClinicId && x.Id == request.RequestId)
            .ForUpdate()
            .SingleAsync(ct);
        // A redeemed secret is spent, whatever happened afterwards.
        if (row.SecretRedeemedAtUtc is not null)
        {
            throw Session401();
        }

        var now = clock.GetUtcNow();
        await EnsureOpenAsync(row, now, transaction, ct);
        await EnsurePatientAndModuleAsync(row, ct);
        await EnsureExitPinAvailableAsync(
            row.OrganizationId,
            row.ClinicId,
            row.WitnessStaffMemberId,
            row.CreatedByStaffMemberId,
            ct
        );
        var sessionId = row.Redeem(now);
        db.AuditEntries.Add(
            new AuditEntry(row.ClinicId, row.CreatedByUserId, "SigningSession.Opened", row.Id, now)
        );
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return new SigningSessionTicket(row.Id, row.ClinicId, sessionId);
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
        {
            throw new ConflictException("O pedido de assinatura foi cancelado.", "SigningRequestClosed");
        }

        if (row.IsExpired(now))
        {
            throw Session410();
        }

        await EnsurePatientAndModuleAsync(row, ct);
        var context = await SessionViewContextAsync(row, ct);
        return row.Status == SigningRequestStatus.Signed
            ? await SignedSessionViewAsync(row, context, csrfToken, ct)
            : await PendingSessionViewAsync(row, context, csrfToken, ct);
    }

    /// <summary>
    ///     Minimal metadata for the PIN exit of a request that may already be closed: the session GET
    ///     answers 410/409 there, but the tablet still has to offer the witness and the issuer.
    /// </summary>
    public async Task<SigningSessionExitOptions> GetExitOptionsAsync(
        SigningSessionClaims session,
        CancellationToken ct
    )
    {
        var head = await SessionHeadAsync(session, ct);
        return new SigningSessionExitOptions(
            head.CreatedByStaffMemberId.HasValue
                && head.CreatedByStaffMemberId.Value != head.WitnessStaffMemberId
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
        {
            throw new ConflictException("O documento já não pode ser alterado.", "SigningRequestClosed");
        }

        if (row.IsExpired(clock.GetUtcNow()))
        {
            throw Session410();
        }

        await EnsurePatientAndModuleAsync(row, ct);
        var (text, hash, version) = await RenderAsync(row, choices, ct);
        return new SigningPreview(text, hash, version);
    }

    public async Task<SignedDocumentCopy> GetSessionCopyAsync(
        SigningSessionClaims session,
        CancellationToken ct
    )
    {
        var row = await SessionRequestAsync(session, ct);
        if (row.Status != SigningRequestStatus.Signed)
        {
            throw new ConflictException("O documento ainda não foi assinado.", "SigningRequestNotSigned");
        }

        await EnsurePatientAndModuleAsync(row, ct);
        var document = await db
            .SignedDocuments.AsNoTracking()
            .Where(x => x.ClinicId == row.ClinicId && x.Id == row.SignedDocumentId)
            .SingleAsync(ct);
        return Copy(document, await ClinicNameAsync(row.ClinicId, ct));
    }

    public async Task AbandonAsync(SigningSessionClaims session, CancellationToken ct)
    {
        var head = await SessionHeadAsync(session, ct);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await AvailabilityRepository.LockPatientAsync(db, head.ClinicId, head.PatientId, ct);
        var row = await LockedSessionRowAsync(session, ct);
        var now = clock.GetUtcNow();
        EndSessionIfOpen(row, now, "Abandoned", row.CreatedByUserId);
        row.ExitTablet(now);
        db.AuditEntries.Add(new AuditEntry(row.ClinicId, row.CreatedByUserId, SessionAbandoned, row.Id, now));
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
    }

    // Remote cancellation ends document access immediately. The tablet stays locked until the device
    // itself exits, recorded on the request — never derived from the append-only audit log.
    public Task<bool> IsTabletLockedAsync(SigningSessionClaims session, CancellationToken ct)
    {
        return db.SigningRequests.AnyAsync(
            x =>
                x.ClinicId == session.ClinicId
                && x.Id == session.RequestId
                && x.SessionId == session.SessionId
                && x.TabletExitedAtUtc == null,
            ct
        );
    }

    private static string SecretHash(string secret)
    {
        return DocumentSigningSupport.SecretHash(secret);
    }

    private static SigningSessionException Session401()
    {
        return DocumentSigningSupport.Session401();
    }

    private static SigningSessionException Session410()
    {
        return DocumentSigningSupport.Session410();
    }

    private static UnauthorizedAccessException PinRefused()
    {
        return DocumentSigningSupport.PinRefused();
    }

    private static SignedDocumentCopy Copy(SignedDocument x, string clinicName)
    {
        return DocumentSigningSupport.Copy(x, clinicName);
    }

    private static bool CanUsePin(EstablishmentExecutionContext context)
    {
        return SigningPolicy.CanUsePin(context);
    }

    private async Task<SessionViewContext> SessionViewContextAsync(SigningRequest row, CancellationToken ct)
    {
        var template = await TemplateAsync(row, ct);
        var options = SigningDocumentRenderer.ParseTemplateOptions(template.OptionsJson);
        var hasDistinctIssuer =
            row.CreatedByStaffMemberId.HasValue
            && row.CreatedByStaffMemberId.Value != row.WitnessStaffMemberId;
        return new SessionViewContext(
            template,
            await ClinicNameAsync(row.ClinicId, ct),
            options,
            hasDistinctIssuer
        );
    }

    private async Task<SigningSessionView> SignedSessionViewAsync(
        SigningRequest row,
        SessionViewContext context,
        string csrfToken,
        CancellationToken ct
    )
    {
        var signedAt = await db
            .SignedDocuments.Where(x => x.ClinicId == row.ClinicId && x.Id == row.SignedDocumentId)
            .Select(x => (DateTimeOffset?)x.SignedAtUtc)
            .SingleOrDefaultAsync(ct);
        return new SigningSessionView(
            row.Status,
            csrfToken,
            row.Kind,
            context.Template.Title,
            context.ClinicName,
            context.Options,
            null,
            null,
            context.Template.RendererVersion,
            row.ExpiresAtUtc,
            row.SignedDocumentId,
            signedAt,
            context.HasDistinctIssuer
        );
    }

    private async Task<SigningSessionView> PendingSessionViewAsync(
        SigningRequest row,
        SessionViewContext context,
        string csrfToken,
        CancellationToken ct
    )
    {
        var rendered = SigningDocumentRenderer.Render(
            context.ClinicName,
            await PatientNameAsync(row, ct),
            context.Template.Title,
            context.Template.Revision,
            context.Template.BodyText,
            context.Options,
            new SigningChoices(false, false)
        );
        return new SigningSessionView(
            row.Status,
            csrfToken,
            row.Kind,
            context.Template.Title,
            context.ClinicName,
            context.Options,
            rendered,
            SigningDocumentRenderer.Sha256(rendered),
            context.Template.RendererVersion,
            row.ExpiresAtUtc,
            null,
            null,
            context.HasDistinctIssuer
        );
    }

    // ---------------------------------------------------------------- session guards

    /// <summary>
    ///     Unlock and abandon must find the request even after the session ended, so they match on the
    ///     cookie's SessionId alone; every other call goes through <see cref="SessionRequestAsync" />.
    /// </summary>
    private async Task<SigningRequest> SessionHeadAsync(SigningSessionClaims session, CancellationToken ct)
    {
        return await db
                .SigningRequests.AsNoTracking()
                .Where(x =>
                    x.ClinicId == session.ClinicId
                    && x.Id == session.RequestId
                    && x.SessionId == session.SessionId
                )
                .SingleOrDefaultAsync(ct)
            ?? throw Session401();
    }

    /// <summary>
    ///     The request row under FOR UPDATE, re-checking the session id in case it changed while waiting
    ///     for the patient lock.
    /// </summary>
    private async Task<SigningRequest> LockedSessionRowAsync(
        SigningSessionClaims session,
        CancellationToken ct
    )
    {
        var row = await db
            .SigningRequests.Where(x => x.ClinicId == session.ClinicId && x.Id == session.RequestId)
            .ForUpdate()
            .SingleAsync(ct);
        if (row.SessionId != session.SessionId)
        {
            throw Session401();
        }

        return row;
    }

    /// <summary>
    ///     Closing the session ends it for good: a request still open is cancelled, anything else is
    ///     expired (a no-op unless pending) and the session end is recorded either way.
    /// </summary>
    private static void EndSessionIfOpen(SigningRequest row, DateTimeOffset now, string reason, string actor)
    {
        if (row.SessionEndedAtUtc is not null)
        {
            return;
        }

        if (row.Status == SigningRequestStatus.Pending && !row.IsExpired(now))
        {
            row.Cancel(reason, actor, now);
        }
        else
        {
            row.Expire(now);
        }

        row.EndSession(now);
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

    private static void EnsureSession(SigningRequest row, SigningSessionClaims session)
    {
        if (row.SessionId != session.SessionId || row.SessionEndedAtUtc is not null)
        {
            throw Session401();
        }
    }

    /// <summary>Cancelled is a 409; an elapsed pending request is persisted as Expired and answered with 410.</summary>
    private async Task EnsureOpenAsync(
        SigningRequest row,
        DateTimeOffset now,
        IDbContextTransaction transaction,
        CancellationToken ct
    )
    {
        if (row.Status == SigningRequestStatus.Cancelled)
        {
            throw new ConflictException("O pedido de assinatura foi cancelado.", "SigningRequestClosed");
        }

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
        {
            throw new ConflictException(
                "O pedido de assinatura já não está pendente.",
                "SigningRequestClosed"
            );
        }
    }

    private async Task EnsurePatientAndModuleAsync(SigningRequest row, CancellationToken ct)
    {
        if (!await modules.HasModuleAsync(row.OrganizationId, Core, ct))
        {
            throw new UnauthorizedAccessException("ModuleNotLicensed");
        }

        var patient = await db
            .Patients.AsNoTracking()
            .Where(x => x.OrganizationId == row.OrganizationId && x.Id == row.PatientId)
            .Select(x => new { x.Active, x.IsAnonymized })
            .SingleAsync(ct);
        if (!patient.Active || patient.IsAnonymized)
        {
            throw new ConflictException("O cliente está arquivado ou anonimizado.", "PatientInactive");
        }
    }

    // ---------------------------------------------------------------- exit PIN

    private Task EnsureExitPinAvailableAsync(
        Guid organizationId,
        Guid clinicId,
        Guid witnessStaffMemberId,
        Guid? issuerStaffMemberId,
        CancellationToken ct
    )
    {
        return DocumentSigningSupport.EnsureExitPinAvailableAsync(
            db,
            access,
            organizationId,
            clinicId,
            witnessStaffMemberId,
            issuerStaffMemberId,
            ct
        );
    }

    private Task<bool> HasUsableExitPinAsync(
        Guid organizationId,
        Guid clinicId,
        Guid staffMemberId,
        CancellationToken ct
    )
    {
        return DocumentSigningSupport.HasUsableExitPinAsync(
            db,
            access,
            organizationId,
            clinicId,
            staffMemberId,
            ct
        );
    }

    // ---------------------------------------------------------------- lookups

    private Task<DocumentTemplateVersion> TemplateAsync(SigningRequest row, CancellationToken ct)
    {
        return db
            .DocumentTemplateVersions.AsNoTracking()
            .Where(x => x.OrganizationId == row.OrganizationId && x.Id == row.TemplateVersionId)
            .SingleAsync(ct);
    }

    private Task<string> ClinicNameAsync(Guid clinicId, CancellationToken ct)
    {
        return db.Clinics.Where(x => x.Id == clinicId).Select(x => x.Name).SingleAsync(ct);
    }

    private Task<string> PatientNameAsync(SigningRequest row, CancellationToken ct)
    {
        return db
            .Patients.Where(x => x.OrganizationId == row.OrganizationId && x.Id == row.PatientId)
            .Select(x => x.Name)
            .SingleAsync(ct);
    }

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

    private sealed record StaffRef(Guid Id, string UserId);

    /// <summary>Everything the tablet screen needs besides the rendered text, which only a pending request has.</summary>
    private sealed record SessionViewContext(
        DocumentTemplateVersion Template,
        string ClinicName,
        IReadOnlyList<DocumentTemplateOption> Options,
        bool HasDistinctIssuer
    );
}
