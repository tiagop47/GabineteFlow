using GabineteFlow.Domain.Enums;
using GabineteFlow.Domain.Exceptions;

namespace GabineteFlow.Domain.Entities;

public sealed class Appointment : ClinicEntity
{
    private Appointment() { }

    private Appointment(Guid clinicId)
        : base(clinicId) { }

    public Guid PatientId { get; private set; }
    public Patient Patient { get; private set; } = null!;
    public Guid OrganizationId { get; private set; }
    public Guid ServiceId { get; private set; }
    public Guid PractitionerId { get; private set; }
    public Practitioner Practitioner { get; private set; } = null!;

    /// <summary>Copied from the service at booking time; later service changes do not move existing bookings.</summary>
    public Guid? EquipmentId { get; private set; }

    public bool BlocksPractitioner { get; private set; } = true;
    public DateTimeOffset? EquipmentBusyUntilUtc { get; private set; }
    public Guid? StaffOrganizationId { get; private set; }
    public Guid? StaffMemberId { get; private set; }

    public DateTimeOffset StartsAt { get; private set; }
    public DateTimeOffset EndsAt { get; private set; }
    public decimal ExpectedPrice { get; private set; }
    public string ServiceName { get; private set; } = "";
    public string? AdministrativeNotes { get; private set; }
    public DateTimeOffset? RescheduleRequestedAtUtc { get; private set; }
    public string? RescheduleRequestNote { get; private set; }
    public AppointmentStatus Status { get; private set; }
    public int Version { get; private set; } = 1;
    public bool ClinicalAccessAuthorized { get; private set; }

    public bool PaymentRecorded { get; private set; }

    public string Attendance { get; private set; } = "Expected";

    /// <summary>"Staff" (created in the app) or "Online" (public booking page).</summary>
    public string Origin { get; private set; } = "Staff";

    public DateTimeOffset? OnlineRequestExpiresAt { get; private set; }
    public string? PortalRequestOwnerId { get; private set; }
    public AppointmentProposalStatus ProposalStatus { get; private set; } = AppointmentProposalStatus.None;
    public int ProposalVersion { get; private set; }
    public DateTimeOffset? ProposedStartsAt { get; private set; }
    public DateTimeOffset? ProposedEndsAt { get; private set; }
    public DateTimeOffset? ProposedAt { get; private set; }
    public DateTimeOffset? ProposalExpiresAt { get; private set; }

    /// <summary>"Patient" or "Staff" when a proposal is decided; distinguishes owner decline from staff closure.</summary>
    public string? ProposalActor { get; private set; }

    /// <summary>Unverified request: it reserves no slot until reception approval.</summary>
    public bool PendingApproval { get; private set; }

    public DateTimeOffset? EffectiveRequestExpiresAt =>
        ResolveEffectiveRequestExpiresAt(ProposalStatus, ProposalExpiresAt, OnlineRequestExpiresAt);

    public void AssignStaff(Guid organizationId, Guid staffMemberId)
    {
        Rules.Identifier(organizationId, "Organização");
        Rules.Identifier(staffMemberId, "Colaborador");
        if (
            StaffMemberId.HasValue
            && (StaffMemberId != staffMemberId || StaffOrganizationId != organizationId)
        )
        {
            throw new DomainException("A identidade do colaborador da marcação não pode ser alterada.");
        }

        StaffOrganizationId = organizationId;
        StaffMemberId = staffMemberId;
    }

    public void AuthorizeClinicalAccess(bool initial = false)
    {
        if (PendingApproval || Status == AppointmentStatus.Cancelled)
        {
            throw new DomainException("Autorize apenas uma marcação aceite e não cancelada.");
        }

        if (ClinicalAccessAuthorized)
        {
            throw new DomainException("O acesso clínico já está autorizado.");
        }

        ClinicalAccessAuthorized = true;
        if (!initial)
        {
            Version++;
        }
    }

    public void SettleFree(DateTimeOffset now)
    {
        if (PaymentRecorded)
        {
            throw new DomainException("Esta marcação já tem a liquidação registada.");
        }

        if (ExpectedPrice != 0m)
        {
            throw new DomainException(
                "Apenas marcações com valor previsto de 0,00 € podem ser liquidadas como gratuitas."
            );
        }

        if (Status == AppointmentStatus.Cancelled)
        {
            throw new DomainException("Não é possível liquidar uma marcação cancelada.");
        }

        if (PendingApproval)
        {
            throw new DomainException("Aceite primeiro o pedido online.");
        }

        PaymentRecorded = true;
        Version++;
    }

    public void ClearRecordedPayment()
    {
        PaymentRecorded = false;
    }

    public static bool HasPortalRequestOwner(string? portalRequestOwnerId)
    {
        return !string.IsNullOrWhiteSpace(portalRequestOwnerId);
    }

    public static DateTimeOffset? ResolveProposalOfferExpiresAt(
        AppointmentProposalStatus proposalStatus,
        DateTimeOffset? proposalExpiresAt,
        DateTimeOffset? onlineRequestExpiresAt
    )
    {
        return proposalStatus == AppointmentProposalStatus.Expired
            ? null
            : ResolveEffectiveRequestExpiresAt(proposalStatus, proposalExpiresAt, onlineRequestExpiresAt);
    }

    private static DateTimeOffset? ResolveEffectiveRequestExpiresAt(
        AppointmentProposalStatus proposalStatus,
        DateTimeOffset? proposalExpiresAt,
        DateTimeOffset? onlineRequestExpiresAt
    )
    {
        return proposalStatus == AppointmentProposalStatus.Proposed && proposalExpiresAt.HasValue
            ? proposalExpiresAt
            : onlineRequestExpiresAt;
    }

    public void MarkOnlineRequest(DateTimeOffset? now = null, string? portalOwnerId = null)
    {
        if (Version != 1 || Status != AppointmentStatus.Scheduled)
        {
            throw new DomainException("Só uma marcação nova pode ser um pedido online.");
        }

        Origin = "Online";
        PortalRequestOwnerId = portalOwnerId;
        PendingApproval = true;
        var expires = (now ?? DateTimeOffset.UtcNow).AddHours(24);
        OnlineRequestExpiresAt = expires < StartsAt ? expires : StartsAt;
    }

    public void ProposeAlternative(
        DateTimeOffset proposedStart,
        DateTimeOffset proposedEnd,
        DateTimeOffset now
    )
    {
        if (Origin != "Online" || !PendingApproval || Status != AppointmentStatus.Scheduled)
        {
            throw new ConflictException("Este pedido já não aceita contrapropostas.");
        }

        if (!HasPortalRequestOwner(PortalRequestOwnerId))
        {
            throw new ConflictException(
                "Apenas pedidos associados à Área de cliente aceitam contrapropostas."
            );
        }

        var utcStart = proposedStart.ToUniversalTime();
        var utcEnd = proposedEnd.ToUniversalTime();
        var utcNow = now.ToUniversalTime();
        if (utcEnd <= utcStart)
        {
            throw new DomainException("O intervalo proposto é inválido.");
        }

        if (utcStart <= utcNow)
        {
            throw new ConflictException("O horário proposto já passou.");
        }

        if (EffectiveRequestExpiresAt is not { } expiresAt || expiresAt <= utcNow)
        {
            throw new ConflictException(
                "Este pedido expirou. Contacte o cliente para combinar outro horário."
            );
        }

        ProposalStatus = AppointmentProposalStatus.Proposed;
        ProposalVersion++;
        ProposedStartsAt = utcStart;
        ProposedEndsAt = utcEnd;
        ProposedAt = utcNow;
        var deadline = utcNow.AddHours(24);
        ProposalExpiresAt = deadline < utcStart ? deadline : utcStart;
        ProposalActor = null;
        Version++;
    }

    public void AcceptProposal(int expectedProposalVersion, DateTimeOffset now)
    {
        if (
            Origin != "Online"
            || !PendingApproval
            || Status != AppointmentStatus.Scheduled
            || ProposalStatus != AppointmentProposalStatus.Proposed
        )
        {
            throw new ConflictException("Esta proposta já não pode ser aceite.");
        }

        if (ProposalVersion != expectedProposalVersion)
        {
            throw new ConflictException("Esta proposta foi substituída por outra mais recente.");
        }

        if (!ProposedStartsAt.HasValue || !ProposedEndsAt.HasValue || !ProposalExpiresAt.HasValue)
        {
            throw new ConflictException("Esta proposta já não pode ser aceite.");
        }

        var utcNow = now.ToUniversalTime();
        if (ProposalExpiresAt.Value <= utcNow || ProposedStartsAt.Value <= utcNow)
        {
            throw new ConflictException("O prazo desta proposta terminou.");
        }

        StartsAt = ProposedStartsAt.Value;
        MoveEnd(ProposedEndsAt.Value);
        PendingApproval = false;
        Status = AppointmentStatus.Scheduled;
        ProposalStatus = AppointmentProposalStatus.Accepted;
        ProposalActor = "Patient";
        Version++;
    }

    public void DeclineProposalByPatient(int expectedProposalVersion, DateTimeOffset now)
    {
        if (
            Origin != "Online"
            || !PendingApproval
            || Status != AppointmentStatus.Scheduled
            || ProposalStatus != AppointmentProposalStatus.Proposed
        )
        {
            throw new ConflictException("Esta proposta já não pode ser recusada.");
        }

        if (ProposalVersion != expectedProposalVersion)
        {
            throw new ConflictException("Esta proposta foi substituída por outra mais recente.");
        }

        var utcNow = now.ToUniversalTime();
        if (!ProposalExpiresAt.HasValue || ProposalExpiresAt.Value <= utcNow)
        {
            throw new ConflictException("O prazo desta proposta terminou.");
        }

        PendingApproval = false;
        Status = AppointmentStatus.Cancelled;
        ProposalStatus = AppointmentProposalStatus.Declined;
        ProposalActor = "Patient";
        Version++;
    }

    /// <summary>A person chose an existing record for this online request; it is never matched automatically.</summary>
    public void UseExistingPatient(Patient patient)
    {
        if (!PendingApproval || Status != AppointmentStatus.Scheduled)
        {
            throw new DomainException("Esta marcação não é um pedido online por aceitar.");
        }

        if (patient.OrganizationId != OrganizationId)
        {
            throw new NotFoundException();
        }

        if (!patient.Active || patient.IsAnonymized)
        {
            throw new ConflictException("Essa ficha está inativa. Escolha outra.");
        }

        PatientId = patient.Id;
    }

    public void ApproveOnlineRequest()
    {
        if (!PendingApproval || Status != AppointmentStatus.Scheduled)
        {
            throw new DomainException("Esta marcação não é um pedido online por aceitar.");
        }

        if (ProposalStatus == AppointmentProposalStatus.Proposed)
        {
            ProposalStatus = AppointmentProposalStatus.Declined;
            ProposalActor = "Staff";
        }

        PendingApproval = false;
        Version++;
    }

    public void RecordAttendance(string target)
    {
        if (Status is not (AppointmentStatus.Scheduled or AppointmentStatus.Confirmed))
        {
            throw new DomainException("Só é possível registar presença em marcações ativas.");
        }

        if (PendingApproval)
        {
            throw new DomainException("Aceite primeiro o pedido online.");
        }

        if (
            !(Attendance == "Expected" && target == "Arrived")
            && !(Attendance == "Arrived" && target == "InService")
            && !(Attendance == "Arrived" && target == "Expected")
        )
        {
            throw new DomainException("Transição de presença inválida.");
        }

        Attendance = target;
        Version++;
    }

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
        if (clinic == Guid.Empty || service.ClinicId != clinic || practitioner.ClinicId != clinic)
        {
            throw new DomainException("Os dados não pertencem ao gabinete.");
        }

        if (patient.IsArchived)
        {
            throw new ConflictException(
                "O cliente encontra-se arquivado. Reative a ficha antes de criar novas marcações."
            );
        }

        if (!patient.Active || patient.IsAnonymized || !service.Active || !practitioner.Active)
        {
            throw new DomainException("Cliente, serviço e profissional devem estar ativos.");
        }

        var minutes = duration ?? service.DurationMinutes;
        var amount = price ?? service.Price;
        Rules.Duration(minutes);
        Rules.Price(amount);
        if (notes?.Length > 1000)
        {
            throw new DomainException("Observações administrativas: máximo 1000 caracteres.");
        }

        var endsAt = start.ToUniversalTime().AddMinutes(minutes);
        return new Appointment(clinic)
        {
            OrganizationId = patient.OrganizationId,
            PatientId = patient.Id,
            ServiceId = service.Id,
            PractitionerId = practitioner.Id,
            EquipmentId = service.EquipmentId,
            BlocksPractitioner = service.OccupiesPractitioner,
            EquipmentBusyUntilUtc = service.EquipmentId.HasValue ? endsAt : null,
            StartsAt = start.ToUniversalTime(),
            EndsAt = endsAt,
            ExpectedPrice = amount,
            ServiceName = service.Name,
            AdministrativeNotes = notes?.Trim(),
            Status = AppointmentStatus.Scheduled,
        };
    }

    public bool CanRequestRescheduleByClient(DateTimeOffset now) =>
        !PendingApproval
        && Status is AppointmentStatus.Scheduled or AppointmentStatus.Confirmed
        && StartsAt > now;

    public bool ConfirmByClient(DateTimeOffset now)
    {
        if (PendingApproval)
            throw new ConflictException("Esta marcação ainda aguarda aprovação do gabinete.");
        if (Status == AppointmentStatus.Confirmed)
            return false;
        if (Status != AppointmentStatus.Scheduled)
            throw new ConflictException("Esta marcação já não pode ser confirmada.");
        if (StartsAt <= now.ToUniversalTime())
            throw new ConflictException("Esta marcação já passou.");

        Status = AppointmentStatus.Confirmed;
        ClearRescheduleRequest();
        Version++;
        return true;
    }

    public bool RequestRescheduleByClient(string? note, DateTimeOffset now)
    {
        if (PendingApproval)
            throw new ConflictException("Esta marcação ainda aguarda aprovação do gabinete.");
        if (Status is not (AppointmentStatus.Scheduled or AppointmentStatus.Confirmed))
            throw new ConflictException("Esta marcação já não pode ser remarcada.");
        if (StartsAt <= now.ToUniversalTime())
            throw new ConflictException("Esta marcação já passou.");

        var normalizedNote = string.IsNullOrWhiteSpace(note) ? null : note.Trim();
        if (normalizedNote?.Contains('\0') == true)
            throw new DomainException("Nota de remarcação inválida.");
        if (normalizedNote?.Length > 300)
            throw new DomainException("Nota de remarcação: máximo 300 caracteres.");
        if (
            RescheduleRequestedAtUtc.HasValue
            && string.Equals(RescheduleRequestNote, normalizedNote, StringComparison.Ordinal)
        )
            return false;

        RescheduleRequestedAtUtc = now.ToUniversalTime();
        RescheduleRequestNote = normalizedNote;
        Version++;
        return true;
    }

    private void ClearRescheduleRequest()
    {
        RescheduleRequestedAtUtc = null;
        RescheduleRequestNote = null;
    }

    public void Transition(AppointmentStatus target, DateTimeOffset now)
    {
        if (Status is not (AppointmentStatus.Scheduled or AppointmentStatus.Confirmed))
        {
            throw new DomainException("A marcação já está num estado final.");
        }

        if (target == AppointmentStatus.Scheduled || target == Status || !Enum.IsDefined(target))
        {
            throw new DomainException("Transição de estado inválida.");
        }

        if (target is AppointmentStatus.Completed or AppointmentStatus.NoShow && now < StartsAt)
        {
            throw new DomainException("A marcação ainda não começou.");
        }

        // A pending online request can only be cancelled (declined); anything else needs acceptance first.
        if (PendingApproval && target != AppointmentStatus.Cancelled)
        {
            throw new DomainException("Aceite primeiro o pedido online.");
        }

        if (target == AppointmentStatus.Completed)
        {
            if (now == StartsAt)
            {
                throw new DomainException("A marcação tem de ter uma duração positiva.");
            }

            if (now < EndsAt)
            {
                MoveEnd(now.ToUniversalTime());
            }
        }

        if (
            PendingApproval
            && target == AppointmentStatus.Cancelled
            && ProposalStatus == AppointmentProposalStatus.Proposed
        )
        {
            ProposalStatus = AppointmentProposalStatus.Declined;
            ProposalActor = "Staff";
        }

        PendingApproval = false;
        Status = target;
        if (target is AppointmentStatus.Cancelled or AppointmentStatus.Completed or AppointmentStatus.NoShow)
            ClearRescheduleRequest();
        Version++;
    }

    public void SetEquipmentCleanup(int minutes)
    {
        EquipmentBusyUntilUtc = EquipmentId.HasValue
            ? EndsAt.AddMinutes(Equipment.ValidateCleanupMinutes(minutes))
            : null;
    }

    private void MoveEnd(DateTimeOffset end)
    {
        if (EquipmentBusyUntilUtc is DateTimeOffset busyUntil)
        {
            EquipmentBusyUntilUtc = end + (busyUntil - EndsAt);
        }

        EndsAt = end;
    }

    public void Reschedule(
        DateTimeOffset start,
        int duration,
        Practitioner? practitioner = null,
        StaffMember? staff = null
    )
    {
        if (Status is not (AppointmentStatus.Scheduled or AppointmentStatus.Confirmed))
        {
            throw new DomainException("Só é possível reagendar marcações ativas.");
        }

        if (PendingApproval)
        {
            throw new DomainException("Aceite primeiro o pedido online.");
        }

        Rules.Duration(duration);
        if (practitioner is not null && practitioner.Id != PractitionerId)
        {
            if (practitioner.ClinicId != ClinicId)
            {
                throw new DomainException("O profissional não pertence ao gabinete.");
            }

            if (!practitioner.Active)
            {
                throw new DomainException("O profissional deve estar ativo.");
            }

            if (staff is not null)
            {
                if (staff.OrganizationId != OrganizationId)
                {
                    throw new DomainException("O colaborador não pertence à organização.");
                }

                if (!staff.Active)
                {
                    throw new ConflictException("O colaborador está inativo.");
                }

                StaffOrganizationId = staff.OrganizationId;
                StaffMemberId = staff.Id;
            }
            else
            {
                StaffOrganizationId = null;
                StaffMemberId = null;
            }

            PractitionerId = practitioner.Id;
        }

        StartsAt = start.ToUniversalTime();
        MoveEnd(StartsAt.AddMinutes(duration));
        Status = AppointmentStatus.Scheduled;
        ClearRescheduleRequest();
        Attendance = "Expected";
        Version++;
    }
}
