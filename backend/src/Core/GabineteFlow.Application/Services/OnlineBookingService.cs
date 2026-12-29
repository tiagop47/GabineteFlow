using System.Text.RegularExpressions;
using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Domain.Exceptions;
using GabineteFlow.Scheduling.Abstractions;
using GabineteFlow.Scheduling.Services;

namespace GabineteFlow.Application.Services;

/// <summary>Public booking page and its configuration. Public requests reserve no capacity until the reception approves them.
/// The public receipt is replayed independently of availability and later approval.</summary>
public sealed partial class OnlineBookingService(
    OnlineBookingConfigurationService configuration,
    OnlineBookingRequestsService requests,
    OnlineBookingPublicCatalogService publicCatalog
)
{
    public const string Actor = "online-booking";
    public const int MaxPendingPerPhone = 2;
    public const int StepMinutes = 15;

    public OnlineBookingService(
        IOnlineBookingRepository booking,
        IClinicRepository store,
        ISlotRepository slots,
        TimeProvider clock
    )
        : this(
            new OnlineBookingConfigurationService(booking, store),
            new OnlineBookingRequestsService(booking, new AppointmentApplication(store, clock), slots, clock),
            new OnlineBookingPublicCatalogService(
                booking,
                booking,
                new AppointmentApplication(store, clock),
                slots,
                clock
            )
        ) { }

    public Task<OnlineBookingReadiness> GetReadinessAsync(Guid clinic, CancellationToken ct) =>
        configuration.GetReadinessAsync(clinic, ct);

    public Task<OnlineBookingSettingsView?> GetSettingsAsync(Guid clinic, CancellationToken ct) =>
        configuration.GetSettingsAsync(clinic, ct);

    public Task<OnlineBookingSettingsView> SaveSettingsAsync(
        ClinicContext context,
        SaveOnlineBookingSettings request,
        CancellationToken ct
    ) => configuration.SaveSettingsAsync(context, request, ct);

    public Task<PublicProfileView> GetProfileAsync(Guid clinic, CancellationToken ct) =>
        configuration.GetProfileAsync(clinic, ct);

    public Task<PublicProfileView> SaveProfileAsync(
        ClinicContext context,
        SavePublicProfile request,
        CancellationToken ct
    ) => configuration.SaveProfileAsync(context, request, ct);

    public Task<IReadOnlyList<PendingOnlineRequest>> ListPendingAsync(Guid clinic, CancellationToken ct) =>
        requests.ListPendingAsync(clinic, ct);

    public Task<PortalBookingRequests> ListPortalRequestsAsync(
        PublicBookingTarget target,
        string ownerId,
        int page,
        CancellationToken ct
    ) => requests.ListPortalRequestsAsync(target, ownerId, page, ct);

    public Task<PortalPreIntakeView?> GetPortalPreIntakeAsync(
        PublicBookingTarget target,
        string ownerId,
        Guid appointmentId,
        CancellationToken ct
    ) => requests.GetPortalPreIntakeAsync(target, ownerId, appointmentId, ct);

    public Task<PortalPreIntakeView> SavePortalPreIntakeAsync(
        PublicBookingTarget target,
        string ownerId,
        Guid appointmentId,
        SavePortalPreIntakeRequest request,
        CancellationToken ct
    ) => requests.SavePortalPreIntakeAsync(target, ownerId, appointmentId, request, ct);

    public Task<PortalPreIntakeView> RevokePortalPreIntakeAsync(
        PublicBookingTarget target,
        string ownerId,
        Guid appointmentId,
        int? version,
        CancellationToken ct
    ) => requests.RevokePortalPreIntakeAsync(target, ownerId, appointmentId, version, ct);

    public Task<IReadOnlyList<PublicSlot>> GetProposalSlotsAsync(
        Guid clinic,
        Guid appointmentId,
        string date,
        CancellationToken ct
    ) => requests.GetProposalSlotsAsync(clinic, appointmentId, date, ct);

    public Task<PendingOnlineRequest> ProposeAsync(
        ClinicContext context,
        Guid appointmentId,
        int version,
        ProposeOnlineRequest request,
        CancellationToken ct
    ) => requests.ProposeAsync(context, appointmentId, version, request, ct);

    public Task<PortalBookingRequest> AcceptProposalAsync(
        PublicBookingTarget target,
        string ownerId,
        Guid appointmentId,
        int proposalVersion,
        Func<CancellationToken, Task<bool>> isLicensed,
        CancellationToken ct
    ) => requests.AcceptProposalAsync(target, ownerId, appointmentId, proposalVersion, isLicensed, ct);

    public Task<PortalBookingRequest> DeclineProposalAsync(
        PublicBookingTarget target,
        string ownerId,
        Guid appointmentId,
        int proposalVersion,
        Func<CancellationToken, Task<bool>> isLicensed,
        CancellationToken ct
    ) => requests.DeclineProposalAsync(target, ownerId, appointmentId, proposalVersion, isLicensed, ct);

    public Task<AppointmentView> ApproveAsync(
        ClinicContext context,
        Guid id,
        int version,
        Guid? existingPatientId,
        CancellationToken ct
    ) => requests.ApproveAsync(context, id, version, existingPatientId, ct);

    public Task<PublicBookingPage> GetPageAsync(PublicBookingTarget target, CancellationToken ct) =>
        publicCatalog.GetPageAsync(target, ct);

    public Task<PublicHomePage> GetHomeAsync(PublicBookingTarget target, string slug, CancellationToken ct) =>
        publicCatalog.GetHomeAsync(target, slug, ct);

    public Task<PublicBookingPrivacy> GetPrivacyAsync(PublicBookingTarget target, CancellationToken ct) =>
        publicCatalog.GetPrivacyAsync(target, ct);

    public Task<bool> IsPublicPractitionerPhotoVisibleAsync(
        PublicBookingTarget target,
        Guid practitionerId,
        CancellationToken ct
    ) => publicCatalog.IsPublicPractitionerPhotoVisibleAsync(target, practitionerId, ct);

    public Task<bool> IsPublicEquipmentPhotoVisibleAsync(
        PublicBookingTarget target,
        Guid equipmentId,
        CancellationToken ct
    ) => publicCatalog.IsPublicEquipmentPhotoVisibleAsync(target, equipmentId, ct);

    public Task<IReadOnlyList<PublicSlot>> GetSlotsAsync(
        PublicBookingTarget target,
        Guid serviceId,
        Guid? practitionerId,
        string date,
        CancellationToken ct
    ) => publicCatalog.GetSlotsAsync(target, serviceId, practitionerId, date, ct);

    public Task<IReadOnlyList<PublicEquipmentAvailability>> GetEquipmentAvailabilityAsync(
        PublicBookingTarget target,
        CancellationToken ct
    ) => publicCatalog.GetEquipmentAvailabilityAsync(target, ct);

    public Task<OnlineBookingReceipt> RequestAsync(
        PublicBookingTarget target,
        OnlineBookingRequest request,
        string key,
        CancellationToken ct,
        string? portalOwnerId = null
    ) => publicCatalog.RequestAsync(target, request, key, ct, portalOwnerId);

    public static string NormalizePhone(string? value)
    {
        var text = Regex.Replace(value ?? "", @"[\s().-]", "");
        if (!PhonePattern().IsMatch(text))
            throw new DomainException("Indique um telemóvel válido (9 dígitos, ou com indicativo +351).");
        return text;
    }

    [GeneratedRegex(@"^(\+[1-9][0-9]{8,14}|[0-9]{9})$")]
    private static partial Regex PhonePattern();
}
