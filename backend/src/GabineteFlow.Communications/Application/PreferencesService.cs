using GabineteFlow.Domain.Entities;
using GabineteFlow.Domain.Exceptions;
using Microsoft.EntityFrameworkCore;

namespace GabineteFlow.Communications;

/// <summary>Authorizations of each patient, kept by the module. A patient without a row authorized nothing.</summary>
internal sealed class PreferencesService(ICommunicationsDatabase database, TimeProvider clock)
    : IRecipientPreferencesService
{
    private DbContext Db => database.Context;

    public async Task<PatientCommunicationPreferences> GetAsync(
        Guid organizationId,
        Guid patientId,
        CancellationToken ct
    )
    {
        await EnsurePatientAsync(organizationId, patientId, ct);
        var row = await Db.Set<CommunicationPreferences>()
            .AsNoTracking()
            .SingleOrDefaultAsync(x => x.OrganizationId == organizationId && x.PatientId == patientId, ct);
        return View(row);
    }

    public async Task<PatientCommunicationPreferences> UpdateAsync(
        Guid clinicId,
        string actorId,
        Guid organizationId,
        Guid patientId,
        UpdatePatientCommunicationPreferences request,
        CancellationToken ct
    )
    {
        var active = await EnsurePatientAsync(organizationId, patientId, ct);
        var row = await Db.Set<CommunicationPreferences>()
            .SingleOrDefaultAsync(x => x.OrganizationId == organizationId && x.PatientId == patientId, ct);
        if ((row?.Version ?? 1) != request.Version)
            throw new StaleVersionException();
        if (row is null)
        {
            row = new CommunicationPreferences(organizationId, patientId);
            Db.Set<CommunicationPreferences>().Add(row);
        }
        var at = clock.GetUtcNow();
        var changes = new[]
        {
            ("TransactionalSmsAllowed", row.TransactionalSmsAllowed, request.TransactionalSmsAllowed),
            ("TransactionalEmailAllowed", row.TransactionalEmailAllowed, request.TransactionalEmailAllowed),
            ("PromotionalSmsConsent", row.PromotionalSmsConsent, request.PromotionalSmsConsent),
            ("PromotionalEmailConsent", row.PromotionalEmailConsent, request.PromotionalEmailConsent),
        };
        row.Change(
            request.TransactionalSmsAllowed,
            request.TransactionalEmailAllowed,
            request.PromotionalSmsConsent,
            request.PromotionalEmailConsent,
            active,
            at,
            actorId
        );
        // Consent is evidence: who granted or revoked what, and when, stays in the audit trail.
        Db.Set<AuditEntry>()
            .Add(new(clinicId, actorId, "Patient.CommunicationPreferencesUpdated", patientId, at));
        foreach (var (name, before, after) in changes.Where(change => change.Item2 != change.Item3))
            Db.Set<AuditEntry>()
                .Add(
                    new(clinicId, actorId, $"Patient.{name}.{(after ? "Granted" : "Revoked")}", patientId, at)
                );
        try
        {
            await Db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw new StaleVersionException();
        }
        catch (DbUpdateException) when (request.Version == 1)
        {
            // Two first saves at once: the primary key keeps one; the other reloads.
            throw new StaleVersionException();
        }
        return View(row);
    }

    public async Task WithdrawAllAsync(
        Guid organizationId,
        Guid patientId,
        string actorId,
        CancellationToken ct
    )
    {
        var row = await Db.Set<CommunicationPreferences>()
            .SingleOrDefaultAsync(x => x.OrganizationId == organizationId && x.PatientId == patientId, ct);
        row?.WithdrawAll(clock.GetUtcNow(), actorId);
    }

    private async Task<bool> EnsurePatientAsync(Guid organizationId, Guid patientId, CancellationToken ct)
    {
        var patient =
            await Db.Set<Patient>()
                .AsNoTracking()
                .Where(x => x.OrganizationId == organizationId && x.Id == patientId)
                .Select(x => new { x.Active })
                .SingleOrDefaultAsync(ct)
            ?? throw new NotFoundException();
        return patient.Active;
    }

    /// <summary>No row yet: nothing authorized, version 1 (the first save creates it).</summary>
    private static PatientCommunicationPreferences View(CommunicationPreferences? x) =>
        x is null
            ? new(false, false, false, false, null, null, 1)
            : new(
                x.TransactionalSmsAllowed,
                x.TransactionalEmailAllowed,
                x.PromotionalSmsConsent,
                x.PromotionalEmailConsent,
                x.UpdatedAt,
                x.UpdatedBy,
                x.Version
            );
}
