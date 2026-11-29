using System.Text.Json;
using SwiftRide.Contracts.Payments;
using TripService.Application.Exceptions;
using TripService.Application.Services;
using TripService.Domain.Entities;
using TripService.Domain.Enums;
using TripService.Domain.Exceptions;
using DomainPaymentMethod = TripService.Domain.Enums.PaymentMethod;

namespace TripService.Tests.Domain;

/// <summary>
/// Kiểm thử Domain State Pattern của Trip cho giai đoạn thanh toán:
/// PaymentPending -> Paid / PaymentFailed, kiểm tra idempotent khi nhận trùng event
/// và ngăn ghi đè trạng thái cuối đã chốt.
/// </summary>
public class TripPaymentStateTests
{
    private static Trip CreateOfferedTrip()
    {
        var driverId = Guid.NewGuid();
        var trip = Trip.Create(Guid.NewGuid(), new TripLocation
        {
            PickupLat = 10.77m,
            PickupLng = 106.69m,
            PickupAddress = "Điểm đón",
            DropoffLat = 10.78m,
            DropoffLng = 106.70m,
            DropoffAddress = "Điểm đến"
        });
        trip.MarkQuoted(new TripFare
        {
            QuoteId = Guid.NewGuid().ToString(),
            Price = 50000m,
            DistanceKm = 5,
            DurationMin = 10,
            Strategy = "Standard",
            Status = FareStatus.Pending,
            QuotedAt = DateTime.UtcNow
        });
        trip.Confirm(DomainPaymentMethod.Wallet);
        trip.OfferDriver(driverId, 1, 1.5);
        return trip;
    }

    private static Trip CreatePaymentPendingTrip()
    {
        var trip = CreateOfferedTrip();
        var driverId = trip.Offers[0].DriverId;
        trip.AcceptOffer(driverId);
        trip.MarkEnRoute();
        trip.MarkPickedUp();
        trip.MarkDroppedOff(); // Chuyển sang PaymentPending
        return trip;
    }

    [Theory]
    [InlineData(PaymentState.SUCCEEDED, TripStatus.Paid)]
    [InlineData(PaymentState.FAILED, TripStatus.PaymentFailed)]
    public void FinalResult_AddsExactlyOneHistory_AndReplayDoesNothing(PaymentState result, TripStatus expected)
    {
        // Arrange: chuyến đang chờ kết quả thanh toán (PaymentPending)
        var trip = CreatePaymentPendingTrip();
        var historyBefore = trip.History.Count;

        // Act: áp kết quả lần 1
        PaymentResultMapping.Apply(trip, result);

        // Assert: đổi đúng trạng thái và ghi thêm đúng 1 dòng lịch sử
        Assert.Equal(expected, trip.Status);
        Assert.Equal(historyBefore + 1, trip.History.Count);
        Assert.Equal(TripStatus.PaymentPending, trip.History[^1].FromStatus);
        Assert.Equal(expected, trip.History[^1].ToStatus);

        // Act & Assert: nhận trùng kết quả (replay) phải giữ nguyên không thay đổi gì
        var snapshot = JsonSerializer.Serialize(trip);
        PaymentResultMapping.Apply(trip, result);
        PaymentResultMapping.Apply(trip, PaymentState.PENDING);
        Assert.Equal(snapshot, JsonSerializer.Serialize(trip));
    }

    [Fact]
    public void Pending_DoesNotInventFailure()
    {
        // Arrange & Act: kết quả vẫn PENDING (ví dụ thẻ Unknown) -> giữ nguyên PaymentPending
        var trip = CreatePaymentPendingTrip();
        var snapshot = JsonSerializer.Serialize(trip);

        PaymentResultMapping.Apply(trip, PaymentState.PENDING);

        // Assert
        Assert.Equal(snapshot, JsonSerializer.Serialize(trip));
    }

    [Fact]
    public void Refund_KeepsPaidTrip_AndRejectsUnpaidTrip()
    {
        // Arrange
        var trip = CreatePaymentPendingTrip();

        // Act & Assert: chưa Paid thì không được áp REFUNDED
        Assert.Throws<DownstreamException>(() => PaymentResultMapping.Apply(trip, PaymentState.REFUNDED));

        // Đã Paid thì giữ nguyên trạng thái khi mapping đối soát
        trip.MarkPaid();
        var snapshot = JsonSerializer.Serialize(trip);
        PaymentResultMapping.Apply(trip, PaymentState.REFUNDED);
        Assert.Equal(snapshot, JsonSerializer.Serialize(trip));
    }

    [Theory]
    [InlineData(PaymentState.SUCCEEDED)]
    [InlineData(PaymentState.FAILED)]
    public void BeforeDropoff_RejectsFinalResult(PaymentState result)
    {
        // Arrange: chuyến mới ở DriverOffered, chưa dropoff
        var trip = CreateOfferedTrip();
        var snapshot = JsonSerializer.Serialize(trip);

        // Act & Assert: Domain State chặn chuyển sang Paid/PaymentFailed trước khi dropoff
        Assert.Throws<InvalidTripStateException>(() => PaymentResultMapping.Apply(trip, result));
        Assert.Equal(snapshot, JsonSerializer.Serialize(trip));
    }

    [Fact]
    public void ContradictoryFinalResult_CannotOverwritePaid()
    {
        // Arrange
        var trip = CreatePaymentPendingTrip();
        trip.MarkPaid();

        // Act & Assert: đã Paid thì không thể bị ghi đè sang PaymentFailed hay trạng thái lạ
        Assert.Throws<InvalidTripStateException>(() => trip.MarkPaymentFailed());
        Assert.Throws<DownstreamException>(() => PaymentResultMapping.Apply(trip, (PaymentState)999));
        Assert.Equal(TripStatus.Paid, trip.Status);
    }
}
