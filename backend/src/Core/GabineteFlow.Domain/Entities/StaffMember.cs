using GabineteFlow.Domain.Exceptions;

namespace GabineteFlow.Domain.Entities;

public sealed class StaffMember : INonDeletableEntity
{
    private StaffMember() { }

    public StaffMember(Guid organizationId, string userId, string name, int transferBufferMinutes = 0)
    {
        OrganizationId = Rules.Identifier(organizationId, "Organização");
        UserId = Rules.Text(userId, 450, "Utilizador");
        Change(name, true, transferBufferMinutes);
    }

    public Guid Id { get; private set; } = Guid.NewGuid();
    public Guid OrganizationId { get; private set; }
    public string UserId { get; private set; } = "";
    public string Name { get; private set; } = "";
    public bool Active { get; private set; }
    public DateTimeOffset? RemovedAtUtc { get; private set; }
    public int TransferBufferMinutes { get; private set; }
    public int Version { get; private set; }

    /// <summary>Extra grants beyond the employee's own agenda, valid in every workspace of the organization.</summary>
    public string[] Permissions { get; private set; } = [];

    public bool Has(string permission)
    {
        return Permissions.Contains(permission, StringComparer.Ordinal);
    }

    public void SetPermissions(IEnumerable<string>? permissions)
    {
        var requested = (permissions ?? [])
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToArray();
        if (requested.Any(permission => !StaffPermissions.All.Contains(permission)))
        {
            throw new DomainException("Permissão desconhecida.");
        }

        Permissions = requested;
        Version++;
    }

    public void Change(string name, bool active, int transferBufferMinutes)
    {
        if (transferBufferMinutes is < 0 or > 180)
        {
            throw new DomainException("A deslocação deve estar entre 0 e 180 minutos.");
        }

        Name = Rules.Text(name, 100, "Colaborador");
        Active = active;
        TransferBufferMinutes = transferBufferMinutes;
        Version++;
    }

    public void Remove(DateTimeOffset removedAt)
    {
        Active = false;
        RemovedAtUtc = removedAt.ToUniversalTime();
        Version++;
    }
}

/// <summary>What a leader can grant an employee. Without any grant an employee only sees and manages their own agenda.</summary>
public static class StaffPermissions
{
    /// <summary>Read the whole team's agenda (and register a colleague's client arrival), not only their own.</summary>
    public const string TeamAgenda = "Agenda.Team";

    /// <summary>
    ///     The team agenda with all of their own appointments but only colleagues' ones billed in XD.
    ///     TeamAgenda, when also granted, wins.
    /// </summary>
    public const string TeamAgendaBilled = "Agenda.TeamBilled";

    public static readonly IReadOnlySet<string> All = new HashSet<string>(StringComparer.Ordinal)
    {
        TeamAgenda,
        TeamAgendaBilled,
    };
}
