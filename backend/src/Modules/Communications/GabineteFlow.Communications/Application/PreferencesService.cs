using GabineteFlow.Domain;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Domain.Exceptions;
using Microsoft.EntityFrameworkCore;

namespace GabineteFlow.Communications;

/// <summary>Choices of each patient, kept by the module. A patient without a row refused nothing (birthday
/// included) and gave no promotional consent.</summary>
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
        await using var transaction = Db.Database.CurrentTransaction is null
            ? await Db.Database.BeginTransactionAsync(ct)
            : null;
        // The same lock gates dispatch even when this is the patient's first preference row.
        await Db.LockPatientMessagesAsync(organizationId, patientId, ct);
        var result = await SavePreferencesAsync(clinicId, actorId, organizationId, patientId, request, ct);
        if (transaction is not null)
        {
            await transaction.CommitAsync(ct);
        }

        return result;
    }

    private async Task<PatientCommunicationPreferences> SavePreferencesAsync(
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
        {
            throw new StaleVersionException();
        }

        // Compared with what applied before this save, so a first refusal is audited as a revocation.
        var previous = View(row);
        if (row is null)
        {
            row = new CommunicationPreferences(organizationId, patientId);
            Db.Set<CommunicationPreferences>().Add(row);
        }

        var at = clock.GetUtcNow();
        // Omitted by an older client (or a cached app): keep what applies, never read it as a refusal. An inactive
        // patient can authorize nothing, so there the omission is off rather than a refused save.
        var birthdaySms = request.BirthdaySmsAllowed ?? (active && previous.BirthdaySmsAllowed);
        var changes = new[]
        {
            ("TransactionalSmsAllowed", previous.TransactionalSmsAllowed, request.TransactionalSmsAllowed),
            (
                "TransactionalEmailAllowed",
                previous.TransactionalEmailAllowed,
                request.TransactionalEmailAllowed
            ),
            ("PromotionalSmsConsent", previous.PromotionalSmsConsent, request.PromotionalSmsConsent),
            ("PromotionalEmailConsent", previous.PromotionalEmailConsent, request.PromotionalEmailConsent),
            ("BirthdaySmsAllowed", previous.BirthdaySmsAllowed, birthdaySms),
        };
        row.Change(
            request.TransactionalSmsAllowed,
            request.TransactionalEmailAllowed,
            request.PromotionalSmsConsent,
            request.PromotionalEmailConsent,
            birthdaySms,
            active,
            at,
            actorId
        );
        // Consent is evidence: who granted or revoked what, and when, stays in the audit trail.
        Db.Set<AuditEntry>()
            .Add(new AuditEntry(clinicId, actorId, "Patient.CommunicationPreferencesUpdated", patientId, at));
        AuditPreferenceChanges(clinicId, actorId, patientId, at, changes);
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
        var at = clock.GetUtcNow().ToUniversalTime();
        if (Db.Database.CurrentTransaction is not null)
        {
            var org = Rules.Identifier(organizationId, "Organização");
            var patient = Rules.Identifier(patientId, "Paciente");
            var actor = Rules.Text(actorId, 450, "Utilizador");
            await Db.LockPatientMessagesAsync(org, patient, ct);
            // Atomic upsert inside the caller's transaction avoids stale-version or 23505 races with concurrent updates.
            await Db.Database.ExecuteSqlInterpolatedAsync(
                $"""
                INSERT INTO communications.recipient_preferences
                    ("OrganizationId", "PatientId", "TransactionalSmsAllowed", "TransactionalEmailAllowed",
                     "PromotionalSmsConsent", "PromotionalEmailConsent", "BirthdaySmsAllowed", "UpdatedAt", "UpdatedBy", "Version")
                VALUES ({org}, {patient}, false, false, false, false, false, {at}, {actor}, 2)
                ON CONFLICT ("OrganizationId", "PatientId") DO UPDATE SET
                    "TransactionalSmsAllowed" = false,
                    "TransactionalEmailAllowed" = false,
                    "PromotionalSmsConsent" = false,
                    "PromotionalEmailConsent" = false,
                    "BirthdaySmsAllowed" = false,
                    "UpdatedAt" = EXCLUDED."UpdatedAt",
                    "UpdatedBy" = EXCLUDED."UpdatedBy",
                    "Version" = communications.recipient_preferences."Version" + 1
                """,
                ct
            );
            foreach (
                var entry in Db
                    .ChangeTracker.Entries<CommunicationPreferences>()
                    .Where(x => x.Entity.OrganizationId == org && x.Entity.PatientId == patient)
                    .ToList()
            )
            {
                entry.State = EntityState.Detached;
            }

            return;
        }

        var row = await Db.Set<CommunicationPreferences>()
            .SingleOrDefaultAsync(x => x.OrganizationId == organizationId && x.PatientId == patientId, ct);
        // Without a row, appointment notices would still be allowed: the withdrawal has to be recorded.
        if (row is null)
        {
            row = new CommunicationPreferences(organizationId, patientId);
            Db.Set<CommunicationPreferences>().Add(row);
        }

        row.WithdrawAll(at, actorId);
    }

    public async Task ApplyPromotionalConsentAsync(
        Guid clinicId,
        string actorId,
        Guid organizationId,
        Guid patientId,
        bool? promotionalSms,
        bool? promotionalEmail,
        CancellationToken ct
    )
    {
        if (Db.Database.CurrentTransaction is null)
        {
            throw new InvalidOperationException("O consentimento assinado exige a transação da prova.");
        }

        var org = Rules.Identifier(organizationId, "Organização");
        var patient = Rules.Identifier(patientId, "Paciente");
        var actor = Rules.Text(actorId, 450, "Utilizador");
        var at = clock.GetUtcNow().ToUniversalTime();
        await Db.LockPatientMessagesAsync(org, patient, ct);
        // Row lock first, so the audited "before" is what the upsert replaces.
        await Db.Database.ExecuteSqlInterpolatedAsync(
            $"""
            SELECT 1 FROM communications.recipient_preferences
            WHERE "OrganizationId" = {org} AND "PatientId" = {patient}
            FOR UPDATE
            """,
            ct
        );
        var previous = View(
            await Db.Set<CommunicationPreferences>()
                .AsNoTracking()
                .SingleOrDefaultAsync(x => x.OrganizationId == org && x.PatientId == patient, ct)
        );
        var sms = promotionalSms ?? previous.PromotionalSmsConsent;
        var email = promotionalEmail ?? previous.PromotionalEmailConsent;
        // No effective change: keep Version/UpdatedAt/UpdatedBy untouched, so clients holding the
        // current version are not hit by a false 412 on their next save.
        if (sms == previous.PromotionalSmsConsent && email == previous.PromotionalEmailConsent)
        {
            return;
        }

        // Without a row nothing was refused: transactional and birthday stay allowed, as in the default view.
        await Db.Database.ExecuteSqlInterpolatedAsync(
            $"""
            INSERT INTO communications.recipient_preferences
                ("OrganizationId", "PatientId", "TransactionalSmsAllowed", "TransactionalEmailAllowed",
                 "PromotionalSmsConsent", "PromotionalEmailConsent", "BirthdaySmsAllowed", "UpdatedAt", "UpdatedBy", "Version")
            VALUES ({org}, {patient}, true, true, {sms}, {email}, true, {at}, {actor}, 2)
            ON CONFLICT ("OrganizationId", "PatientId") DO UPDATE SET
                "PromotionalSmsConsent" = EXCLUDED."PromotionalSmsConsent",
                "PromotionalEmailConsent" = EXCLUDED."PromotionalEmailConsent",
                "UpdatedAt" = EXCLUDED."UpdatedAt",
                "UpdatedBy" = EXCLUDED."UpdatedBy",
                "Version" = communications.recipient_preferences."Version" + 1
            """,
            ct
        );
        foreach (
            var entry in Db
                .ChangeTracker.Entries<CommunicationPreferences>()
                .Where(x => x.Entity.OrganizationId == org && x.Entity.PatientId == patient)
                .ToList()
        )
        {
            entry.State = EntityState.Detached;
        }

        AuditPreferenceChanges(
            clinicId,
            actorId,
            patient,
            at,
            [
                ("PromotionalSmsConsent", previous.PromotionalSmsConsent, sms),
                ("PromotionalEmailConsent", previous.PromotionalEmailConsent, email),
            ]
        );
    }

    private void AuditPreferenceChanges(
        Guid clinicId,
        string actorId,
        Guid patientId,
        DateTimeOffset at,
        IEnumerable<(string Name, bool Before, bool After)> changes
    )
    {
        foreach (var (name, _, after) in changes.Where(change => change.Before != change.After))
        {
            Db.Set<AuditEntry>()
                .Add(
                    new AuditEntry(
                        clinicId,
                        actorId,
                        $"Patient.{name}.{(after ? "Granted" : "Revoked")}",
                        patientId,
                        at
                    )
                );
        }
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

    /// <summary>No row yet: nothing refused, no promotional consent, version 1 (the first save creates it).</summary>
    private static PatientCommunicationPreferences View(CommunicationPreferences? x)
    {
        return x is null
            ? new PatientCommunicationPreferences(true, true, false, false, null, null, 1, true)
            : new PatientCommunicationPreferences(
                x.TransactionalSmsAllowed,
                x.TransactionalEmailAllowed,
                x.PromotionalSmsConsent,
                x.PromotionalEmailConsent,
                x.UpdatedAt,
                x.UpdatedBy,
                x.Version,
                x.BirthdaySmsAllowed
            );
    }
}
