using GabineteFlow.Domain.Exceptions;
using GabineteFlow.Scheduling.SmartScheduling;
using GabineteFlow.Scheduling.SmartScheduling.Matching;

namespace GabineteFlow.Application.Tests.Unitarios;

public sealed class SmartSchedulingTests
{
    private readonly WaitlistMatcher matcher = new();
    private readonly Guid organization = Guid.NewGuid();
    private readonly Guid clinic = Guid.NewGuid();
    private readonly Guid service = Guid.NewGuid();
    private readonly Guid practitioner = Guid.NewGuid();
    private readonly DateTimeOffset now = new(2026, 10, 18, 8, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Missing_license_blocks_matching_before_reading_candidates()
    {
        var context = Context() with { ActiveModules = new HashSet<string> { "Core" } };
        var error = Assert.Throws<SmartSchedulingAccessException>(() =>
            matcher.FindMatches(context, Vacancy(), MustNotReadCandidates(), now)
        );
        Assert.Equal("ModuleNotLicensed", error.Code);
    }

    [Theory]
    [InlineData("organization")]
    [InlineData("clinic")]
    [InlineData("practitioner")]
    public void A_company_license_does_not_bypass_organization_workspace_or_employee_scope(string restriction)
    {
        var context = Context();
        context = restriction switch
        {
            "organization" => context with { OrganizationId = Guid.NewGuid() },
            "clinic" => context with { AuthorizedClinicIds = new HashSet<Guid> { Guid.NewGuid() } },
            _ => context with { RestrictedPractitionerId = Guid.NewGuid() },
        };
        var error = Assert.Throws<SmartSchedulingAccessException>(() =>
            matcher.FindMatches(context, Vacancy(), MustNotReadCandidates(), now)
        );
        Assert.Equal("AgendaAccessDenied", error.Code);
    }

    [Fact]
    public void Only_compatible_active_candidates_from_the_same_organization_are_suggested()
    {
        var valid = Candidate();
        var candidates = new[]
        {
            valid,
            Candidate() with
            {
                OrganizationId = Guid.NewGuid(),
            },
            Candidate() with
            {
                Active = false,
            },
            Candidate() with
            {
                RequestedAt = now.AddMinutes(1),
            },
            Candidate() with
            {
                ServiceId = Guid.NewGuid(),
            },
            Candidate() with
            {
                AcceptedClinicIds = new HashSet<Guid> { Guid.NewGuid() },
            },
            Candidate() with
            {
                PreferredPractitionerId = Guid.NewGuid(),
            },
            Candidate() with
            {
                DurationMinutes = 90,
            },
            Candidate() with
            {
                Availability = [new AvailabilityWindow(now.AddHours(2), now.AddHours(3))],
            },
        };
        var match = Assert.Single(matcher.FindMatches(Context(), Vacancy(), candidates, now));
        Assert.Equal(valid.PatientId, match.PatientId);
        Assert.Equal(now.AddHours(1), match.StartsAt);
        Assert.Equal(now.AddHours(1).AddMinutes(30), match.EndsAt);
    }

    [Fact]
    public void Intersects_availability_using_instants_and_returns_the_earliest_fitting_window()
    {
        var candidate = Candidate() with
        {
            Availability =
            [
                new AvailabilityWindow(now.AddHours(1).AddMinutes(30), now.AddHours(2)),
                new AvailabilityWindow(
                    now.AddHours(1).AddMinutes(10).ToOffset(TimeSpan.FromHours(1)),
                    now.AddHours(2)
                ),
            ],
        };
        var match = Assert.Single(matcher.FindMatches(Context(), Vacancy(), [candidate], now));
        Assert.Equal(now.AddHours(1).AddMinutes(10), match.StartsAt);
        Assert.Equal(now.AddHours(1).AddMinutes(40), match.EndsAt);
    }

    [Fact]
    public void Prioritizes_oldest_request_and_returns_each_patient_only_once_before_applying_limit()
    {
        var first = Candidate() with { RequestedAt = now.AddDays(-4) };
        var duplicate = Candidate() with { PatientId = first.PatientId, RequestedAt = now.AddDays(-1) };
        var second = Candidate() with { RequestedAt = now.AddDays(-3) };
        var third = Candidate() with { RequestedAt = now.AddDays(-2) };
        var matches = matcher.FindMatches(Context(), Vacancy(), [third, duplicate, second, first], now, 2);
        Assert.Equal(new[] { first.EntryId, second.EntryId }, matches.Select(match => match.EntryId));
    }

    [Fact]
    public void Expired_vacancy_returns_no_suggestions_and_own_practitioner_scope_is_allowed()
    {
        var context = Context() with { RestrictedPractitionerId = practitioner };
        Assert.Single(matcher.FindMatches(context, Vacancy(), [Candidate()], now));
        Assert.Empty(matcher.FindMatches(context, Vacancy(), [Candidate()], now.AddDays(1)));
    }

    [Fact]
    public void Approval_requires_the_interval_shown_before_a_catalogue_duration_change()
    {
        var candidate = Candidate();
        var displayed = Assert.Single(matcher.FindMatches(Context(), Vacancy(), [candidate], now));
        var approval = new ApproveWaitlistSuggestion(
            Guid.NewGuid(),
            1,
            displayed.StartsAt,
            displayed.EndsAt,
            service,
            practitioner,
            null
        );
        approval.EnsureMatches(
            displayed.StartsAt.ToOffset(TimeSpan.FromHours(1)),
            displayed.EndsAt,
            service,
            practitioner,
            null
        );
        var recomputed = Assert.Single(
            matcher.FindMatches(Context(), Vacancy(), [candidate with { DurationMinutes = 45 }], now)
        );
        Assert.Equal(displayed.StartsAt, recomputed.StartsAt);
        Assert.Throws<ConflictException>(() =>
            approval.EnsureMatches(recomputed.StartsAt, recomputed.EndsAt, service, practitioner, null)
        );
    }

    [Theory]
    [InlineData("service")]
    [InlineData("practitioner")]
    [InlineData("equipment")]
    public void Approval_rejects_a_changed_resource_even_when_the_interval_matches(string resource)
    {
        var startsAt = now.AddHours(1);
        var endsAt = startsAt.AddMinutes(30);
        var approval = new ApproveWaitlistSuggestion(
            Guid.NewGuid(),
            1,
            startsAt,
            endsAt,
            service,
            practitioner,
            null
        );
        Assert.Throws<ConflictException>(() =>
            approval.EnsureMatches(
                startsAt,
                endsAt,
                resource == "service" ? Guid.NewGuid() : service,
                resource == "practitioner" ? Guid.NewGuid() : practitioner,
                resource == "equipment" ? Guid.NewGuid() : null
            )
        );
    }

    [Theory]
    [InlineData(0)]
    [InlineData(101)]
    public void Limits_are_bounded(int limit)
    {
        Assert.Throws<DomainException>(() =>
            matcher.FindMatches(Context(), Vacancy(), [Candidate()], now, limit)
        );
    }

    private SmartSchedulingContext Context()
    {
        return new SmartSchedulingContext(
            organization,
            new HashSet<Guid> { clinic },
            new HashSet<string> { SmartSchedulingModule.Code }
        );
    }

    private AppointmentVacancy Vacancy()
    {
        return new AppointmentVacancy(
            organization,
            clinic,
            service,
            practitioner,
            now.AddHours(1),
            now.AddHours(2)
        );
    }

    private WaitlistCandidate Candidate()
    {
        return new WaitlistCandidate(
            Guid.NewGuid(),
            organization,
            Guid.NewGuid(),
            service,
            30,
            new HashSet<Guid> { clinic },
            null,
            [new AvailabilityWindow(now, now.AddDays(1))],
            now.AddDays(-1)
        );
    }

    private static IEnumerable<WaitlistCandidate> MustNotReadCandidates()
    {
        return Enumerable
            .Range(0, 1)
            .Select<int, WaitlistCandidate>(_ =>
                throw new InvalidOperationException("Access must be checked before reading candidates.")
            );
    }
}
