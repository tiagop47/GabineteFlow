namespace GabineteFlow.Scheduling.Abstractions;

// A deliberately minimal shared projection. Does not grant access to appointment details or mutations.
public interface ITeamAgendaReader
{
    Task<TeamAgenda> ReadAsync(Guid clinic, DateTimeOffset from, DateTimeOffset to, CancellationToken ct);
}
