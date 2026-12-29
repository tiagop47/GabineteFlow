namespace GabineteFlow.Application.Dtos;

public sealed record OnlineBookingPhotoView(
    Guid PractitionerId,
    string? PngBase64,
    bool Published,
    int Version
);

public sealed record OnlineBookingEquipmentPhotoView(
    Guid EquipmentId,
    string? PngBase64,
    bool Published,
    int Version
);

/// <summary>A null image keeps the current image; Remove clears it. Publication is always explicit.</summary>
public sealed record SaveOnlineBookingPhoto(string? PngBase64, bool Published, bool Remove, int Version);
