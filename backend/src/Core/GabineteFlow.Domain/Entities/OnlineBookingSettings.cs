using System.Text.RegularExpressions;
using GabineteFlow.Domain.Exceptions;

namespace GabineteFlow.Domain.Entities;

/// <summary>
///     Public booking page of one clinic (module OnlineBooking). Requests enter the agenda holding their
///     slot and wait for the reception to accept them.
/// </summary>
public sealed partial class OnlineBookingSettings
{
    public const int PrivacyNoticeMaxLength = 6000;

    private OnlineBookingSettings() { }

    public OnlineBookingSettings(Guid clinicId, string slug)
    {
        ClinicId = Rules.Identifier(clinicId, "Gabinete");
        Slug = ValidSlug(slug);
    }

    public Guid ClinicId { get; private set; }
    public bool Enabled { get; private set; }

    /// <summary>Public address segment: /marcar/{slug}. Unique across all clinics.</summary>
    public string Slug { get; private set; } = "";

    public int MinNoticeHours { get; private set; } = 12;
    public int MaxDaysAhead { get; private set; } = 30;
    public List<Guid> ServiceIds { get; private set; } = [];
    public string? Intro { get; private set; }
    public string? PrivacyNotice { get; private set; }

    /// <summary>Article-9 clinical pre-intake in the patient portal. Requires a saved privacy notice.</summary>
    public bool PreIntakeEnabled { get; private set; }

    public int Version { get; private set; } = 1;

    public void Update(
        bool enabled,
        string slug,
        int minNoticeHours,
        int maxDaysAhead,
        IEnumerable<Guid> serviceIds,
        string? intro,
        string? privacyNotice = null,
        bool? preIntakeEnabled = null
    )
    {
        if (minNoticeHours is < 0 or > 168)
        {
            throw new DomainException("Antecedência mínima: entre 0 e 168 horas.");
        }

        if (maxDaysAhead is < 1 or > 180)
        {
            throw new DomainException("Marcação até: entre 1 e 180 dias.");
        }

        var services = serviceIds.Where(id => id != Guid.Empty).Distinct().ToList();
        if (services.Count > 100)
        {
            throw new DomainException("Máximo de 100 serviços online.");
        }

        if (enabled && services.Count == 0)
        {
            throw new DomainException("Escolha pelo menos um serviço para marcação online.");
        }

        var text = intro?.Trim();
        if (text?.Length > 300)
        {
            throw new DomainException("Mensagem de apresentação: máximo 300 caracteres.");
        }

        var notice = privacyNotice?.Trim();
        if (notice?.Length > PrivacyNoticeMaxLength)
        {
            throw new DomainException($"Aviso de privacidade: máximo {PrivacyNoticeMaxLength} caracteres.");
        }

        if (notice?.Contains('\0') == true)
        {
            throw new DomainException("O aviso de privacidade contém um carácter inválido.");
        }

        var effectivePreIntakeEnabled = preIntakeEnabled ?? PreIntakeEnabled;
        if (effectivePreIntakeEnabled && string.IsNullOrWhiteSpace(privacyNotice ?? PrivacyNotice))
        {
            throw new DomainException(
                "Configure e guarde o Aviso de privacidade antes de ativar a pré-ficha clínica."
            );
        }

        Enabled = enabled;
        Slug = ValidSlug(slug);
        MinNoticeHours = minNoticeHours;
        MaxDaysAhead = maxDaysAhead;
        ServiceIds = services;
        Intro = string.IsNullOrEmpty(text) ? null : text;
        if (notice is not null)
        {
            PrivacyNotice = notice.Length == 0 ? null : notice;
        }

        if (preIntakeEnabled.HasValue)
        {
            PreIntakeEnabled = preIntakeEnabled.Value;
        }

        Version++;
    }

    public static string ValidSlug(string? value)
    {
        var slug = value?.Trim().ToLowerInvariant() ?? "";
        if (!SlugPattern().IsMatch(slug))
        {
            throw new DomainException(
                "Endereço: 3 a 60 letras minúsculas, números ou hífenes (ex.: clinica-faro)."
            );
        }

        return slug;
    }

    [GeneratedRegex("^[a-z0-9](?:[a-z0-9-]{1,58})[a-z0-9]$")]
    private static partial Regex SlugPattern();
}
