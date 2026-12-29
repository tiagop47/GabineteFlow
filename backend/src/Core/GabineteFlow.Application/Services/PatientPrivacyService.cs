using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Domain.Enums;
using GabineteFlow.Domain.Exceptions;
using GabineteFlow.Scheduling.Abstractions;

namespace GabineteFlow.Application.Services;

/// <summary>
///     Audited clinical access, export and removal of direct identifiers and linked message copies.
///     Clinical/financial history is retained; identifying free text and older backups require separate review.
/// </summary>
public sealed class PatientPrivacyService(
    IPatientApplicationService patients,
    IClinicalRecordsApplicationService clinicalRecords,
    IPatientPrivacyRepository store,
    IPatientContactPreferencesPort preferences,
    TimeProvider clock,
    AgendaAccessContext access,
    ISalesRepository sales,
    ISessionPacksRepository packs,
    ISigningRequestService? signatures = null
)
{
    public const string AnonymizedName = "Cliente anonimizado";

    public PatientPrivacyService(
        IClinicApplicationService clinic,
        IPatientPrivacyRepository store,
        IPatientContactPreferencesPort preferences,
        TimeProvider clock,
        AgendaAccessContext access,
        ISalesRepository sales,
        ISessionPacksRepository packs,
        IDocumentSigningService? signatures = null
    )
        : this(clinic, clinic, store, preferences, clock, access, sales, packs, signatures) { }

    // Authorizations live in the communications module; the patient is resolved here with the clinic's own scope.
    public async Task<PatientContactPreferencesView> GetCommunicationPreferencesAsync(
        ClinicContext context,
        Guid patientId,
        CancellationToken ct
    )
    {
        var patient = await patients.GetPatientAsync(context.ClinicId, patientId, ct);
        return await preferences.GetAsync(patient.OrganizationId, patientId, ct);
    }

    public async Task<PatientContactPreferencesView> UpdateCommunicationPreferencesAsync(
        ClinicContext context,
        Guid patientId,
        UpdatePatientContactPreferencesRequest request,
        CancellationToken ct
    )
    {
        var patient = await patients.GetPatientAsync(context.ClinicId, patientId, ct);
        return await preferences.UpdateAsync(
            context.ClinicId,
            context.ActorId,
            patient.OrganizationId,
            patientId,
            request,
            ct
        );
    }

    /// <summary>
    ///     Admins see every record. A practitioner (scope set by EmployeeAccessFilter) sees only patients with
    ///     a non-cancelled appointment authorized by reception/admin, other practitioners' confidential records excluded.
    /// </summary>
    public async Task<IReadOnlyList<ClinicalRecordView>> ClinicalTimelineAsync(
        ClinicContext context,
        Guid patientId,
        bool admin,
        CancellationToken ct
    )
    {
        var own = await OwnPractitionerAsync(context, patientId, admin, ct);
        var records = await clinicalRecords.GetPatientClinicalTimelineAsync(context, patientId, ct);
        await store.AuditAsync(context, "ClinicalRecord.Viewed", patientId, ct);
        return own is null
            ? records
            : records.Where(r => !r.IsConfidential || r.PractitionerId == own).ToList();
    }

    public async Task<ClinicalRecordView> AddClinicalRecordAsync(
        ClinicContext context,
        Guid patientId,
        CreateClinicalRecord request,
        bool admin,
        string? idempotencyKey,
        CancellationToken ct
    )
    {
        var own = await OwnPractitionerAsync(context, patientId, admin, ct);
        if (own is not null && request.PractitionerId != own)
        {
            throw new UnauthorizedAccessException();
        }

        return await clinicalRecords.AddClinicalRecordAsync(context, patientId, request, ct, idempotencyKey);
    }

    public async Task<ClinicalRecordView> UpdateClinicalRecordAsync(
        ClinicContext context,
        Guid patientId,
        Guid recordId,
        UpdateClinicalRecord request,
        bool admin,
        CancellationToken ct
    )
    {
        var own = await OwnPractitionerAsync(context, patientId, admin, ct);
        if (own is not null)
        {
            var existing =
                (
                    await clinicalRecords.GetPatientClinicalTimelineAsync(context, patientId, ct)
                ).SingleOrDefault(r => r.Id == recordId) ?? throw new NotFoundException();
            if (existing.PractitionerId != own)
            {
                throw new UnauthorizedAccessException();
            }
        }

        return await clinicalRecords.UpdateClinicalRecordAsync(context, patientId, recordId, request, ct);
    }

    /// <summary>
    ///     null = unrestricted (Admin). Non-admins without a practitioner scope (mixed roles) are refused;
    ///     a patient the practitioner does not treat is forbidden (403), as every other employee-denied route.
    /// </summary>
    private async Task<Guid?> OwnPractitionerAsync(
        ClinicContext context,
        Guid patientId,
        bool admin,
        CancellationToken ct
    )
    {
        if (admin)
        {
            return null;
        }

        if (!access.OwnAgendaOnly || access.PractitionerId is not { } practitioner)
        {
            throw new UnauthorizedAccessException();
        }

        if (!await store.PractitionerTreatsPatientAsync(context.ClinicId, practitioner, patientId, ct))
        {
            throw new UnauthorizedAccessException();
        }

        return practitioner;
    }

    /// <summary>
    ///     Clinical pre-intake of one appointment. Admin reads in the authorized clinic; a practitioner
    ///     (scope set by EmployeeAccessFilter) only their own non-pending, non-cancelled, clinically authorized
    ///     appointments. Every authorized read is audited; revoked/anonymized/purged states return null (204).
    /// </summary>
    public async Task<ClinicalPreIntakeView?> AppointmentPreIntakeAsync(
        ClinicContext context,
        Guid appointmentId,
        bool admin,
        CancellationToken ct
    )
    {
        var snapshot =
            await store.GetPreIntakeSnapshotAsync(context.ClinicId, appointmentId, ct)
            ?? throw new NotFoundException();
        if (!admin)
        {
            if (!access.OwnAgendaOnly || access.PractitionerId is not { } practitioner)
            {
                throw new UnauthorizedAccessException();
            }

            if (snapshot.PractitionerId != practitioner)
            {
                throw new NotFoundException();
            }

            if (
                snapshot.PendingApproval
                || snapshot.Status == AppointmentStatus.Cancelled
                || !snapshot.ClinicalAccessAuthorized
            )
            {
                throw new UnauthorizedAccessException();
            }
        }

        await store.AuditAsync(context, "PreIntake.Viewed", snapshot.Intake?.Id ?? appointmentId, ct);
        return snapshot.Intake;
    }

    public async Task<PatientExport> ExportAsync(ClinicContext context, Guid patientId, CancellationToken ct)
    {
        var patient = await patients.GetPatientAsync(context.ClinicId, patientId, ct);
        var appointments = new List<PatientAppointmentHistoryItem>();
        for (var page = 1; ; page++)
        {
            var result = await patients.PatientAppointmentHistoryAsync(
                context.ClinicId,
                patientId,
                page,
                100,
                ct
            );
            appointments.AddRange(result.Items);
            if (result.Items.Count == 0 || appointments.Count >= result.TotalCount)
            {
                break;
            }
        }

        var records = await clinicalRecords.GetPatientClinicalTimelineAsync(context, patientId, ct);
        await store.AuditAsync(context, "Patient.Exported", patientId, ct);
        var authorizations = await preferences.GetAsync(patient.OrganizationId, patientId, ct);
        // Purchases, XD contact state and packs cover every clinic the user may read, like the history.
        var clinicIds = await patients.AuthorizedHistoryClinicsAsync(context.ClinicId, ct);
        var purchases = await sales.ExportPatientSalesAsync(clinicIds, patientId, ct);
        var xdContacts = await store.XdContactsAsync(clinicIds, patientId, ct);
        var preIntakes = await patients.ListPatientPreIntakesAsync(context.ClinicId, patientId, ct);
        var sessionPacks = await packs.ListPatientPacksForClinicsAsync(clinicIds, patientId, ct);
        return new PatientExport(
            clock.GetUtcNow(),
            patient,
            appointments,
            records,
            authorizations,
            purchases,
            xdContacts,
            preIntakes,
            sessionPacks,
            signatures is null
                ? []
                : await signatures.ExportPatientAsync(patient.OrganizationId, clinicIds, patientId, ct)
        );
    }

    public async Task AnonymizeAsync(
        ClinicContext context,
        Guid patientId,
        AnonymizePatient request,
        CancellationToken ct
    )
    {
        var patient = await patients.GetPatientAsync(context.ClinicId, patientId, ct);
        if (patient.IsAnonymized)
        {
            // Repeating erasure also clears message copies left by older application versions.
            await store.AnonymizeAsync(context, patient.OrganizationId, patientId, patient.Version, ct);
            return;
        }

        if (
            !string.Equals(
                request.ConfirmName?.Trim(),
                patient.Name,
                StringComparison.CurrentCultureIgnoreCase
            )
        )
        {
            throw new DomainException("Escreva o nome do cliente para confirmar a anonimização.");
        }

        if (
            await store.HasUpcomingAppointmentsAsync(patient.OrganizationId, patientId, clock.GetUtcNow(), ct)
        )
        {
            throw new ConflictException("O cliente tem marcações futuras. Cancele-as antes de anonimizar.");
        }

        await store.AnonymizeAsync(context, patient.OrganizationId, patientId, request.Version, ct);
    }
}
