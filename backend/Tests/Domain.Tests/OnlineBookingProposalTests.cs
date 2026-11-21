using GabineteFlow.Domain.Entities;
using GabineteFlow.Domain.Enums;
using GabineteFlow.Domain.Exceptions;

namespace GabineteFlow.Domain.Tests;

public sealed class OnlineBookingProposalTests
{
    private static readonly DateTimeOffset Now = new(2030, 5, 1, 9, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset OriginalStart = Now.AddHours(6);

    private static Appointment CreateOnlineRequest(string? ownerId = "portal-owner-1")
    {
        var clinic = Guid.NewGuid();
        var appointment = Appointment.Schedule(
            clinic,
            new Patient(clinic, "Pessoa Fictícia", Now),
            new Service(clinic, "Consulta", 45, 35),
            new Practitioner(clinic, "Profissional"),
            OriginalStart,
            null,
            null,
            null
        );
        appointment.MarkOnlineRequest(Now, ownerId);
        return appointment;
    }

    [Fact]
    public void Proposing_and_replacing_keep_original_time_and_reset_deadline_to_min_24h_or_start()
    {
        var appointment = CreateOnlineRequest();

        // Start is 48h away -> deadline is now + 24h.
        var firstStart = Now.AddHours(48);
        var firstEnd = firstStart.AddMinutes(45);
        appointment.ProposeAlternative(firstStart, firstEnd, Now.AddMinutes(30));

        Assert.Equal(AppointmentProposalStatus.Proposed, appointment.ProposalStatus);
        Assert.Equal(1, appointment.ProposalVersion);
        Assert.Equal(OriginalStart, appointment.StartsAt);
        Assert.Equal(OriginalStart.AddMinutes(45), appointment.EndsAt);
        Assert.Equal(firstStart, appointment.ProposedStartsAt);
        Assert.Equal(firstEnd, appointment.ProposedEndsAt);
        Assert.Equal(Now.AddMinutes(30), appointment.ProposedAt);
        Assert.Equal(Now.AddMinutes(30).AddHours(24), appointment.ProposalExpiresAt);
        Assert.Equal(appointment.ProposalExpiresAt, appointment.EffectiveRequestExpiresAt);
        Assert.Null(appointment.ProposalActor);
        Assert.True(appointment.PendingApproval);
        Assert.Equal(AppointmentStatus.Scheduled, appointment.Status);
        Assert.Equal(2, appointment.Version);

        // Replacing with a start 10h away -> deadline is start, version increments.
        var secondNow = Now.AddHours(2);
        var secondStart = secondNow.AddHours(10);
        var secondEnd = secondStart.AddMinutes(45);
        appointment.ProposeAlternative(secondStart, secondEnd, secondNow);

        Assert.Equal(AppointmentProposalStatus.Proposed, appointment.ProposalStatus);
        Assert.Equal(2, appointment.ProposalVersion);
        Assert.Equal(OriginalStart, appointment.StartsAt);
        Assert.Equal(secondStart, appointment.ProposedStartsAt);
        Assert.Equal(secondEnd, appointment.ProposedEndsAt);
        Assert.Equal(secondNow, appointment.ProposedAt);
        Assert.Equal(secondStart, appointment.ProposalExpiresAt);
        Assert.True(appointment.PendingApproval);
        Assert.Equal(3, appointment.Version);
    }

    [Fact]
    public void Proposing_rejects_anonymous_expired_closed_and_past_slots()
    {
        var anonymous = CreateOnlineRequest(ownerId: null);
        Assert.Throws<ConflictException>(() =>
            anonymous.ProposeAlternative(Now.AddHours(10), Now.AddHours(11), Now)
        );

        var expired = CreateOnlineRequest();
        Assert.Throws<ConflictException>(() =>
            expired.ProposeAlternative(Now.AddHours(10), Now.AddHours(11), OriginalStart)
        );

        var owned = CreateOnlineRequest();
        Assert.Throws<ConflictException>(() =>
            owned.ProposeAlternative(Now.AddMinutes(-5), Now.AddMinutes(40), Now)
        );
        Assert.Throws<DomainException>(() =>
            owned.ProposeAlternative(Now.AddHours(10), Now.AddHours(10), Now)
        );

        owned.ApproveOnlineRequest();
        Assert.Throws<ConflictException>(() =>
            owned.ProposeAlternative(Now.AddHours(10), Now.AddHours(11), Now)
        );
    }

    [Fact]
    public void Accepting_proposal_applies_interval_keeps_scheduled_and_never_authorizes_clinical_access()
    {
        var appointment = CreateOnlineRequest();
        var proposedStart = Now.AddHours(30);
        var proposedEnd = proposedStart.AddMinutes(45);
        appointment.ProposeAlternative(proposedStart, proposedEnd, Now.AddMinutes(15));

        // Original start already passed, but proposal is still within its own deadline.
        var acceptTime = OriginalStart.AddHours(2);
        appointment.AcceptProposal(1, acceptTime);

        Assert.Equal(AppointmentProposalStatus.Accepted, appointment.ProposalStatus);
        Assert.Equal(1, appointment.ProposalVersion);
        Assert.Equal("Patient", appointment.ProposalActor);
        Assert.Equal(proposedStart, appointment.StartsAt);
        Assert.Equal(proposedEnd, appointment.EndsAt);
        Assert.False(appointment.PendingApproval);
        Assert.Equal(AppointmentStatus.Scheduled, appointment.Status);
        Assert.False(appointment.ClinicalAccessAuthorized);
        Assert.Equal(3, appointment.Version);
    }

    [Fact]
    public void Accepting_rejects_superseded_version_expired_and_declined_proposals()
    {
        var appointment = CreateOnlineRequest();
        var firstStart = Now.AddHours(10);
        appointment.ProposeAlternative(firstStart, firstStart.AddMinutes(45), Now);
        var secondStart = Now.AddHours(12);
        appointment.ProposeAlternative(secondStart, secondStart.AddMinutes(45), Now.AddMinutes(5));

        Assert.Throws<ConflictException>(() => appointment.AcceptProposal(1, Now.AddMinutes(10)));
        Assert.Throws<ConflictException>(() => appointment.AcceptProposal(2, secondStart));

        appointment.DeclineProposalByPatient(2, Now.AddMinutes(10));
        Assert.Equal(AppointmentProposalStatus.Declined, appointment.ProposalStatus);
        Assert.Equal("Patient", appointment.ProposalActor);
        Assert.Equal(AppointmentStatus.Cancelled, appointment.Status);
        Assert.False(appointment.PendingApproval);
        Assert.Throws<ConflictException>(() => appointment.AcceptProposal(2, Now.AddMinutes(11)));
    }

    [Fact]
    public void Staff_closing_pending_proposal_marks_declined_by_staff_distinct_from_patient()
    {
        var appointment = CreateOnlineRequest();
        var proposedStart = Now.AddHours(12);
        appointment.ProposeAlternative(proposedStart, proposedStart.AddMinutes(45), Now);

        appointment.Transition(AppointmentStatus.Cancelled, Now.AddMinutes(5));

        Assert.Equal(AppointmentStatus.Cancelled, appointment.Status);
        Assert.False(appointment.PendingApproval);
        Assert.Equal(AppointmentProposalStatus.Declined, appointment.ProposalStatus);
        Assert.Equal("Staff", appointment.ProposalActor);
        Assert.Equal(3, appointment.Version);
    }

    [Fact]
    public void Ordinary_reschedule_is_blocked_for_pending_online_requests()
    {
        var appointment = CreateOnlineRequest();
        Assert.Throws<DomainException>(() => appointment.Reschedule(Now.AddHours(12), 45));

        appointment.ProposeAlternative(Now.AddHours(12), Now.AddHours(12).AddMinutes(45), Now);
        Assert.Throws<DomainException>(() => appointment.Reschedule(Now.AddHours(14), 45));
    }
}
