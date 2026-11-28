using Moq;
using SwiftRide.Contracts.Events;
using SwiftRide.Contracts.Payments;
using TripService.Application.DTOs;
using TripService.Application.Interfaces;
using TripService.Application.Services;
using TripService.Domain.Enums;
using TripService.Domain.Exceptions;
using PaymentMethod = TripService.Domain.Enums.PaymentMethod;

namespace TripService.Tests.Services;

public class TripConfirmTests
{
    private readonly Mock<ITripRepository> _mockTripRepo = new();
    private readonly Mock<IMatchingClient> _mockMatchingClient = new();
    private readonly Mock<IPaymentClient> _payment = new();
    private readonly TripAppService _service;

    public TripConfirmTests()
    {
        _payment.Setup(x => x.GetRiderBalanceAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Guid id, CancellationToken _) => new WalletBalanceResponse(id, 100000m));
        _service = new TripAppService(_mockTripRepo.Object, Mock.Of<IDriverStatusClient>(), paymentClient: _payment.Object);
    }

    [Fact]
    public async Task ConfirmAsync_ShouldCancelTrip_WhenAcceptIsFalse()
    {
        var riderId = Guid.NewGuid();
        var trip = TripConfirmWalletTests.CreateSampleQuotedTrip(riderId);
        _mockTripRepo.Setup(r => r.GetByIdAsync(trip.Id)).ReturnsAsync(trip);

        var response = await _service.ConfirmAsync(trip.Id, riderId, new ConfirmTripRequest(Accept: false, PaymentMethod: null));

        Assert.Equal("Cancelled", response.Status);
        Assert.Equal(TripStatus.Cancelled, trip.Status);
        Assert.NotNull(trip.Fare);
        Assert.Equal(FareStatus.Rejected, trip.Fare.Status);
        Assert.NotNull(trip.Fare.RespondedAt);
        Assert.Contains(trip.History, h => h.FromStatus == TripStatus.Quoted && h.ToStatus == TripStatus.Cancelled);
        _mockTripRepo.Verify(r => r.SaveChangesAsync(), Times.Once);
    }

    [Theory]
    [InlineData("WALLET", PaymentMethod.Wallet)]
    [InlineData("wallet", PaymentMethod.Wallet)]
    [InlineData("CARD", PaymentMethod.Card)]
    [InlineData("card", PaymentMethod.Card)]
    public async Task ConfirmAsync_ShouldAcceptFareAndSetPaymentMethod_WhenAcceptIsTrue(string paymentMethodInput, PaymentMethod expectedMethod)
    {
        var riderId = Guid.NewGuid();
        var trip = TripConfirmWalletTests.CreateSampleQuotedTrip(riderId);
        _mockTripRepo.Setup(r => r.GetByIdAsync(trip.Id)).ReturnsAsync(trip);

        var token = expectedMethod == PaymentMethod.Card ? "test-card-approved" : null;
        var response = await _service.ConfirmAsync(trip.Id, riderId, new ConfirmTripRequest(Accept: true, PaymentMethod: paymentMethodInput, CardToken: token));

        Assert.Equal("FindingDriver", response.Status);
        Assert.Equal(TripStatus.FindingDriver, trip.Status);
        Assert.NotNull(trip.Fare);
        Assert.Equal(FareStatus.Accepted, trip.Fare.Status);
        Assert.Equal(expectedMethod, trip.Fare.PaymentMethod);
        Assert.Equal(token, trip.Fare.CardToken);
        Assert.NotNull(trip.Fare.RespondedAt);
        Assert.Empty(trip.Offers);
        Assert.Equal(TripStatus.Quoted, trip.History[^1].FromStatus);
        Assert.Equal(TripStatus.FindingDriver, trip.History[^1].ToStatus);
        _mockTripRepo.Verify(r => r.AddOutboxEvent(It.Is<IIntegrationEvent>(
            e => e is MatchRequested && e.CorrelationId == trip.Id)), Times.Once);
        _mockMatchingClient.VerifyNoOtherCalls();
        _mockTripRepo.Verify(r => r.SaveChangesAsync(), Times.Once);
    }

    [Fact]
    public async Task ConfirmAsync_DuplicateDoesNotQueueAnotherRequest_AndPendingCanBeCancelled()
    {
        var riderId = Guid.NewGuid();
        var trip = TripConfirmWalletTests.CreateSampleQuotedTrip(riderId);
        _mockTripRepo.Setup(r => r.GetByIdAsync(trip.Id)).ReturnsAsync(trip);
        await _service.ConfirmAsync(trip.Id, riderId, new(true, "WALLET"));
        await Assert.ThrowsAsync<InvalidTripStateException>(() =>
            _service.ConfirmAsync(trip.Id, riderId, new(true, "WALLET")));
        _mockTripRepo.Verify(r => r.AddOutboxEvent(It.IsAny<IIntegrationEvent>()), Times.Once);
        var cancelled = await _service.ConfirmAsync(trip.Id, riderId, new(false, null));
        Assert.Equal("Cancelled", cancelled.Status);
        _mockMatchingClient.VerifyNoOtherCalls();
    }
}
