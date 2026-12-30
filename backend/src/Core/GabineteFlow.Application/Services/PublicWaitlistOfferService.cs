using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Domain;
using GabineteFlow.Domain.Enums;
using GabineteFlow.Domain.Exceptions;
using GabineteFlow.Domain.Security;
using GabineteFlow.Scheduling.Abstractions;
using GabineteFlow.Scheduling.SmartScheduling;

namespace GabineteFlow.Application.Services;

public sealed class PublicWaitlistOfferService(
    IPublicWaitlistOfferRepository repository,
    IAppointmentApplication appointments,
    IOrganizationModules modules,
    AppointmentConfirmationOptions signing,
    TimeProvider clock
) : IPublicWaitlistOfferService
{
    private readonly byte[] offerKey = WaitlistOfferToken.DeriveKey(signing.SigningKey);

    public async Task<PublicWaitlistOfferView> GetAsync(string token, CancellationToken ct)
    {
        var target = await repository.GetAsync(Authenticate(token), ct);
        var licensed = await modules.HasModuleAsync(
            target.Details.Offer.OrganizationId,
            SmartSchedulingModule.Code,
            ct
        );
        return View(target, canClaim: licensed);
    }

    public async Task<PublicWaitlistOfferActionResult> ClaimAsync(
        string token,
        string? idempotencyKey,
        CancellationToken ct
    )
    {
        var payload = Authenticate(token);
        var key = RequestKey(payload, idempotencyKey, "claim", "claim");
        return Result(await repository.ClaimAsync(payload, key, ScheduleAsync, ct));
    }

    public async Task<PublicWaitlistOfferActionResult> DeclineAsync(
        string token,
        bool removeFromWaitlist,
        string? idempotencyKey,
        CancellationToken ct
    )
    {
        var payload = Authenticate(token);
        var key = RequestKey(payload, idempotencyKey, "decline", $"decline:{removeFromWaitlist}");
        return Result(await repository.DeclineAsync(payload, removeFromWaitlist, key, ct));
    }

    private async Task<CreatedAppointment> ScheduleAsync(
        WaitlistOffer offer,
        WaitlistEntry entry,
        CancellationToken ct
    )
    {
        if (!await modules.HasModuleAsync(offer.OrganizationId, SmartSchedulingModule.Code, ct))
        {
            throw new ConflictException(
                "A lista de espera inteligente não está ativa para este gabinete.",
                "SmartSchedulingNotLicensed"
            );
        }

        return await appointments.ScheduleAsync(
            new ClinicContext(offer.ClinicId, "public-client"),
            new ScheduleAppointment(
                entry.PatientId,
                offer.ServiceId,
                offer.PractitionerId,
                offer.StartsAt.ToString("O", CultureInfo.InvariantCulture)
            ),
            $"waitlist-offer:{offer.Id:N}",
            ct
        );
    }

    private WaitlistOfferTokenPayload Authenticate(string token) =>
        WaitlistOfferToken.TryValidate(token, offerKey, out var payload)
            ? payload
            : throw new NotFoundException("Ligação de oferta inválida.");

    private static WaitlistOfferRequestKey? RequestKey(
        WaitlistOfferTokenPayload payload,
        string? key,
        string action,
        string body
    ) =>
        string.IsNullOrWhiteSpace(key)
            ? null
            : new(
                $"public-waitlist:{payload.OfferId:N}:{action}",
                Hash(Rules.Text(key, 100, "Idempotency-Key")),
                Hash(FormattableString.Invariant($"{payload.StartsAtUnixSeconds}:{body}"))
            );

    private static string Hash(string value) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    private PublicWaitlistOfferActionResult Result(WaitlistOfferDecision result) =>
        new(new(View(result.Target, canClaim: true), result.AlreadyApplied), result.IdempotencyReplayed);

    private PublicWaitlistOfferView View(PublicWaitlistOfferTarget target, bool canClaim)
    {
        var details = target.Details;
        var offer = details.Offer;
        var zone = TimeZoneInfo.FindSystemTimeZoneById(details.TimeZone);
        var status = offer.EffectiveStatus(clock.GetUtcNow());
        if (status == "Claimed" && target.Appointment is { } appointment)
        {
            if (appointment.Status == AppointmentStatus.Cancelled)
                status = "Cancelled";
            else if (
                appointment.StartsAt != offer.StartsAt
                || appointment.EndsAt != offer.EndsAt
                || appointment.PractitionerId != offer.PractitionerId
            )
                status = "Expired";
        }

        var actionable = status == "Pending" && target.EntryStatus == "Waiting";
        return new(
            details.ClinicName,
            details.ServiceName,
            details.PractitionerName,
            TimeZoneInfo.ConvertTime(offer.StartsAt, zone),
            TimeZoneInfo.ConvertTime(offer.EndsAt, zone),
            details.TimeZone,
            status,
            TimeZoneInfo.ConvertTime(offer.ExpiresAtUtc, zone),
            target.SlotAvailable,
            canClaim && actionable && target.SlotAvailable,
            actionable,
            target.EntryStatus == "Cancelled"
        );
    }
}
