using GabineteFlow.Domain;
using GabineteFlow.Domain.Exceptions;

namespace GabineteFlow.Scheduling.SmartScheduling.Matching;

/// <summary>Side-effect-free matching. No database, provider calls, event dispatch or reservations.</summary>
public sealed class WaitlistMatcher
{
    public static IReadOnlyList<WaitlistMatch> FindMatches(
        SmartSchedulingContext context,
        AppointmentVacancy vacancy,
        IEnumerable<WaitlistCandidate> candidates,
        DateTimeOffset now,
        int limit = 20
    )
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(vacancy);
        ArgumentNullException.ThrowIfNull(candidates);
        if (context.ActiveModules is null || !context.ActiveModules.Contains(SmartSchedulingModule.Code))
        {
            throw new SmartSchedulingAccessException("ModuleNotLicensed");
        }

        if (
            context.OrganizationId == Guid.Empty
            || vacancy.OrganizationId != context.OrganizationId
            || context.AuthorizedClinicIds is null
            || !context.AuthorizedClinicIds.Contains(vacancy.ClinicId)
            || (context.RestrictedPractitionerId is Guid own && own != vacancy.PractitionerId)
        )
        {
            throw new SmartSchedulingAccessException("AgendaAccessDenied");
        }

        Rules.Identifier(vacancy.ClinicId, "Gabinete");
        Rules.Identifier(vacancy.ServiceId, "Servi\u00e7o");
        Rules.Identifier(vacancy.PractitionerId, "Profissional");
        if (vacancy.EndsAt <= vacancy.StartsAt || limit is < 1 or > 100)
        {
            throw new DomainException("Indique uma vaga v\u00e1lida e um limite entre 1 e 100.");
        }

        if (vacancy.StartsAt < now)
        {
            return [];
        }

        return candidates
            .Where(candidate =>
                candidate.OrganizationId == context.OrganizationId
                && candidate.Active
                && candidate.RequestedAt <= now
                && candidate.ServiceId == vacancy.ServiceId
                && candidate.AcceptedClinicIds.Contains(vacancy.ClinicId)
                && (
                    candidate.PreferredPractitionerId is null
                    || candidate.PreferredPractitionerId == vacancy.PractitionerId
                )
            )
            .Select(candidate => Match(candidate, vacancy))
            .Where(match => match is not null)
            .Select(match => match!)
            .OrderBy(match => match.RequestedAt)
            .ThenBy(match => match.Match.EntryId)
            .DistinctBy(match => match.Match.PatientId)
            .Take(limit)
            .Select(match => match.Match)
            .ToArray();
    }

    private static RankedMatch? Match(WaitlistCandidate candidate, AppointmentVacancy vacancy)
    {
        Rules.Identifier(candidate.EntryId, "Entrada de lista de espera");
        Rules.Identifier(candidate.PatientId, "Cliente");
        Rules.Duration(candidate.DurationMinutes);
        var duration = TimeSpan.FromMinutes(candidate.DurationMinutes);
        var start = candidate
            .Availability.Where(window => window.EndsAt > window.StartsAt)
            .Select(window => new
            {
                StartsAt = window.StartsAt > vacancy.StartsAt ? window.StartsAt : vacancy.StartsAt,
                EndsAt = window.EndsAt < vacancy.EndsAt ? window.EndsAt : vacancy.EndsAt,
            })
            .Where(window => window.EndsAt - window.StartsAt >= duration)
            .OrderBy(window => window.StartsAt)
            .Select(window => (DateTimeOffset?)window.StartsAt)
            .FirstOrDefault();
        return start is DateTimeOffset instant
            ? new RankedMatch(
                candidate.RequestedAt,
                new WaitlistMatch(candidate.EntryId, candidate.PatientId, instant, instant + duration)
            )
            : null;
    }

    private sealed record RankedMatch(DateTimeOffset RequestedAt, WaitlistMatch Match);
}
