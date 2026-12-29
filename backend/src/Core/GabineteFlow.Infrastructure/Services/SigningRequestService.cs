using System.Security.Cryptography;
using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Application.Signing;
using GabineteFlow.Communications;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Domain.Exceptions;
using GabineteFlow.Infrastructure.Repositories;
using GabineteFlow.Persistence.Postgres;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;

namespace GabineteFlow.Infrastructure.Services;

public sealed partial class SigningRequestService(
    ApplicationDbContext db,
    IRecipientPreferencesService preferences,
    IEstablishmentAccessService access,
    TimeProvider clock,
    DocumentTemplateService templates
) : ISigningRequestService
{
    private static TimeSpan RequestLifetime => DocumentSigningSupport.RequestLifetime;

    // ---------------------------------------------------------------- requests (team)

    public async Task<SigningRequestCreated> CreateRequestAsync(
        EstablishmentExecutionContext tenant,
        CreateSigningRequest request,
        CancellationToken ct
    )
    {
        RequireIssuer(tenant);
        if (request.PatientId == Guid.Empty)
        {
            throw new DomainException("Indique o cliente.");
        }

        await EnsureDefaultTemplateAsync(tenant.OrganizationId, ct);
        var (own, witness) = await ResolveWitnessAsync(tenant, request.WitnessStaffMemberId, ct);
        var secret = WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(32));
        var now = clock.GetUtcNow();
        await EnsureExitPinAvailableAsync(tenant.OrganizationId, tenant.EstablishmentId, witness.Id, own, ct);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await AvailabilityRepository.LockPatientAsync(db, tenant.EstablishmentId, request.PatientId, ct);
        await RequireSignablePatientAsync(tenant, request.PatientId, ct);
        var templateId = await PublishedTemplateAsync(tenant, request.TemplateVersionId, ct);
        // A new request supersedes the open one (e.g. the secret was lost by a page reload).
        await SupersedeOpenRequestsAsync(tenant, request.PatientId, now, ct);
        var created = new SigningRequest(
            tenant.EstablishmentId,
            tenant.OrganizationId,
            request.PatientId,
            templateId,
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
            new AuditEntry(tenant.EstablishmentId, tenant.UserId, "SigningRequest.Created", created.Id, now)
        );
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return new SigningRequestCreated(created.Id, secret, created.ExpiresAtUtc);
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
        {
            throw new NotFoundException();
        }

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
        {
            throw new ConflictException(
                "O pedido de assinatura já não está pendente.",
                "SigningRequestClosed"
            );
        }

        request.Cancel("Cancelled", tenant.UserId, now);
        db.AuditEntries.Add(
            new AuditEntry(tenant.EstablishmentId, tenant.UserId, "SigningRequest.Cancelled", id, now)
        );
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
    }

    private static void RequireLeader(EstablishmentExecutionContext tenant)
    {
        SigningPolicy.RequireLeader(tenant);
    }

    private static void RequireIssuer(EstablishmentExecutionContext tenant)
    {
        SigningPolicy.RequireIssuer(tenant);
    }

    private static string SecretHash(string secret)
    {
        return DocumentSigningSupport.SecretHash(secret);
    }

    private Task EnsureDefaultTemplateAsync(Guid organizationId, CancellationToken ct)
    {
        return templates.EnsureDefaultTemplateAsync(organizationId, ct);
    }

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

    private Task<string> ClinicNameAsync(Guid clinicId, CancellationToken ct)
    {
        return DocumentSigningSupport.ClinicNameAsync(db, clinicId, ct);
    }

    private static SignedDocumentCopy Copy(SignedDocument x, string clinicName)
    {
        return DocumentSigningSupport.Copy(x, clinicName);
    }

    /// <summary>
    ///     The witness defaults to the issuer's own staff record; both must be active staff of the
    ///     organization with access to this workspace.
    /// </summary>
    private async Task<(Guid? OwnStaffMemberId, StaffRef Witness)> ResolveWitnessAsync(
        EstablishmentExecutionContext tenant,
        Guid? requestedWitnessId,
        CancellationToken ct
    )
    {
        var own = await db
            .StaffMembers.AsNoTracking()
            .Where(x => x.OrganizationId == tenant.OrganizationId && x.UserId == tenant.UserId && x.Active)
            .Select(x => (Guid?)x.Id)
            .SingleOrDefaultAsync(ct);
        var witnessId =
            requestedWitnessId ?? own ?? throw new DomainException("Indique a testemunha da equipa.");
        var candidate = await db
            .StaffMembers.AsNoTracking()
            .Where(x => x.OrganizationId == tenant.OrganizationId && x.Id == witnessId && x.Active)
            .Select(x => new { x.Id, x.UserId })
            .SingleOrDefaultAsync(ct);
        if (candidate is null)
        {
            throw new NotFoundException();
        }

        var witnessAccess = await access.ResolveContextAsync(candidate.UserId, tenant.EstablishmentId, ct);
        if (
            witnessAccess.Status != EstablishmentAccessStatus.Authorized
            || witnessAccess.Context?.EstablishmentId != tenant.EstablishmentId
        )
        {
            throw new NotFoundException();
        }

        return (own, new StaffRef(candidate.Id, candidate.UserId));
    }

    private async Task RequireSignablePatientAsync(
        EstablishmentExecutionContext tenant,
        Guid patientId,
        CancellationToken ct
    )
    {
        var patient =
            await db
                .Patients.AsNoTracking()
                .Where(x => x.OrganizationId == tenant.OrganizationId && x.Id == patientId)
                .Select(x => new { x.Active, x.IsAnonymized })
                .SingleOrDefaultAsync(ct)
            ?? throw new NotFoundException();
        if (!patient.Active || patient.IsAnonymized)
        {
            throw new ConflictException("O cliente está arquivado ou anonimizado.", "PatientInactive");
        }
    }

    private async Task<Guid> PublishedTemplateAsync(
        EstablishmentExecutionContext tenant,
        Guid? templateVersionId,
        CancellationToken ct
    )
    {
        return await db
                .DocumentTemplateVersions.AsNoTracking()
                .Where(x =>
                    x.OrganizationId == tenant.OrganizationId
                    && x.Kind == DocumentKind.RgpdMarketingConsent
                    && x.Status == DocumentTemplateStatus.Published
                    && (templateVersionId == null || x.Id == templateVersionId)
                )
                .Select(x => (Guid?)x.Id)
                .FirstOrDefaultAsync(ct)
            ?? throw new NotFoundException();
    }

    private async Task SupersedeOpenRequestsAsync(
        EstablishmentExecutionContext tenant,
        Guid patientId,
        DateTimeOffset now,
        CancellationToken ct
    )
    {
        var open = await db
            .SigningRequests.Where(x =>
                x.OrganizationId == tenant.OrganizationId
                && x.PatientId == patientId
                && x.Kind == DocumentKind.RgpdMarketingConsent
                && x.Status == SigningRequestStatus.Pending
            )
            .ForUpdate()
            .ToListAsync(ct);
        foreach (var previous in open)
        {
            if (previous.IsExpired(now))
            {
                previous.Expire(now);
            }
            else
            {
                previous.Cancel("Superseded", tenant.UserId, now);
            }
        }

        await db.SaveChangesAsync(ct);
    }

    private IQueryable<SigningRequestView> RequestViews(IQueryable<SigningRequest> requests)
    {
        return requests.Select(r => new SigningRequestView(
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
    }

    private static SigningRequestView WithLazyExpiry(SigningRequestView view, DateTimeOffset now)
    {
        return view.Status == SigningRequestStatus.Pending && now >= view.ExpiresAtUtc
            ? view with
            {
                Status = SigningRequestStatus.Expired,
            }
            : view;
    }

    private sealed record StaffRef(Guid Id, string UserId);
}
