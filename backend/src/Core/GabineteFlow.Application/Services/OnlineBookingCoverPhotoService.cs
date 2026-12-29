using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Application.Images;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Domain.Exceptions;

namespace GabineteFlow.Application.Services;

/// <summary>
///     Homepage cover image of one clinic. Admin-only management; the public read lives in
///     <see cref="PublicBookingApplicationService" /> and revalidates the page publication in its query.
/// </summary>
public sealed class OnlineBookingCoverPhotoService(IOnlineBookingPhotoRepository photos)
{
    public async Task<OnlineBookingCoverPhotoView> GetAsync(Guid clinic, CancellationToken ct)
    {
        return View(await photos.GetCoverAsync(clinic, ct));
    }

    public async Task<OnlineBookingCoverPhotoView> SaveAsync(
        ClinicContext context,
        SaveOnlineBookingCoverPhoto request,
        CancellationToken ct
    )
    {
        var photo = await photos.GetCoverAsync(context.ClinicId, ct);
        if ((photo?.Version ?? 0) != request.Version)
        {
            throw new StaleVersionException();
        }

        var png = PublicPhotoPng.Normalize(request.PngBase64 ?? "", PublicPhotoPng.Cover);
        var isNew = photo is null;
        photo ??= new OnlineBookingCoverPhoto(context.ClinicId);
        photo.SetPng(png);
        await photos.SaveCoverAsync(photo, isNew, context, ct);
        return View(photo);
    }

    /// <summary>Idempotent: clearing an already empty cover keeps the current version.</summary>
    public async Task<OnlineBookingCoverPhotoView> DeleteAsync(
        ClinicContext context,
        int version,
        CancellationToken ct
    )
    {
        var photo = await photos.GetCoverAsync(context.ClinicId, ct);
        if ((photo?.Version ?? 0) != version)
        {
            throw new StaleVersionException();
        }

        if (photo?.Png is not null)
        {
            photo.Clear();
            await photos.SaveCoverAsync(photo, false, context, ct);
        }

        return View(photo);
    }

    private static OnlineBookingCoverPhotoView View(OnlineBookingCoverPhoto? photo)
    {
        return new OnlineBookingCoverPhotoView(
            photo?.Png is { } png ? Convert.ToBase64String(png) : null,
            photo?.Version ?? 0
        );
    }
}
