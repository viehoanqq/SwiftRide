using Moq;
using SwiftRide.Contracts.Payments;
using TripService.Application.DTOs;
using TripService.Application.Exceptions;
using TripService.Application.Interfaces;
using TripService.Application.Services;
using TripService.Domain.Entities;
using TripService.Domain.Enums;

namespace TripService.Tests.Services;

public class TripConfirmWalletTests
{
    private readonly Mock<ITripRepository> _mockTripRepo = new();
    private readonly Mock<IPaymentClient> _payment = new();
    private readonly TripAppService _service;

    public TripConfirmWalletTests()
    {
        _payment.Setup(x => x.GetRiderBalanceAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Guid id, CancellationToken _) => new WalletBalanceResponse(id, 100000m));
        _service = new TripAppService(_mockTripRepo.Object, Mock.Of<IDriverStatusClient>(), paymentClient: _payment.Object);
    }

    internal static Trip CreateSampleQuotedTrip(Guid riderId)
    {
        var trip = Trip.Create(riderId, new TripLocation
        {
            PickupLat = 10.7725m, PickupLng = 106.6980m, PickupAddress = "Quận 1",
            DropoffLat = 10.7750m, DropoffLng = 10.7000m, DropoffAddress = "Quận 3"
        });
        trip.MarkQuoted(new TripFare
        {
            QuoteId = "quote-001", Price = 50000m, Status = FareStatus.Pending,
            Strategy = "Standard", DistanceKm = 3.0, DurationMin = 10.0, QuotedAt = DateTime.UtcNow.AddMinutes(-1)
        });
        return trip;
    }

    [Theory]
    [InlineData(49999, false)]
    [InlineData(50000, true)]
    public async Task WalletBalance_MustCoverStoredFare(decimal balance, bool accepted)
    {
        var trip = CreateSampleQuotedTrip(Guid.NewGuid());
        var quotedAt = trip.Fare!.QuotedAt;
        _mockTripRepo.Setup(r => r.GetByIdAsync(trip.Id)).ReturnsAsync(trip);
        _payment.Setup(p => p.GetRiderBalanceAsync(trip.RiderId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new WalletBalanceResponse(trip.RiderId, balance));
        if (accepted)
            Assert.Equal("FindingDriver", (await _service.ConfirmAsync(trip.Id, trip.RiderId, new(true, "WALLET"))).Status);
        else
        {
            var ex = await Assert.ThrowsAsync<ConflictException>(() => _service.ConfirmAsync(trip.Id, trip.RiderId, new(true, "WALLET")));
            Assert.Equal("INSUFFICIENT_FUNDS", ex.Code);
            Assert.Equal(TripStatus.Quoted, trip.Status);
            Assert.Equal(FareStatus.Pending, trip.Fare.Status);
            _mockTripRepo.Verify(r => r.SaveChangesAsync(), Times.Never);
            _mockTripRepo.Verify(r => r.AddOutboxEvent(It.IsAny<SwiftRide.Contracts.Events.IIntegrationEvent>()), Times.Never);
        }
        Assert.Equal(quotedAt, trip.Fare.QuotedAt);
    }

    [Fact]
    public async Task ExpiredQuote_CancelsBeforeCheckingWallet()
    {
        var trip = CreateSampleQuotedTrip(Guid.NewGuid());
        trip.Fare!.QuotedAt = DateTime.UtcNow.AddMinutes(-6);
        _mockTripRepo.Setup(r => r.GetByIdAsync(trip.Id)).ReturnsAsync(trip);
        var ex = await Assert.ThrowsAsync<ConflictException>(() => _service.ConfirmAsync(trip.Id, trip.RiderId, new(true, "WALLET")));
        Assert.Equal("QUOTE_EXPIRED", ex.Code);
        Assert.Equal(TripStatus.Cancelled, trip.Status);
        Assert.Equal(FareStatus.Rejected, trip.Fare.Status);
        _payment.VerifyNoOtherCalls();
        _mockTripRepo.Verify(r => r.SaveChangesAsync(), Times.Once);
    }

    [Fact]
    public async Task WalletUnavailable_DoesNotChangeTrip()
    {
        var trip = CreateSampleQuotedTrip(Guid.NewGuid());
        _mockTripRepo.Setup(r => r.GetByIdAsync(trip.Id)).ReturnsAsync(trip);
        _payment.Setup(p => p.GetRiderBalanceAsync(trip.RiderId, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new DownstreamException(504, "PAYMENT_TIMEOUT", "Timeout"));
        await Assert.ThrowsAsync<DownstreamException>(() => _service.ConfirmAsync(trip.Id, trip.RiderId, new(true, "WALLET")));
        Assert.Equal(TripStatus.Quoted, trip.Status);
        _mockTripRepo.Verify(r => r.SaveChangesAsync(), Times.Never);
    }
}
