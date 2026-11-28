using Moq;
using SwiftRide.Contracts.Payments;
using TripService.Application.DTOs;
using TripService.Application.Exceptions;
using TripService.Application.Interfaces;
using TripService.Application.Services;
using TripService.Domain.Entities;
using TripService.Domain.Enums;
using TripService.Domain.Exceptions;
using PaymentMethod = TripService.Domain.Enums.PaymentMethod;

namespace TripService.Tests.Services;

public class TripConfirmValidationTests
{
    private readonly Mock<ITripRepository> _mockTripRepo = new();
    private readonly Mock<IPaymentClient> _payment = new();
    private readonly TripAppService _service;

    public TripConfirmValidationTests()
    {
        _payment.Setup(x => x.GetRiderBalanceAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Guid id, CancellationToken _) => new WalletBalanceResponse(id, 100000m));
        _service = new TripAppService(_mockTripRepo.Object, Mock.Of<IDriverStatusClient>(), paymentClient: _payment.Object);
    }

    [Fact]
    public async Task ConfirmAsync_RejectsMissingCardTokenAndWalletToken()
    {
        var riderId = Guid.NewGuid();
        var trip = TripConfirmWalletTests.CreateSampleQuotedTrip(riderId);
        _mockTripRepo.Setup(r => r.GetByIdAsync(trip.Id)).ReturnsAsync(trip);

        await Assert.ThrowsAsync<ValidationException>(() => _service.ConfirmAsync(trip.Id, riderId, new ConfirmTripRequest(true, "CARD")));
        await Assert.ThrowsAsync<ValidationException>(() => _service.ConfirmAsync(trip.Id, riderId, new ConfirmTripRequest(true, "WALLET", "test-card-approved")));

        Assert.Equal(TripStatus.Quoted, trip.Status);
        _mockTripRepo.Verify(r => r.SaveChangesAsync(), Times.Never);
    }

    [Fact]
    public async Task ConfirmAsync_ShouldThrowNotFound_WhenTripDoesNotExist()
    {
        var tripId = Guid.NewGuid();
        _mockTripRepo.Setup(r => r.GetByIdAsync(tripId)).ReturnsAsync((Trip?)null);

        var ex = await Assert.ThrowsAsync<NotFoundException>(() =>
            _service.ConfirmAsync(tripId, Guid.NewGuid(), new ConfirmTripRequest(Accept: true, PaymentMethod: "WALLET")));
        Assert.Equal("TRIP_NOT_FOUND", ex.Code);
        Assert.Equal(404, ex.StatusCode);
    }

    [Fact]
    public async Task ConfirmAsync_ShouldThrowForbidden_WhenUserIsNotTripRider()
    {
        var trip = TripConfirmWalletTests.CreateSampleQuotedTrip(Guid.NewGuid());
        _mockTripRepo.Setup(r => r.GetByIdAsync(trip.Id)).ReturnsAsync(trip);

        var ex = await Assert.ThrowsAsync<ForbiddenException>(() =>
            _service.ConfirmAsync(trip.Id, Guid.NewGuid(), new ConfirmTripRequest(Accept: true, PaymentMethod: "WALLET")));
        Assert.Equal("FORBIDDEN", ex.Code);
        Assert.Equal(403, ex.StatusCode);
    }

    [Theory]
    [InlineData(TripStatus.Requested, true)]
    [InlineData(TripStatus.DriverOffered, true)]
    [InlineData(TripStatus.DriverOffered, false)]
    [InlineData(TripStatus.Cancelled, true)]
    [InlineData(TripStatus.Failed, true)]
    [InlineData(TripStatus.Failed, false)]
    public async Task ConfirmAsync_ShouldThrowInvalidTripStateException_WhenStatusIsNotQuoted(TripStatus invalidStatus, bool accept)
    {
        var riderId = Guid.NewGuid();
        var trip = TripConfirmWalletTests.CreateSampleQuotedTrip(riderId);
        switch (invalidStatus)
        {
            case TripStatus.Requested: trip = Trip.Create(riderId, trip.Location); break;
            case TripStatus.DriverOffered:
                trip.Confirm(PaymentMethod.Wallet);
                trip.OfferDriver(Guid.NewGuid(), 1);
                break;
            case TripStatus.Cancelled: trip.Cancel(); break;
            case TripStatus.Failed: trip.MarkFailed(); break;
            default: throw new ArgumentOutOfRangeException(nameof(invalidStatus), invalidStatus, null);
        }
        _mockTripRepo.Setup(r => r.GetByIdAsync(trip.Id)).ReturnsAsync(trip);

        await Assert.ThrowsAsync<InvalidTripStateException>(() =>
            _service.ConfirmAsync(trip.Id, riderId, new ConfirmTripRequest(Accept: accept, PaymentMethod: accept ? "WALLET" : null)));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("CASH")]
    [InlineData("BITCOIN")]
    public async Task ConfirmAsync_ShouldThrowValidationException_WhenAcceptIsTrueAndPaymentMethodInvalid(string? invalidMethod)
    {
        var riderId = Guid.NewGuid();
        var trip = TripConfirmWalletTests.CreateSampleQuotedTrip(riderId);
        _mockTripRepo.Setup(r => r.GetByIdAsync(trip.Id)).ReturnsAsync(trip);

        var ex = await Assert.ThrowsAsync<ValidationException>(() =>
            _service.ConfirmAsync(trip.Id, riderId, new ConfirmTripRequest(Accept: true, PaymentMethod: invalidMethod)));
        Assert.Equal("VALIDATION_ERROR", ex.Code);
        Assert.Equal(400, ex.StatusCode);
    }
}
