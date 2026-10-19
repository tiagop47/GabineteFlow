namespace GabineteFlow.Scheduling.SmartScheduling;

public static class SmartSchedulingModule
{
    public const string Code = GabineteFlow.Domain.Commercial.ModuleCatalog.SmartScheduling;
    public const string DisplayName = "Agenda Inteligente";
}

// Constructed from current server-side entitlements and agenda permissions, never an HTTP body.
// Licensing the company does not grant an employee access to colleagues' agendas.
public sealed record SmartSchedulingContext(
    Guid OrganizationId,
    IReadOnlySet<Guid> AuthorizedClinicIds,
    IReadOnlySet<string> ActiveModules,
    Guid? RestrictedPractitionerId = null
);

public sealed class SmartSchedulingAccessException(string code) : InvalidOperationException(code)
{
    public string Code { get; } = code;
}
