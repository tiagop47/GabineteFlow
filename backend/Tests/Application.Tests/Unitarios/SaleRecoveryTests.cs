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
    public async Task Reading_by_key_only_reads_the_requested_clinic_and_forwards_cancellation()
    {
        var clinic = Guid.NewGuid();
        var store = new Mock<ISalesRepository>(MockBehavior.Strict);
        var clinics = new Mock<IClinicRepository>(MockBehavior.Strict);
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
        store.Verify(x => x.FindSaleByKeyAsync(clinic, "sale-key", cancellation.Token), Times.Once);
        store.VerifyNoOtherCalls();
        clinics.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task An_unknown_key_in_the_requested_clinic_is_not_found_without_writing()
    {
        var clinic = Guid.NewGuid();
        var otherClinic = Guid.NewGuid();
        var store = new Mock<ISalesRepository>(MockBehavior.Strict);
        var clinics = new Mock<IClinicRepository>(MockBehavior.Strict);
        store
            .Setup(x => x.FindSaleByKeyAsync(clinic, "other-clinic-key", default))
            .ReturnsAsync((SaleView?)null);
        var service = new SalesService(store.Object, clinics.Object, TimeProvider.System);

        await Assert.ThrowsAsync<NotFoundException>(() =>
            service.GetSaleByKeyAsync(clinic, "other-clinic-key", default)
        );
        store.Verify(x => x.FindSaleByKeyAsync(clinic, "other-clinic-key", default), Times.Once);
        store.Verify(
            x => x.FindSaleByKeyAsync(otherClinic, It.IsAny<string>(), It.IsAny<CancellationToken>()),
            Times.Never
        );
        store.VerifyNoOtherCalls();
        clinics.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    public async Task Empty_keys_are_rejected_before_reading(string? key) => await InvalidKey(key!);

    [Fact]
    public async Task Overlong_keys_are_rejected_before_reading() =>
        await InvalidKey(new string('k', Sale.MaxIdempotencyKeyLength + 1));

    private static async Task InvalidKey(string key)
    {
        var store = new Mock<ISalesRepository>(MockBehavior.Strict);
        var clinics = new Mock<IClinicRepository>(MockBehavior.Strict);
        var service = new SalesService(store.Object, clinics.Object, TimeProvider.System);

        await Assert.ThrowsAsync<DomainException>(() =>
            service.GetSaleByKeyAsync(Guid.NewGuid(), key, default)
        );
        store.VerifyNoOtherCalls();
        clinics.VerifyNoOtherCalls();
    }
}
