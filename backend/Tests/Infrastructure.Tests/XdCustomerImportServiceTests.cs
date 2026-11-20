using GabineteFlow.Domain.Exceptions;
using GabineteFlow.Infrastructure.Services;

namespace GabineteFlow.Infrastructure.Tests;

public sealed class XdCustomerImportServiceTests
{
    [Fact]
    public async Task TrySyncAsync_treats_ConflictException_and_StaleVersionException_as_busy_and_propagates_other_errors()
    {
        Assert.True(await XdCustomerImportService.TrySyncAsync(() => Task.CompletedTask));
        Assert.False(
            await XdCustomerImportService.TrySyncAsync(() =>
                Task.FromException(new ConflictException("Lease ocupado"))
            )
        );
        Assert.False(
            await XdCustomerImportService.TrySyncAsync(() => Task.FromException(new StaleVersionException()))
        );
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            XdCustomerImportService.TrySyncAsync(() =>
                Task.FromException(new InvalidOperationException("Falha inesperada"))
            )
        );
    }
}
