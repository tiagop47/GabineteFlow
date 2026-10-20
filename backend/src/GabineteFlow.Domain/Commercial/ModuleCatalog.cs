namespace GabineteFlow.Domain.Commercial;

public sealed record CommercialModule(string Code, string Name, IReadOnlyList<string> Dependencies);

/// <summary>Commercial product definitions; licenses always belong to the organization.</summary>
public static class ModuleCatalog
{
    public const string Core = "Core";
    public const string Communications = "Communications";
    public const string Sms = "Sms";
    public const string Email = "Email";
    public const string Reports = "Reports";
    public const string XdSync = "XdSync";
    public const string OnlineBooking = "OnlineBooking";
    public const string SmartScheduling = "SmartScheduling";

    public static IReadOnlyList<CommercialModule> All { get; } =
        Array.AsReadOnly(
            new[]
            {
                new CommercialModule(Core, "Base", Array.Empty<string>()),
                new CommercialModule(Communications, "Comunicações", Array.AsReadOnly(new[] { Core })),
                new CommercialModule(Sms, "SMS", Array.AsReadOnly(new[] { Core, Communications })),
                new CommercialModule(Email, "Email", Array.AsReadOnly(new[] { Core, Communications })),
                new CommercialModule(Reports, "Relatórios", Array.AsReadOnly(new[] { Core })),
                new CommercialModule(XdSync, "Integração XD", Array.AsReadOnly(new[] { Core })),
                new CommercialModule(OnlineBooking, "Marcação online", Array.AsReadOnly(new[] { Core })),
                new CommercialModule(SmartScheduling, "Agenda Inteligente", Array.AsReadOnly(new[] { Core })),
            }
        );

    public static CommercialModule? Find(string? code) =>
        All.FirstOrDefault(m => string.Equals(m.Code, code, StringComparison.OrdinalIgnoreCase));

    public static bool IsLicensed(IEnumerable<string> activeCodes, string code)
    {
        var module = Find(code);
        if (module is null)
            return false;
        var active = activeCodes.ToHashSet(StringComparer.OrdinalIgnoreCase);
        return active.Contains(Core)
            && active.Contains(module.Code)
            && module.Dependencies.All(active.Contains);
    }
}
