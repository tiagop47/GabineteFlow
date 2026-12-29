using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Application.Services;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Domain.Exceptions;
using GabineteFlow.Scheduling.Abstractions;
using GabineteFlow.Scheduling.Services;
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
    private static readonly Guid Subject = Guid.NewGuid();
    private static readonly Guid ServiceId = Guid.NewGuid();
    private const string Slug = "gabinete";

    private static OnlineBookingService CreateOnlineBooking(
        IOnlineBookingRepository booking,
        IClinicRepository store,
        ISlotRepository slots,
        TimeProvider clock
    ) =>
        new(
            new OnlineBookingConfigurationService(booking, store),
            new OnlineBookingRequestsService(
                booking,
                booking,
                booking,
                new AppointmentApplication(store, clock),
                slots,
                clock
            ),
            new OnlineBookingPortalRequestsService(booking, clock),
            new OnlineBookingPublicCatalogService(
                booking,
                booking,
                new AppointmentApplication(store, clock),
                slots,
                clock
            )
        );

    private static PublicBookingApplicationService Service(
        Mock<IOnlineBookingRepository> booking,
        Mock<IPublicStoreDirectory> stores,
        Mock<IOrganizationModules> modules
    )
    {
        var photoStore = new Mock<IOnlineBookingPhotoRepository>();
        var photo = new OnlineBookingPhoto(Clinic, Subject);
        photo.Update([1], true);
        photoStore.Setup(x => x.GetAsync(Clinic, Subject, It.IsAny<CancellationToken>())).ReturnsAsync(photo);
        var photos = new OnlineBookingPhotoService(photoStore.Object);
        var online = CreateOnlineBooking(
            booking.Object,
            new Mock<IClinicRepository>().Object,
            new Mock<ISlotRepository>().Object,
            TimeProvider.System
        );
        return new PublicBookingApplicationService(
            booking.Object,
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
        var booking = new Mock<IOnlineBookingRepository>();
        var stores = new Mock<IPublicStoreDirectory>();
        var modules = new Mock<IOrganizationModules>();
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
        var settings = new OnlineBookingSettings(Clinic, Slug);
        settings.Update(true, Slug, 0, 30, [ServiceId], "Apresentação", "Privacidade");
        booking.Setup(x => x.GetSettingsAsync(Clinic, It.IsAny<CancellationToken>())).ReturnsAsync(settings);
        booking
            .Setup(x => x.GetClinicAsync(Clinic, It.IsAny<CancellationToken>()))
            .ReturnsAsync(("Gabinete", "UTC"));
        booking
            .Setup(x =>
                x.ListServicesAsync(Clinic, It.IsAny<IReadOnlyList<Guid>>(), It.IsAny<CancellationToken>())
            )
            .ReturnsAsync([new PublicService(ServiceId, "Consulta", 30)]);
        booking
            .Setup(x => x.ListBookablePractitionersAsync(Clinic, It.IsAny<CancellationToken>()))
            .ReturnsAsync([new PublicPractitioner(Subject, "Profissional", "/photo")]);
        booking
            .Setup(x => x.ListPublishedEquipmentForBookingAsync(Clinic, It.IsAny<CancellationToken>()))
            .ReturnsAsync([]);
        booking
            .Setup(x => x.ListPublishedEquipmentStateAsync(Clinic, It.IsAny<CancellationToken>()))
            .ReturnsAsync([]);
        booking
            .Setup(x =>
                x.IsPublicPractitionerPhotoVisibleAsync(Clinic, Subject, It.IsAny<CancellationToken>())
            )
            .ReturnsAsync(true);
        booking
            .Setup(x =>
                x.IsPublicEquipmentPhotoVisibleAsync(Clinic, It.IsAny<Guid>(), It.IsAny<CancellationToken>())
            )
            .ReturnsAsync(false);
        booking
            .Setup(x => x.GetEnabledHomeAsync(Clinic, Slug, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new PublicHomeContent("Gabinete", "UTC", "Apresentação", null, [], [], []));
        booking
            .Setup(x => x.GetCoverImageAsync(Clinic, Slug, It.IsAny<CancellationToken>()))
            .ReturnsAsync([1]);
        return (booking, stores, modules, Service(booking, stores, modules));
    }

    [Theory]
    [MemberData(nameof(PublicReads))]
    public async Task Suspended_establishment_answers_not_found_on_every_public_read(
        Func<PublicBookingApplicationService, Task> read
    )
    {
        var (_, _, _, activeService) = Harness(true);
        await read(activeService);
        var (_, _, _, service) = Harness();
        await Assert.ThrowsAsync<NotFoundException>(() => read(service));
    }

    public static TheoryData<Func<PublicBookingApplicationService, Task>> PublicReads()
    {
        return new TheoryData<Func<PublicBookingApplicationService, Task>>
        {
            s => s.GetPageAsync(Slug, CancellationToken.None),
            s => s.GetHomeAsync(Slug, CancellationToken.None),
            s => s.GetCoverAsync(Slug, CancellationToken.None),
            s => s.GetPrivacyAsync(Slug, CancellationToken.None),
            s => s.GetPhotoAsync(Slug, Subject, CancellationToken.None),
            s => s.GetSlotsAsync(Slug, ServiceId, null, "2030-01-05", CancellationToken.None),
            s => s.GetEquipmentAvailabilityAsync(Slug, CancellationToken.None),
            s => s.ResolveAsync(Slug, CancellationToken.None),
        };
    }

    [Fact]
    public async Task Portal_own_data_remains_available_when_establishment_status_is_unavailable()
    {
        var booking = new Mock<IOnlineBookingRepository>();
        var stores = new Mock<IPublicStoreDirectory>();
        var modules = new Mock<IOrganizationModules>();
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
        stores
            .Setup(x => x.IsActiveAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("Suspension lookup unavailable"));
        var service = Service(booking, stores, modules);

        Assert.Equal(target, await service.ResolvePublicAccessAsync(Slug, CancellationToken.None));
        Assert.Equal(target, await service.ResolvePortalAccessAsync(Slug, CancellationToken.None));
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
