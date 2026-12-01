using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Application.Services;
using GabineteFlow.Domain.Exceptions;
using GabineteFlow.Scheduling.Abstractions;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace GabineteFlow.Application.Tests.Unitarios;

// A suspended establishment must answer 404 on every public read and booking write, exactly like an
// unknown slug. Portal own-data resolvers stay open so customers keep session, requests, decline and
// consent rights; the in-transaction FOR SHARE recheck covers the suspension race.
public sealed class SuspendedEstablishmentPublicAccessTests
{
    private static readonly Guid Clinic = Guid.NewGuid();
    private static readonly Guid Organization = Guid.NewGuid();
    private const string Slug = "gabinete";

    private static PublicBookingApplicationService Service(
        Mock<IOnlineBookingRepository> booking,
        Mock<IPublicStoreDirectory> stores,
        Mock<IOrganizationModules> modules
    )
    {
        var photos = new OnlineBookingPhotoService(
            new Mock<IOnlineBookingPhotoRepository>(MockBehavior.Strict).Object
        );
        var online = new OnlineBookingService(
            booking.Object,
            new Mock<IClinicRepository>(MockBehavior.Strict).Object,
            new Mock<ISlotRepository>(MockBehavior.Strict).Object,
            TimeProvider.System
        );
        return new(
            booking.Object,
            modules.Object,
            online,
            photos,
            stores.Object,
            NullLogger<PublicBookingApplicationService>.Instance
        );
    }

    private static (
        Mock<IOnlineBookingRepository> Booking,
        Mock<IPublicStoreDirectory> Stores,
        Mock<IOrganizationModules> Modules,
        PublicBookingApplicationService Service
    ) Harness(bool active = false)
    {
        var booking = new Mock<IOnlineBookingRepository>(MockBehavior.Strict);
        var stores = new Mock<IPublicStoreDirectory>(MockBehavior.Strict);
        var modules = new Mock<IOrganizationModules>(MockBehavior.Strict);
        modules
            .Setup(x =>
                x.HasModuleAsync(Organization, OnlineBookingModule.Code, It.IsAny<CancellationToken>())
            )
            .ReturnsAsync(true);
        stores.Setup(x => x.IsActiveAsync(Clinic, It.IsAny<CancellationToken>())).ReturnsAsync(active);
        var target = new PublicBookingTarget(Clinic, Organization);
        booking
            .Setup(x => x.FindEnabledBySlugAsync(Slug, It.IsAny<CancellationToken>()))
            .ReturnsAsync(target);
        booking
            .Setup(x => x.FindPublicPageBySlugAsync(Slug, It.IsAny<CancellationToken>()))
            .ReturnsAsync(target);
        booking
            .Setup(x => x.FindPublicAccessBySlugAsync(Slug, It.IsAny<CancellationToken>()))
            .ReturnsAsync(target);
        booking
            .Setup(x => x.FindPortalAccessBySlugAsync(Slug, It.IsAny<CancellationToken>()))
            .ReturnsAsync(target);
        return (booking, stores, modules, Service(booking, stores, modules));
    }

    [Theory]
    [MemberData(nameof(PublicReads))]
    public async Task Suspended_establishment_answers_not_found_on_every_public_read(
        Func<PublicBookingApplicationService, Task> read
    )
    {
        var (_, _, _, service) = Harness();
        await Assert.ThrowsAsync<NotFoundException>(() => read(service));
    }

    public static TheoryData<Func<PublicBookingApplicationService, Task>> PublicReads()
    {
        var subject = Guid.NewGuid();
        var serviceId = Guid.NewGuid();
        return new()
        {
            s => s.GetPageAsync(Slug, CancellationToken.None),
            s => s.GetHomeAsync(Slug, CancellationToken.None),
            s => s.GetCoverAsync(Slug, CancellationToken.None),
            s => s.GetPrivacyAsync(Slug, CancellationToken.None),
            s => s.GetPhotoAsync(Slug, subject, CancellationToken.None),
            s => s.GetSlotsAsync(Slug, serviceId, null, "2030-01-05", CancellationToken.None),
            s => s.GetEquipmentAvailabilityAsync(Slug, CancellationToken.None),
            s => s.ResolveAsync(Slug, CancellationToken.None),
        };
    }

    [Fact]
    public async Task Portal_own_data_resolvers_do_not_consult_the_active_flag()
    {
        var booking = new Mock<IOnlineBookingRepository>(MockBehavior.Strict);
        var stores = new Mock<IPublicStoreDirectory>(MockBehavior.Strict);
        var modules = new Mock<IOrganizationModules>(MockBehavior.Strict);
        modules
            .Setup(x =>
                x.HasModuleAsync(Organization, OnlineBookingModule.Code, It.IsAny<CancellationToken>())
            )
            .ReturnsAsync(true);
        var target = new PublicBookingTarget(Clinic, Organization);
        booking
            .Setup(x => x.FindPublicAccessBySlugAsync(Slug, It.IsAny<CancellationToken>()))
            .ReturnsAsync(target);
        booking
            .Setup(x => x.FindPortalAccessBySlugAsync(Slug, It.IsAny<CancellationToken>()))
            .ReturnsAsync(target);
        var service = Service(booking, stores, modules);

        Assert.Equal(target, await service.ResolvePublicAccessAsync(Slug, CancellationToken.None));
        Assert.Equal(target, await service.ResolvePortalAccessAsync(Slug, CancellationToken.None));
        stores.Verify(x => x.IsActiveAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Active_read_failure_propagates_instead_of_failing_open()
    {
        var (_, stores, _, service) = Harness();
        stores
            .Setup(x => x.IsActiveAsync(Clinic, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("establishment read failed"));

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.GetPageAsync(Slug, CancellationToken.None)
        );
        Assert.Equal("establishment read failed", error.Message);
    }
}
