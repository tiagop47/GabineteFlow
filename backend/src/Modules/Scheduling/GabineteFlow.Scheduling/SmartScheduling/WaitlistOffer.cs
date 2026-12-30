using GabineteFlow.Domain;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Domain.Exceptions;

namespace GabineteFlow.Scheduling.SmartScheduling;

public sealed class WaitlistOffer : ClinicEntity
{
    private WaitlistOffer() { }

    public WaitlistOffer(
        Guid clinicId,
        Guid organizationId,
        Guid waitlistEntryId,
        Guid? vacancyId,
        Guid serviceId,
        Guid practitionerId,
        Guid? equipmentId,
        DateTimeOffset startsAt,
        DateTimeOffset endsAt,
        DateTimeOffset createdAtUtc,
        DateTimeOffset expiresAtUtc
    )
        : base(clinicId)
    {
        OrganizationId = Rules.Identifier(organizationId, "Organização");
        WaitlistEntryId = Rules.Identifier(waitlistEntryId, "Entrada na lista de espera");
        VacancyId = vacancyId is Guid vacancy ? Rules.Identifier(vacancy, "Vaga") : null;
        ServiceId = Rules.Identifier(serviceId, "Serviço");
        PractitionerId = Rules.Identifier(practitionerId, "Profissional");
        EquipmentId = equipmentId is Guid equipment ? Rules.Identifier(equipment, "Equipamento") : null;
        if (endsAt <= startsAt || expiresAtUtc <= createdAtUtc || expiresAtUtc > startsAt)
            throw new DomainException("O horário ou o prazo da oferta é inválido.");

        StartsAt = startsAt.ToUniversalTime();
        EndsAt = endsAt.ToUniversalTime();
        CreatedAtUtc = createdAtUtc.ToUniversalTime();
        ExpiresAtUtc = expiresAtUtc.ToUniversalTime();
    }

    public Guid OrganizationId { get; private set; }
    public Guid WaitlistEntryId { get; private set; }
    public Guid? VacancyId { get; private set; }
    public Guid ServiceId { get; private set; }
    public Guid PractitionerId { get; private set; }
    public Guid? EquipmentId { get; private set; }
    public DateTimeOffset StartsAt { get; private set; }
    public DateTimeOffset EndsAt { get; private set; }
    public string Status { get; private set; } = "Pending";
    public DateTimeOffset CreatedAtUtc { get; private set; }
    public DateTimeOffset ExpiresAtUtc { get; private set; }
    public DateTimeOffset? ClaimedAtUtc { get; private set; }
    public DateTimeOffset? DeclinedAtUtc { get; private set; }
    public Guid? AppointmentId { get; private set; }
    public string EmailDeliveryStatus { get; private set; } = "NotAttempted";
    public DateTimeOffset? EmailSentAtUtc { get; private set; }
    public int Version { get; private set; } = 1;

    public bool HasElapsed(DateTimeOffset now) => now > ExpiresAtUtc || StartsAt <= now;

    public string EffectiveStatus(DateTimeOffset now) =>
        Status == "Pending" && HasElapsed(now) ? "Expired" : Status;

    public void Claim(Guid appointmentId, DateTimeOffset now)
    {
        EnsureAvailable(now);
        AppointmentId = Rules.Identifier(appointmentId, "Marcação");
        ClaimedAtUtc = now.ToUniversalTime();
        Status = "Claimed";
        Version++;
    }

    public void Decline(DateTimeOffset now)
    {
        EnsureAvailable(now);
        DeclinedAtUtc = now.ToUniversalTime();
        Status = "Declined";
        Version++;
    }

    public void Expire(DateTimeOffset now)
    {
        EnsurePending();
        EnsureChronology(now);
        // A competing booking can close the offer before its deadline.
        Status = "Expired";
        Version++;
    }

    public void Cancel()
    {
        EnsurePending();
        Status = "Cancelled";
        Version++;
    }

    // Delivery can finish after the recipient or reception has acted on the offer.
    public void MarkEmailSent(DateTimeOffset now)
    {
        EnsureChronology(now);
        RecordDelivery("Sent");
        EmailSentAtUtc = now.ToUniversalTime();
    }

    public void MarkEmailFailed() => RecordDelivery("Failed");

    public void MarkNoEmail() => RecordDelivery("NoEmail");

    private void RecordDelivery(string status)
    {
        if (EmailDeliveryStatus != "NotAttempted")
            throw new ConflictException("O envio da oferta já foi registado.");
        EmailDeliveryStatus = status;
        Version++;
    }

    private void EnsurePending()
    {
        if (Status != "Pending")
            throw new ConflictException("Esta oferta já não está disponível.");
    }

    private void EnsureChronology(DateTimeOffset now)
    {
        if (now < CreatedAtUtc)
            throw new DomainException("A operação não pode anteceder a criação da oferta.");
    }

    private void EnsureAvailable(DateTimeOffset now)
    {
        EnsurePending();
        EnsureChronology(now);
        if (HasElapsed(now))
            throw new GoneException("Esta oferta de vaga expirou.");
    }
}
