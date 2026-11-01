using GabineteFlow.Scheduling;

namespace GabineteFlow.Application.Abstractions;

public interface IBilledTeamAgendaFilter
{
    Task<TeamAgenda> ApplyAsync(Guid clinic, TeamAgenda agenda, CancellationToken ct);
}
