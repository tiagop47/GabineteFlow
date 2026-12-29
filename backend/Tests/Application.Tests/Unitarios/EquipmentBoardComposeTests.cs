using GabineteFlow.Application.Dtos;
using GabineteFlow.Application.Services;
using GabineteFlow.Domain.Enums;

namespace GabineteFlow.Application.Tests.Unitarios;

// Pure status rule of the machine board: [start, end) is a session, [end, busyUntil) is cleaning.
public sealed class EquipmentBoardComposeTests
{
    private static readonly DateTimeOffset T0 = new(2032, 4, 5, 10, 0, 0, TimeSpan.Zero);
    private static readonly Guid Practitioner = Guid.NewGuid();

    [Theory]
    [InlineData(-1, EquipmentBoardStatus.Free)]
    [InlineData(0, EquipmentBoardStatus.InSession)]
    [InlineData(19, EquipmentBoardStatus.InSession)]
    [InlineData(20, EquipmentBoardStatus.Cleaning)]
    [InlineData(24, EquipmentBoardStatus.Cleaning)]
    [InlineData(25, EquipmentBoardStatus.Free)]
    public void Session_and_cleanup_windows_are_half_open(int minute, EquipmentBoardStatus expected)
    {
        var machine = Machine();
        var sessions = new[] { Session(machine.Id, 0, 20, 25) };
        var item = Compose(machine, sessions, T0.AddMinutes(minute));
        Assert.Equal(expected, item.Status);
        Assert.Equal(
            expected == EquipmentBoardStatus.InSession ? T0.AddMinutes(20) : null,
            item.CurrentEndsAtUtc
        );
        Assert.Equal(expected == EquipmentBoardStatus.Free ? null : T0.AddMinutes(25), item.BusyUntilUtc);
    }

    [Fact]
    public void Parallel_machine_only_sessions_of_one_practitioner_keep_separate_machine_states()
    {
        var a = Machine();
        var b = Machine();
        var sessions = new[] { Session(a.Id, 0, 20, 25), Session(b.Id, 10, 30, 30) };
        var now = T0.AddMinutes(22);
        Assert.Equal(EquipmentBoardStatus.Cleaning, Compose(a, sessions, now).Status);
        var running = Compose(b, sessions, now);
        Assert.Equal(EquipmentBoardStatus.InSession, running.Status);
        Assert.Single(running.Sessions);
    }

    [Fact]
    public void Maintenance_and_inactive_win_and_never_offer_a_next_slot()
    {
        var next = new EquipmentBoardService.NextFree(T0, Practitioner);
        var broken = Machine() with { InMaintenance = true };
        var item = EquipmentBoardService.Compose(broken, [], [], T0, next, _ => true);
        Assert.Equal(EquipmentBoardStatus.Maintenance, item.Status);
        Assert.Null(item.NextFreeStartsAtUtc);
        var off = Machine() with { Active = false };
        Assert.Equal(
            EquipmentBoardStatus.Inactive,
            EquipmentBoardService.Compose(off, [], [], T0, next, _ => true).Status
        );
    }

    [Fact]
    public void Hidden_sessions_keep_only_the_occupation()
    {
        var machine = Machine();
        var sessions = new[] { Session(machine.Id, 0, 20, 20) };
        var item = EquipmentBoardService.Compose(machine, sessions, sessions, T0, null, _ => false);
        var session = Assert.Single(item.Sessions);
        Assert.Null(session.AppointmentId);
        Assert.Null(session.PatientName);
        Assert.Null(session.ServiceName);
        Assert.Equal(T0, session.StartsAtUtc);
        Assert.Equal(T0.AddMinutes(20), session.EndsAtUtc);
        Assert.Equal(20, session.DurationMinutes);
        Assert.Equal(AppointmentStatus.Scheduled, session.Status);
    }

    private static EquipmentBoardItem Compose(
        EquipmentBoardMachineRow machine,
        EquipmentBoardSessionRow[] sessions,
        DateTimeOffset now
    )
    {
        return EquipmentBoardService.Compose(machine, sessions, sessions, now, null, _ => true);
    }

    private static EquipmentBoardMachineRow Machine()
    {
        return new EquipmentBoardMachineRow(
            Guid.NewGuid(),
            "Solário",
            true,
            false,
            5,
            null,
            Guid.NewGuid(),
            "Solário 20 min",
            20
        );
    }

    private static EquipmentBoardSessionRow Session(Guid machine, int start, int end, int busyUntil)
    {
        return new EquipmentBoardSessionRow(
            Guid.NewGuid(),
            machine,
            Practitioner,
            T0.AddMinutes(start),
            T0.AddMinutes(end),
            T0.AddMinutes(busyUntil),
            "Paciente Fictício",
            "Solário 20 min",
            AppointmentStatus.Scheduled
        );
    }
}
