namespace GabineteFlow.Application.Images;

/// <summary>
///     Dimension and size contract of one accepted public image. Dimensions are checked on the
///     IHDR before any decompression; MaxBytes bounds both the upload and the rebuilt PNG.
/// </summary>
public sealed record PublicPhotoSpec(
    int MaxBytes,
    Func<uint, uint, bool> ValidDimensions,
    string InvalidMessage,
    bool StrictChunkTypeNames = false
);
