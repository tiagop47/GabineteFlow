using System.Text.Json;
using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Application.Services;
using GabineteFlow.Domain.Exceptions;
using Moq;

namespace GabineteFlow.Application.Tests.Unitarios;

public sealed class CashOpeningServiceTests
{
    [Fact]
    public async Task A_confirmation_from_yesterday_cannot_open_today()
    {
        var context = new ClinicContext(Guid.NewGuid(), "rececao");
        var store = new Mock<ICashOpeningRepository>();
        var clinics = new Mock<IClinicRepository>();
        clinics
            .Setup(x => x.GetWorkspaceAsync(context.ClinicId, default))
            .ReturnsAsync(new WorkspaceView(context.ClinicId, "Teste", "Europe/Lisbon"));
        var service = new CashOpeningService(store.Object, clinics.Object, new MidnightClock());
        var request = JsonSerializer.Deserialize<OpenCashRegister>(
            """{"amount":50,"date":"2026-07-24"}""",
            JsonSerializerOptions.Web
        )!;

        await Assert.ThrowsAsync<ConflictException>(() => service.OpenAsync(context, request, default));
        store.VerifyNoOtherCalls();
    }

    private sealed class MidnightClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow()
        {
            return new DateTimeOffset(2026, 7, 24, 23, 0, 1, TimeSpan.Zero);
        }
    }
}
