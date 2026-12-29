using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Application.Services;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Domain.Exceptions;
using Moq;

namespace GabineteFlow.Application.Tests.Unitarios;

public sealed class OnlineBookingPhotoTests
{
    private static readonly Guid Clinic = Guid.NewGuid();
    private static readonly Guid Person = Guid.NewGuid();
    private readonly Mock<IOnlineBookingPhotoRepository> repository = new(MockBehavior.Strict);
    private readonly ClinicContext context = new(Clinic, "test-actor");
    private OnlineBookingPhotoService Service => new(repository.Object);

    public OnlineBookingPhotoTests()
    {
        repository
            .Setup(x => x.PractitionerExistsAsync(Clinic, Person, It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);
        repository
            .Setup(x => x.GetAsync(Clinic, Person, It.IsAny<CancellationToken>()))
            .ReturnsAsync((OnlineBookingPhoto?)null);
        repository
            .Setup(x =>
                x.SaveAsync(
                    It.IsAny<OnlineBookingPhoto>(),
                    It.IsAny<bool>(),
                    context,
                    It.IsAny<CancellationToken>()
                )
            )
            .Returns(Task.CompletedTask);
    }

    [Fact]
    public async Task Missing_photo_is_private_and_has_initial_version()
    {
        var view = await Service.GetAsync(Clinic, Person, default);
        Assert.Null(view.PngBase64);
        Assert.False(view.Published);
        Assert.Equal(0, view.Version);
        await Assert.ThrowsAsync<NotFoundException>(() => Service.GetPublishedAsync(Clinic, Person, default));
    }

    [Fact]
    public async Task Saves_clean_image_and_publication_is_explicit()
    {
        var photo = Convert.ToBase64String(PublicPhotoPngTests.Image(extra: "private metadata"));
        var result = await Service.SaveAsync(
            context,
            Person,
            new SaveOnlineBookingPhoto(photo, false, false, 0),
            default
        );
        Assert.False(result.Published);
        Assert.Equal(1, result.Version);
        Assert.DoesNotContain(
            "private metadata",
            System.Text.Encoding.ASCII.GetString(Convert.FromBase64String(result.PngBase64!))
        );
        repository.Verify(
            x =>
                x.SaveAsync(
                    It.Is<OnlineBookingPhoto>(p =>
                        p.ClinicId == Clinic && p.PractitionerId == Person && !p.Published
                    ),
                    true,
                    context,
                    It.IsAny<CancellationToken>()
                ),
            Times.Once
        );
    }

    [Fact]
    public async Task Publication_and_removal_preserve_versions_and_clear_image()
    {
        var photo = new OnlineBookingPhoto(Clinic, Person);
        photo.Update(PublicPhotoPngTests.Image(), false);
        repository.Setup(x => x.GetAsync(Clinic, Person, It.IsAny<CancellationToken>())).ReturnsAsync(photo);
        var published = await Service.SaveAsync(
            context,
            Person,
            new SaveOnlineBookingPhoto(null, true, false, 1),
            default
        );
        Assert.True(published.Published);
        Assert.NotNull(await Service.GetPublishedAsync(Clinic, Person, default));
        var removed = await Service.SaveAsync(
            context,
            Person,
            new SaveOnlineBookingPhoto(null, false, true, 2),
            default
        );
        Assert.Null(removed.PngBase64);
        Assert.False(removed.Published);
        Assert.Equal(3, removed.Version);
        await Assert.ThrowsAsync<NotFoundException>(() => Service.GetPublishedAsync(Clinic, Person, default));
    }

    [Fact]
    public async Task Stale_and_invalid_requests_never_save()
    {
        await Assert.ThrowsAsync<StaleVersionException>(() =>
            Service.SaveAsync(context, Person, new SaveOnlineBookingPhoto(null, false, false, 4), default)
        );
        await Assert.ThrowsAsync<DomainException>(() =>
            Service.SaveAsync(context, Person, new SaveOnlineBookingPhoto(null, true, false, 0), default)
        );
        await Assert.ThrowsAsync<DomainException>(() =>
            Service.SaveAsync(context, Person, new SaveOnlineBookingPhoto("invalid", true, false, 0), default)
        );
        await Assert.ThrowsAsync<DomainException>(() =>
            Service.SaveAsync(context, Person, new SaveOnlineBookingPhoto(null, true, true, 0), default)
        );
        repository.Verify(
            x =>
                x.SaveAsync(
                    It.IsAny<OnlineBookingPhoto>(),
                    It.IsAny<bool>(),
                    It.IsAny<ClinicContext>(),
                    It.IsAny<CancellationToken>()
                ),
            Times.Never
        );
    }

    [Fact]
    public async Task Other_clinic_identifiers_are_not_read_or_written()
    {
        var other = Guid.NewGuid();
        repository
            .Setup(x => x.PractitionerExistsAsync(other, Person, It.IsAny<CancellationToken>()))
            .ReturnsAsync(false);
        await Assert.ThrowsAsync<NotFoundException>(() => Service.GetAsync(other, Person, default));
        await Assert.ThrowsAsync<NotFoundException>(() =>
            Service.SaveAsync(
                new ClinicContext(other, "test-actor"),
                Person,
                new SaveOnlineBookingPhoto(null, false, true, 0),
                default
            )
        );
        repository.Verify(x => x.GetAsync(other, Person, It.IsAny<CancellationToken>()), Times.Never);
    }
}
