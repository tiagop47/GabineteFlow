using GabineteFlow.Domain;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Domain.Exceptions;

namespace GabineteFlow.Scheduling.SmartScheduling;

/// <summary>A request to be contacted and booked by reception, never an automatic reservation.</summary>
public sealed class WaitlistEntry : ClinicEntity
{
    private WaitlistEntry() { }

    public WaitlistEntry(
        Guid clinic,
        Guid organization,
        Guid patient,
        Guid service,
        Guid? preferredPractitioner,
        DateTimeOffset earliest,
        DateTimeOffset latest,
        DateTimeOffset now
    )
        : base(clinic)
    {
        OrganizationId = Rules.Identifier(organization, "Organização");
        PatientId = Rules.Identifier(patient, "Cliente");
        ServiceId = Rules.Identifier(service, "Serviço");
        if (preferredPractitioner.HasValue)
        {
            Rules.Identifier(preferredPractitioner.Value, "Profissional");
        }

        if (earliest < now || latest <= earliest || latest - earliest > TimeSpan.FromDays(90))
        {
            throw new DomainException("Indique um intervalo futuro de disponibilidade até 90 dias.");
        }

        PreferredPractitionerId = preferredPractitioner;
        EarliestStart = earliest.ToUniversalTime();
        LatestEnd = latest.ToUniversalTime();
        RequestedAt = now.ToUniversalTime();
    }

    public Guid OrganizationId { get; private set; }
    public Guid PatientId { get; private set; }
    public Guid ServiceId { get; private set; }
    public Guid? PreferredPractitionerId { get; private set; }
    public DateTimeOffset EarliestStart { get; private set; }
    public DateTimeOffset LatestEnd { get; private set; }
    public DateTimeOffset RequestedAt { get; private set; }
    public string Status { get; private set; } = "Waiting";
    public int Version { get; private set; } = 1;
    public Guid? AppointmentId { get; private set; }

    public void Book(Guid appointmentId)
    {
        EnsureWaiting();
        AppointmentId = Rules.Identifier(appointmentId, "Marcação");
        Status = "Booked";
        Version++;
    }

    public void Cancel()
    {
        EnsureWaiting();
        Status = "Cancelled";
        Version++;
    }

    private void EnsureWaiting()
    {
        if (Status != "Waiting")
        {
            throw new ConflictException("Esta entrada já foi tratada. Atualize a lista.");
        }
    }
}
