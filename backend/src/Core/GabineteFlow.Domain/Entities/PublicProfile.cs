using System.Text.RegularExpressions;
using GabineteFlow.Domain.Exceptions;

namespace GabineteFlow.Domain.Entities;

/// <summary>
///     Controlled public homepage content of one clinic (shares the online booking address and licence).
///     Fixed, validated fields on purpose: this is not a content editor. Contacts are the business's, never staff's.
/// </summary>
public sealed partial class PublicProfile
{
    public const int MaxHighlights = 6;
    public const int HighlightMaxLength = 80;

    private PublicProfile() { }

    public PublicProfile(Guid clinicId)
    {
        ClinicId = Rules.Identifier(clinicId, "Gabinete");
    }

    public Guid ClinicId { get; private set; }
    public string? Tagline { get; private set; }
    public string? About { get; private set; }
    public string? AddressLine { get; private set; }
    public string? PostalCode { get; private set; }
    public string? City { get; private set; }
    public string? Phone { get; private set; }
    public string? Email { get; private set; }
    public string? OpeningHours { get; private set; }
    public List<string> Highlights { get; private set; } = [];
    public bool ShowServices { get; private set; } = true;
    public bool ShowTeam { get; private set; } = true;
    public bool ShowEquipment { get; private set; }
    public bool ShowContacts { get; private set; } = true;
    public bool ShowPrices { get; private set; }

    /// <summary>
    ///     Null preserves legacy visibility (visible iff bookings are enabled). Explicit true keeps the
    ///     public homepage published while bookings are paused; explicit false hides the public homepage.
    /// </summary>
    public bool? PagePublished { get; private set; }

    /// <summary>0 until first saved, so the first save is made with version 0.</summary>
    public int Version { get; private set; }

    public void Update(
        string? tagline,
        string? about,
        string? addressLine,
        string? postalCode,
        string? city,
        string? phone,
        string? email,
        string? openingHours,
        IReadOnlyList<string>? highlights,
        bool showServices,
        bool showTeam,
        bool showEquipment,
        bool showContacts,
        bool? pagePublished = null,
        bool showPrices = false
    )
    {
        var cleanTagline = Rules.PlainText(tagline, 120, "Frase de apresentação");
        var cleanAbout = Rules.PlainText(about, 2000, "Sobre", true);
        var cleanAddress = Rules.PlainText(addressLine, 200, "Morada");
        var cleanPostal = Rules.PlainText(postalCode, 20, "Código postal");
        var cleanCity = Rules.PlainText(city, 100, "Localidade");
        var cleanPhone = Rules.PlainText(phone, 30, "Telefone");
        if (cleanPhone is not null && !PhonePattern().IsMatch(cleanPhone))
        {
            throw new DomainException("Telefone: use apenas algarismos, espaços, +, ( ) e -.");
        }

        var cleanEmail = Rules.PlainText(email, 200, "Email") is { } text ? Rules.Email(text) : null;
        var cleanHours = Rules.PlainText(openingHours, 500, "Horário", true);
        var items = (highlights ?? []).ToList();
        if (items.Count > MaxHighlights)
        {
            throw new DomainException($"Destaques: máximo {MaxHighlights}.");
        }

        var cleanHighlights = items
            .Select(item =>
                Rules.PlainText(item, HighlightMaxLength, "Destaque")
                ?? throw new DomainException($"Destaque: indique entre 1 e {HighlightMaxLength} caracteres.")
            )
            .ToList();

        Tagline = cleanTagline;
        About = cleanAbout;
        AddressLine = cleanAddress;
        PostalCode = cleanPostal;
        City = cleanCity;
        Phone = cleanPhone;
        Email = cleanEmail;
        OpeningHours = cleanHours;
        Highlights = cleanHighlights;
        ShowServices = showServices;
        ShowTeam = showTeam;
        ShowEquipment = showEquipment;
        ShowContacts = showContacts;
        ShowPrices = showPrices;
        if (pagePublished.HasValue)
        {
            PagePublished = pagePublished.Value;
        }

        Version++;
    }

    // At least one digit; only digits, spaces, + ( ) and -.
    [GeneratedRegex(@"^(?=.*[0-9])[0-9 +()\-]+$")]
    private static partial Regex PhonePattern();
}
