using GabineteFlow.Domain.Exceptions;

namespace GabineteFlow.Domain.Entities;

/// <summary>Only an explicitly published photograph can appear on a public booking page.</summary>
public sealed class OnlineBookingPhoto
{
    private OnlineBookingPhoto() { }

    public OnlineBookingPhoto(Guid clinicId, Guid practitionerId)
    {
        ClinicId = Rules.Identifier(clinicId, "Gabinete");
        PractitionerId = Rules.Identifier(practitionerId, "Profissional");
    }

    public Guid ClinicId { get; private set; }
    public Guid PractitionerId { get; private set; }
    public byte[]? Png { get; private set; }
    public bool Published { get; private set; }
    public int Version { get; private set; }

    public void Update(byte[]? png, bool published)
    {
        if (png is { Length: > 163840 })
        {
            throw new DomainException("A fotografia preparada excede 160 KiB. Escolha outra imagem.");
        }

        if (published && png is not { Length: > 0 })
        {
            throw new DomainException("Escolha uma fotografia antes de a publicar.");
        }

        Png = png?.ToArray();
        Published = published;
        Version++;
    }
}
