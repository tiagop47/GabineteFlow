using GabineteFlow.Infrastructure.Repositories;

namespace GabineteFlow.Infrastructure.Tests;

public sealed class EquipmentRepositoryLocalTimeTests
{
    [Fact]
    public void Ambiguous_lisbon_fall_back_time_resolves_to_the_earliest_instant()
    {
        var zone = TimeZoneInfo.FindSystemTimeZoneById("Europe/Lisbon");
        // 2026-10-25 01:30 occurs twice in Lisbon: 00:30Z (+01:00) and 01:30Z (+00:00).
        var result = EquipmentRepository.LocalToUtc(new DateTime(2026, 10, 25, 1, 30, 0), zone);
        Assert.Equal(new DateTimeOffset(2026, 10, 25, 0, 30, 0, TimeSpan.Zero), result);
    }

    [Fact]
    public void Ambiguous_azores_fall_back_time_resolves_to_the_earliest_instant()
    {
        var zone = TimeZoneInfo.FindSystemTimeZoneById("Atlantic/Azores");
        // 2026-10-25 00:30 occurs twice in the Azores: 00:30Z (+00:00) and 01:30Z (-01:00).
        var result = EquipmentRepository.LocalToUtc(new DateTime(2026, 10, 25, 0, 30, 0), zone);
        Assert.Equal(new DateTimeOffset(2026, 10, 25, 0, 30, 0, TimeSpan.Zero), result);
    }

    [Fact]
    public void Invalid_lisbon_spring_forward_time_steps_forward_to_the_first_valid_minute()
    {
        var zone = TimeZoneInfo.FindSystemTimeZoneById("Europe/Lisbon");
        // 2026-03-29 01:30 does not exist in Lisbon (clocks jump 01:00 -> 02:00 at 01:00 UTC).
        var result = EquipmentRepository.LocalToUtc(new DateTime(2026, 3, 29, 1, 30, 0), zone);
        Assert.Equal(new DateTimeOffset(2026, 3, 29, 1, 0, 0, TimeSpan.Zero), result);
    }
}
