using GabineteFlow.Domain.Enums;
using GabineteFlow.Domain.Exceptions;

namespace GabineteFlow.Domain.Entities;

public sealed class Appointment : ClinicEntity
{
    private Appointment() { }

    private Appointment(Guid clinicId)
        : base(clinicId) { }

    public Guid PatientId { get; private set; }
    public Guid OrganizationId { get; private set; }
    public Guid ServiceId { get; private set; }
    public Guid PractitionerId { get; private set; }
    public Guid? StaffOrganizationId { get; private set; }
    public Guid? StaffMemberId { get; private set; }

    public void AssignStaff(Guid organizationId, Guid staffMemberId)
    {
        Rules.Identifier(organizationId, "Organização");
        Rules.Identifier(staffMemberId, "Colaborador");
        if (StaffMemberId.HasValue && (StaffMemberId != staffMemberId || StaffOrganizationId != organizationId))
            throw new DomainException("A identidade do colaborador da marcação não pode ser alterada.");
        StaffOrganizationId = organizationId;
        StaffMemberId = staffMemberId;
    }
    public DateTimeOffset StartsAt { get; private set; }
    public DateTimeOffset EndsAt { get; private set; }
    public decimal ExpectedPrice { get; private set; }
    public string ServiceName { get; private set; } = "";
    public string? AdministrativeNotes { get; private set; }
    public AppointmentStatus Status { get; private set; }
    public int Version { get; private set; } = 1;

    public static Appointment Schedule(
        Guid clinic,
        Patient patient,
        Service service,
        Practitioner practitioner,
        DateTimeOffset start,
        int? duration,
        decimal? price,
        string? notes
    )
    {
        if (
            clinic == Guid.Empty
            || service.ClinicId != clinic
            || practitioner.ClinicId != clinic
        )
            throw new DomainException("Os dados não pertencem ao gabinete.");
        if (!patient.Active || !service.Active || !practitioner.Active)
            throw new DomainException("Paciente, serviço e profissional devem estar ativos.");
        var minutes = duration ?? service.DurationMinutes;
        var amount = price ?? service.Price;
        Rules.Duration(minutes);
        Rules.Price(amount);
        if (notes?.Length > 1000)
            throw new DomainException("Observações administrativas: máximo 1000 caracteres.");
        return new Appointment(clinic)
        {
            OrganizationId = patient.OrganizationId,
            PatientId = patient.Id,
            ServiceId = service.Id,
            PractitionerId = practitioner.Id,
            StartsAt = start.ToUniversalTime(),
            EndsAt = start.ToUniversalTime().AddMinutes(minutes),
            ExpectedPrice = amount,
            ServiceName = service.Name,
            AdministrativeNotes = notes?.Trim(),
            Status = AppointmentStatus.Scheduled,
        };
    }

    public void Transition(AppointmentStatus target, DateTimeOffset now)
    {
        if (Status is not (AppointmentStatus.Scheduled or AppointmentStatus.Confirmed))
            throw new DomainException("A marcação já está num estado final.");
        if (target == AppointmentStatus.Scheduled || target == Status || !Enum.IsDefined(target))
            throw new DomainException("Transição de estado inválida.");
        if (target is AppointmentStatus.Completed or AppointmentStatus.NoShow && now < StartsAt)
            throw new DomainException("A consulta ainda não começou.");
        Status = target;
        Version++;
    }

    public void Reschedule(DateTimeOffset start, int duration)
    {
        if (Status is not (AppointmentStatus.Scheduled or AppointmentStatus.Confirmed))
            throw new DomainException("Só é possível reagendar marcações ativas.");
        Rules.Duration(duration);
        StartsAt = start.ToUniversalTime();
        EndsAt = StartsAt.AddMinutes(duration);
        Status = AppointmentStatus.Scheduled;
        Version++;
    }
}
