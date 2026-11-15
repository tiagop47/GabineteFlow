using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Application.Images;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Domain.Exceptions;

namespace GabineteFlow.Application.Services;

public sealed class OnlineBookingPhotoService(IOnlineBookingPhotoRepository photos)
{
    public async Task<OnlineBookingPhotoView> GetAsync(Guid clinic, Guid practitioner, CancellationToken ct)
    {
        await RequirePractitioner(clinic, practitioner, ct);
        return View(practitioner, await photos.GetAsync(clinic, practitioner, ct));
    }

    public async Task<OnlineBookingPhotoView> SaveAsync(
        ClinicContext context,
        Guid practitioner,
        SaveOnlineBookingPhoto request,
        CancellationToken ct
    )
    {
        await RequirePractitioner(context.ClinicId, practitioner, ct);
        var photo = await photos.GetAsync(context.ClinicId, practitioner, ct);
        if ((photo?.Version ?? 0) != request.Version)
            throw new StaleVersionException();
        if (request.Remove && (request.PngBase64 is not null || request.Published))
            throw new DomainException(
                "Para remover a fotografia, retire a publicação e não envie outra imagem."
            );
        var png =
            request.Remove ? null
            : request.PngBase64 is { } value ? PublicPhotoPng.Normalize(value)
            : photo?.Png;
        var isNew = photo is null;
        photo ??= new OnlineBookingPhoto(context.ClinicId, practitioner);
        photo.Update(png, request.Published);
        await photos.SaveAsync(photo, isNew, context, ct);
        return View(practitioner, photo);
    }

    public async Task<byte[]> GetPublishedAsync(Guid clinic, Guid practitioner, CancellationToken ct)
    {
        var photo = await photos.GetAsync(clinic, practitioner, ct);
        return photo is { Published: true, Png: { Length: > 0 } } ? photo.Png : throw new NotFoundException();
    }

    private async Task RequirePractitioner(Guid clinic, Guid practitioner, CancellationToken ct)
    {
        if (!await photos.PractitionerExistsAsync(clinic, practitioner, ct))
            throw new NotFoundException();
    }

    private static OnlineBookingPhotoView View(Guid practitioner, OnlineBookingPhoto? photo) =>
        new(
            practitioner,
            photo?.Png is { } png ? Convert.ToBase64String(png) : null,
            photo?.Published ?? false,
            photo?.Version ?? 0
        );
}
