using System.Text.Json;
using GabineteFlow.Domain;
using GabineteFlow.Domain.Exceptions;

namespace GabineteFlow.Scheduling.Availability;

// DayOfWeek follows .NET/JSON: 0 = Sunday, 1 = Monday, ..., 6 = Saturday.
public sealed record WeeklyWindow(int DayOfWeek, int StartMinute, int EndMinute);

public sealed record AvailabilityDefinition(
    bool Enforced,
    IReadOnlyList<WeeklyWindow>? Windows,
    IReadOnlyList<DateOnly>? ClosedDates,
    int Version
);

public sealed record AvailabilityView(
    Guid PractitionerId,
    string TimeZone,
    bool Enforced,
    IReadOnlyList<WeeklyWindow> Windows,
    IReadOnlyList<DateOnly> ClosedDates,
    int Version
);

public sealed class PractitionerAvailability : Domain.Entities.INonDeletableEntity
{
    private PractitionerAvailability() { }

    public PractitionerAvailability(
        Guid clinicId,
        Guid practitionerId,
        string timeZone,
        AvailabilityDefinition definition
    )
    {
        Rules.Identifier(clinicId, "Gabinete");
        Rules.Identifier(practitionerId, "Profissional");
        ClinicId = clinicId;
        PractitionerId = practitionerId;
        Apply(timeZone, definition);
    }

    public Guid ClinicId { get; private set; }
    public Guid PractitionerId { get; private set; }
    public string TimeZone { get; private set; } = "Europe/Lisbon";
    public bool Enforced { get; private set; }
    public int Version { get; private set; }
    public string WindowsJson { get; private set; } = "[]";
    public string ClosedDatesJson { get; private set; } = "[]";
    public IReadOnlyList<WeeklyWindow> Windows => JsonSerializer.Deserialize<WeeklyWindow[]>(WindowsJson)!;
    public IReadOnlyList<DateOnly> ClosedDates => JsonSerializer.Deserialize<DateOnly[]>(ClosedDatesJson)!;

    public void Apply(string timeZone, AvailabilityDefinition definition)
    {
        if (definition.Version != Version)
        {
            throw new StaleVersionException();
        }

        if (
            definition.Windows is null
            || definition.ClosedDates is null
            || definition.Windows.Count > 56
            || definition.ClosedDates.Count > 400
            || definition.Windows.Any(x => x is null)
        )
        {
            throw new DomainException("Indique até 56 intervalos semanais e 400 dias de ausência.");
        }

        var windows = definition.Windows.OrderBy(x => x.DayOfWeek).ThenBy(x => x.StartMinute).ToArray();
        WeeklyWindow? previous = null;
        foreach (var window in windows)
        {
            if (
                window.DayOfWeek is < 0 or > 6
                || window.StartMinute < 0
                || window.EndMinute > 1440
                || window.EndMinute <= window.StartMinute
            )
            {
                throw new DomainException(
                    "Intervalo semanal inválido. Use minutos entre 0 e 1440, sem atravessar a meia-noite."
                );
            }

            if (
                previous is not null
                && previous.DayOfWeek == window.DayOfWeek
                && previous.EndMinute > window.StartMinute
            )
            {
                throw new DomainException("Os intervalos de disponibilidade não podem sobrepor-se.");
            }

            previous = window;
        }

        if (definition.ClosedDates.Any(x => x.Year is < 2000 or > 2100))
        {
            throw new DomainException("Indique ausências entre 2000 e 2100.");
        }

        try
        {
            _ = TimeZoneInfo.FindSystemTimeZoneById(timeZone);
        }
        catch (TimeZoneNotFoundException)
        {
            throw new DomainException("Fuso horário inválido.");
        }

        TimeZone = timeZone;
        Enforced = definition.Enforced;
        WindowsJson = JsonSerializer.Serialize(windows);
        ClosedDatesJson = JsonSerializer.Serialize(definition.ClosedDates.Distinct().Order().ToArray());
        Version++;
    }

    public bool Allows(DateTimeOffset start, DateTimeOffset end)
    {
        if (end <= start || end - start > TimeSpan.FromDays(1))
        {
            return false;
        }

        if (!Enforced)
        {
            return true;
        }

        var zone = TimeZoneInfo.FindSystemTimeZoneById(TimeZone);
        var windows = Windows;
        var closed = ClosedDates.ToHashSet();
        // Inspect UTC minute segments so pauses, midnight and both occurrences of a DST
        // repeated hour are checked. Checking only local endpoints could cross a closed gap.
        for (var cursor = start.ToUniversalTime(); cursor < end; )
        {
            var nextMinute = new DateTimeOffset(
                cursor.Ticks - cursor.Ticks % TimeSpan.TicksPerMinute,
                TimeSpan.Zero
            ).AddMinutes(1);
            var next = nextMinute < end ? nextMinute : end;
            var first = TimeZoneInfo.ConvertTime(cursor, zone);
            var last = TimeZoneInfo.ConvertTime(next.AddTicks(-1), zone);
            var date = DateOnly.FromDateTime(first.DateTime);
            if (date != DateOnly.FromDateTime(last.DateTime) || closed.Contains(date))
            {
                return false;
            }

            var from = first.TimeOfDay.TotalMinutes;
            var to = last.TimeOfDay.TotalMinutes;
            if (
                !windows.Any(x =>
                    x.DayOfWeek == (int)first.DayOfWeek && x.StartMinute <= from && x.EndMinute > to
                )
            )
            {
                return false;
            }

            cursor = next;
        }

        return true;
    }

    public AvailabilityView ToView()
    {
        return new AvailabilityView(PractitionerId, TimeZone, Enforced, Windows, ClosedDates, Version);
    }
}
