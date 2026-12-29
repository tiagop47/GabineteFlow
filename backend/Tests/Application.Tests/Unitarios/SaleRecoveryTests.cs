using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Application.Services;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Domain.Enums;
using GabineteFlow.Domain.Exceptions;
using Moq;

namespace GabineteFlow.Application.Tests.Unitarios;

public sealed class SaleRecoveryTests
{
    [Fact]
    public async Task Recovering_a_sale_trims_the_key_and_returns_the_sale_from_the_requested_clinic()
    {
        var clinic = Guid.NewGuid();
        var store = new Mock<ISalesRepository>();
        var clinics = new Mock<IClinicRepository>();
        using var cancellation = new CancellationTokenSource();
        var sale = new SaleView(
            Guid.NewGuid(),
            "V-1",
            null,
            null,
            PaymentMethod.Cash,
            10m,
            DateTimeOffset.UtcNow,
            null,
            null,
            []
        );
        store.Setup(x => x.FindSaleByKeyAsync(clinic, "sale-key", cancellation.Token)).ReturnsAsync(sale);
        var service = new SalesService(store.Object, clinics.Object, TimeProvider.System);

        Assert.Same(sale, await service.GetSaleByKeyAsync(clinic, " sale-key ", cancellation.Token));
        NoSaleWritten(store);
    }

    [Fact]
    public async Task An_unknown_key_in_the_requested_clinic_is_not_found_without_writing()
    {
        var clinic = Guid.NewGuid();
        var otherClinic = Guid.NewGuid();
        var store = new Mock<ISalesRepository>();
        var clinics = new Mock<IClinicRepository>();
        store
            .Setup(x =>
                x.FindSaleByKeyAsync(It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<CancellationToken>())
            )
            .ReturnsAsync(
                (Guid requestedClinic, string _, CancellationToken _) =>
                    requestedClinic == otherClinic
                        ? new SaleView(
                            Guid.NewGuid(),
                            "Other clinic",
                            null,
                            null,
                            PaymentMethod.Cash,
                            99m,
                            DateTimeOffset.UtcNow,
                            null,
                            null,
                            []
                        )
                        : null
            );
        var service = new SalesService(store.Object, clinics.Object, TimeProvider.System);

        await Assert.ThrowsAsync<NotFoundException>(() =>
            service.GetSaleByKeyAsync(clinic, "other-clinic-key", default)
        );

        NoSaleWritten(store);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    public async Task Empty_keys_are_rejected_before_reading(string? key)
    {
        await InvalidKey(key!);
    }

    [Fact]
    public async Task Overlong_keys_are_rejected_before_reading()
    {
        await InvalidKey(new string('k', Sale.MaxIdempotencyKeyLength + 1));
    }

    private static async Task InvalidKey(string key)
    {
        var store = new Mock<ISalesRepository>();
        var clinics = new Mock<IClinicRepository>();
        var service = new SalesService(store.Object, clinics.Object, TimeProvider.System);

        await Assert.ThrowsAsync<DomainException>(() =>
            service.GetSaleByKeyAsync(Guid.NewGuid(), key, default)
        );
        NoSaleWritten(store);
    }

    private static void NoSaleWritten(Mock<ISalesRepository> store)
    {
        store.Verify(
            x =>
                x.AddSaleAsync(
                    It.IsAny<ClinicContext>(),
                    It.IsAny<Sale>(),
                    It.IsAny<CashMovement>(),
                    It.IsAny<DateOnly>(),
                    It.IsAny<CancellationToken>()
                ),
            Times.Never
        );
    }
}
