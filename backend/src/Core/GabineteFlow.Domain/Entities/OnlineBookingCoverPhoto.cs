using GabineteFlow.Domain.Exceptions;

namespace GabineteFlow.Domain.Entities;

/// <summary>
///     Cover image of the public homepage (module OnlineBooking). Visible only while the page itself is
///     published; the row is kept with Png = null after removal so the version history is preserved.
/// </summary>
public sealed class OnlineBookingCoverPhoto
{
    private OnlineBookingCoverPhoto() { }

    public OnlineBookingCoverPhoto(Guid clinicId)
    {
        ClinicId = Rules.Identifier(clinicId, "Gabinete");
    }

    public Guid ClinicId { get; private set; }
    public byte[]? Png { get; private set; }
    public int Version { get; private set; }

    public void SetPng(byte[] png)
    {
        if (png is not { Length: > 0 } || png.Length > 163840)
        {
            throw new DomainException("A imagem de capa preparada excede 160 KiB. Escolha outra imagem.");
        }

        Png = png.ToArray();
        Version++;
    }

    public void Clear()
    {
        Png = null;
        Version++;
    }
}
