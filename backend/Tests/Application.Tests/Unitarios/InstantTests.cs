using GabineteFlow.Application.Services;
using GabineteFlow.Domain.Exceptions;

namespace GabineteFlow.Application.Tests.Unitarios;

public sealed class InstantTests
{
    [Theory]
    [InlineData("2026-10-02T15:00:00")]
    [InlineData("2026-10-02")]
    [InlineData("invalid")]
    public void Missing_offset_is_rejected(string value)
    {
        Assert.Throws<DomainException>(() => ClinicApplication.ParseInstant(value));
    }

    [Fact]
    public void Explicit_offset_is_normalized()
    {
        Assert.Equal(
            new DateTimeOffset(2026, 10, 2, 14, 0, 0, TimeSpan.Zero),
            ClinicApplication.ParseInstant("2026-10-02T15:00:00+01:00")
        );
    }
}
