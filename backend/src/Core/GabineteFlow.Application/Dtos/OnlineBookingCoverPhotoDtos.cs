namespace GabineteFlow.Application.Dtos;

/// <summary>Admin view of the homepage cover. Version 0 means no image was ever saved.</summary>
public sealed record OnlineBookingCoverPhotoView(string? PngBase64, int Version);

/// <summary>Replacement of the cover image; the version guards against concurrent edits.</summary>
public sealed record SaveOnlineBookingCoverPhoto(string? PngBase64, int Version);
