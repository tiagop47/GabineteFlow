using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Application.Services;
using GabineteFlow.Domain.Exceptions;
using GabineteFlow.Domain.Security;
using GabineteFlow.Scheduling.Abstractions;
using GabineteFlow.Scheduling.SmartScheduling;
using GabineteFlow.Scheduling.SmartScheduling.Matching;
using Moq;

namespace GabineteFlow.Application.Tests.Unitarios;

public sealed class SmartSchedulingTests
{
    private readonly Guid organization = Guid.NewGuid();
    private readonly Guid clinic = Guid.NewGuid();
    private readonly Guid service = Guid.NewGuid();
    private readonly Guid practitioner = Guid.NewGuid();
    private readonly DateTimeOffset now = new(2026, 10, 18, 8, 0, 0, TimeSpan.Zero);

    private static readonly string[] ExpectedOfferStatuses = ["Pending", "Cancelled", "Expired"];

    [Fact]
    public void Missing_license_blocks_matching_before_reading_candidates()
    {
        var context = Context() with { ActiveModules = new HashSet<string> { "Core" } };
        var error = Assert.Throws<SmartSchedulingAccessException>(() =>
            WaitlistMatcher.FindMatches(context, Vacancy(), MustNotReadCandidates(), now)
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
            WaitlistMatcher.FindMatches(context, Vacancy(), MustNotReadCandidates(), now)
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
        var match = Assert.Single(WaitlistMatcher.FindMatches(Context(), Vacancy(), candidates, now));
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
        var match = Assert.Single(WaitlistMatcher.FindMatches(Context(), Vacancy(), [candidate], now));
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
        var matches = WaitlistMatcher.FindMatches(
            Context(),
            Vacancy(),
            [third, duplicate, second, first],
            now,
            2
        );
        Assert.Equal(new[] { first.EntryId, second.EntryId }, matches.Select(match => match.EntryId));
    }

    [Fact]
    public void Expired_vacancy_returns_no_suggestions_and_own_practitioner_scope_is_allowed()
    {
        var context = Context() with { RestrictedPractitionerId = practitioner };
        Assert.Single(WaitlistMatcher.FindMatches(context, Vacancy(), [Candidate()], now));
        Assert.Empty(WaitlistMatcher.FindMatches(context, Vacancy(), [Candidate()], now.AddDays(1)));
    }

    [Fact]
    public void Approval_requires_the_interval_shown_before_a_catalogue_duration_change()
    {
        var candidate = Candidate();
        var displayed = Assert.Single(WaitlistMatcher.FindMatches(Context(), Vacancy(), [candidate], now));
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
            WaitlistMatcher.FindMatches(Context(), Vacancy(), [candidate with { DurationMinutes = 45 }], now)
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
            WaitlistMatcher.FindMatches(Context(), Vacancy(), [Candidate()], now, limit)
        );
    }

    [Theory]
    [InlineData(14)]
    [InlineData(1441)]
    public async Task Offer_rejects_invalid_ttl_before_accessing_the_entry(int ttl)
    {
        var repository = new Mock<ISmartSchedulingRepository>(MockBehavior.Strict);
        var app = OfferService(repository, licensed: true);
        var request = new CreateWaitlistOfferRequest(
            Guid.NewGuid(),
            1,
            now.AddHours(1),
            now.AddHours(2),
            service,
            practitioner,
            null,
            ExpiresInMinutes: ttl
        );
        await Assert.ThrowsAsync<DomainException>(() =>
            app.CreateOfferAsync(new ClinicContext(clinic, "staff"), Guid.NewGuid(), request, default)
        );
        repository.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Every_reception_offer_operation_requires_the_module_before_reading_any_rows()
    {
        var repository = new Mock<ISmartSchedulingRepository>(MockBehavior.Strict);
        var app = OfferService(repository, licensed: false);
        var context = new ClinicContext(clinic, "staff");
        var request = new CreateWaitlistOfferRequest(
            Guid.NewGuid(),
            1,
            now.AddHours(1),
            now.AddHours(2),
            service,
            practitioner,
            null
        );
        await Assert.ThrowsAsync<NotFoundException>(() => app.ListOffersAsync(clinic, null, default));
        await Assert.ThrowsAsync<NotFoundException>(() =>
            app.CreateOfferAsync(context, Guid.NewGuid(), request, default)
        );
        await Assert.ThrowsAsync<NotFoundException>(() =>
            app.CancelOfferAsync(context, Guid.NewGuid(), default)
        );
        repository.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Only_pending_unexpired_summaries_expose_a_reproducible_public_token()
    {
        var repository = new Mock<ISmartSchedulingRepository>();
        var app = OfferService(repository, licensed: true);
        WaitlistOfferDetails Details(int expiry) =>
            new(
                new WaitlistOffer(
                    clinic,
                    organization,
                    Guid.NewGuid(),
                    Guid.NewGuid(),
                    service,
                    practitioner,
                    null,
                    now.AddHours(1),
                    now.AddHours(2),
                    now.AddHours(-2),
                    now.AddMinutes(expiry)
                ),
                "Gabinete",
                "Europe/Lisbon",
                "Consulta",
                "Profissional"
            );
        var current = Details(15);
        var cancelled = Details(15);
        cancelled.Offer.Cancel();
        var elapsed = Details(-1);
        repository
            .Setup(x => x.ListOffersAsync(clinic, null, default, false))
            .ReturnsAsync(new[] { current, cancelled, elapsed });
        var offers = await app.ListOffersAsync(clinic, null, default);
        Assert.Equal(ExpectedOfferStatuses, offers.Select(o => o.Status));
        var token = Assert.IsType<string>(offers[0].PublicToken);
        Assert.True(
            WaitlistOfferToken.TryValidate(token, WaitlistOfferToken.DeriveKey(new byte[32]), out var payload)
        );
        Assert.Equal(current.Offer.Id, payload.OfferId);
        Assert.Equal(clinic, payload.ClinicId);
        Assert.Equal(token, (await app.ListOffersAsync(clinic, null, default))[0].PublicToken);
        Assert.All(offers.Skip(1), o => Assert.Null(o.PublicToken));
    }

    [Fact]
    public async Task Offer_rechecks_the_email_after_creation_and_skips_delivery_when_it_was_removed()
    {
        var repository = new Mock<ISmartSchedulingRepository>(MockBehavior.Strict);
        var notifications = new Mock<IWaitlistOfferNotificationSender>(MockBehavior.Strict);
        var app = OfferService(repository, licensed: true, notifications: notifications.Object);
        var context = new ClinicContext(clinic, "staff");
        var vacancy = Vacancy();
        var vacancyId = Guid.NewGuid();
        var patientId = Guid.NewGuid();
        var entry = new WaitlistEntry(
            clinic,
            organization,
            patientId,
            service,
            practitioner,
            vacancy.StartsAt,
            vacancy.EndsAt,
            now
        );
        var request = new CreateWaitlistOfferRequest(
            vacancyId,
            entry.Version,
            vacancy.StartsAt,
            vacancy.StartsAt.AddMinutes(30),
            service,
            practitioner,
            null,
            SendEmail: true
        );
        repository
            .Setup(x =>
                x.GetVacancyAsync(
                    clinic,
                    vacancyId,
                    It.Is<Guid[]>(ids => ids.SequenceEqual(new[] { practitioner })),
                    default
                )
            )
            .ReturnsAsync(vacancy);
        repository
            .Setup(x => x.ListCandidatesAsync(vacancy, default))
            .ReturnsAsync([
                new WaitlistCandidateDetails(entry, 30, null, "Cliente", null, "old@example.test"),
            ]);
        var created = false;
        WaitlistOffer? persisted = null;
        repository
            .Setup(x =>
                x.CreateOfferAsync(
                    context,
                    entry.Id,
                    entry.Version,
                    It.IsAny<Func<WaitlistEntry, CancellationToken, Task<WaitlistOffer>>>(),
                    default
                )
            )
            .Returns(
                async (
                    ClinicContext _,
                    Guid _,
                    int _,
                    Func<WaitlistEntry, CancellationToken, Task<WaitlistOffer>> create,
                    CancellationToken ct
                ) =>
                {
                    var offer = await create(entry, ct);
                    persisted = offer;
                    created = true;
                    return new WaitlistOfferDetails(
                        offer,
                        "Gabinete",
                        "Europe/Lisbon",
                        "Consulta",
                        "Profissional"
                    );
                }
            );
        repository
            .Setup(x => x.GetActivePatientEmailAsync(clinic, organization, patientId, default))
            .Returns(() =>
            {
                Assert.True(created);
                return Task.FromResult<string?>(null);
            });
        repository
            .Setup(x =>
                x.RecordDeliveryAsync(clinic, It.IsAny<Guid>(), It.IsAny<Action<WaitlistOffer>>(), default)
            )
            .ReturnsAsync(
                (Guid _, Guid id, Action<WaitlistOffer> record, CancellationToken _) =>
                {
                    var offer = Assert.IsType<WaitlistOffer>(persisted);
                    Assert.Equal(offer.Id, id);
                    record(offer);
                    return offer;
                }
            );

        var result = await app.CreateOfferAsync(context, entry.Id, request, default);

        Assert.Equal("NoEmail", result.EmailDeliveryStatus);
        Assert.Null(result.EmailSentAtUtc);
        repository.Verify(
            x => x.GetActivePatientEmailAsync(clinic, organization, patientId, default),
            Times.Once
        );
        notifications.VerifyNoOtherCalls();
    }

    private SmartSchedulingService OfferService(
        Mock<ISmartSchedulingRepository> repository,
        bool licensed,
        IWaitlistOfferNotificationSender? notifications = null
    )
    {
        var catalog = new Mock<IWorkspaceCatalogRepository>();
        catalog.Setup(x => x.GetOrganizationIdAsync(clinic, default)).ReturnsAsync(organization);
        catalog
            .Setup(x => x.ListPractitionersAsync(clinic, default))
            .ReturnsAsync([new PractitionerView(practitioner, clinic, "Profissional", true)]);
        var modules = new Mock<IOrganizationModules>();
        modules
            .Setup(x => x.HasModuleAsync(organization, SmartSchedulingModule.Code, default))
            .ReturnsAsync(licensed);
        var clock = new Mock<TimeProvider>();
        clock.Setup(x => x.GetUtcNow()).Returns(now);
        return new SmartSchedulingService(
            repository.Object,
            Mock.Of<IAppointmentApplication>(),
            catalog.Object,
            clock.Object,
            modules.Object,
            new AppointmentConfirmationOptions(new byte[32], null),
            notifications ?? Mock.Of<IWaitlistOfferNotificationSender>()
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
