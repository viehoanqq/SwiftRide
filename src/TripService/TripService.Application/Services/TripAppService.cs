using SwiftRide.Contracts.Events;
using TripService.Application.DTOs;
using TripService.Application.Exceptions;
using TripService.Application.Interfaces;
using TripService.Application.Options;
using TripService.Application.Sagas;
using TripService.Domain.Entities;
using TripService.Domain.Enums;
using TripService.Domain.Exceptions;
using PaymentMethod = TripService.Domain.Enums.PaymentMethod;

namespace TripService.Application.Services;

public class TripAppService : ITripDriverWorkflow
{
    private readonly TripConfirmationHelper _confirmation;
    private readonly TripDriverWorkflowService _driverWorkflow;
    private readonly TripDropoffPaymentService _dropoffPayment;

    public TripAppService(
        ITripRepository trips,
        IDriverStatusClient driverStatusClient,
        TripWorkflowOptions? workflowOptions = null,
        IPaymentSagaRepository? paymentSagas = null,
        IPaymentClient? paymentClient = null)
    {
        this.trips = trips;
        _confirmation = new TripConfirmationHelper(trips, workflowOptions, paymentClient);
        _driverWorkflow = new TripDriverWorkflowService(trips, driverStatusClient, workflowOptions, _confirmation);
        _dropoffPayment = new TripDropoffPaymentService(trips, workflowOptions, paymentSagas, _driverWorkflow);
    }

    private readonly ITripRepository trips;

    // Requested + QuoteRequested commit together; Matching returns the quote asynchronously.
    public async Task<CreateTripResponse> CreateAsync(Guid riderId, CreateTripRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        ValidateLocation(request.Pickup, "Điểm đón");
        ValidateLocation(request.Dropoff, "Điểm đến");

        if (await trips.GetActiveByRiderAsync(riderId) is not null)
            throw new ConflictException("ACTIVE_TRIP_EXISTS", "Bạn đang có chuyến đi chưa kết thúc.");

        var pickup = request.Pickup;
        var dropoff = request.Dropoff;
        var trip = Trip.Create(riderId, new TripLocation
        {
            PickupLat = (decimal)pickup.Lat,
            PickupLng = (decimal)pickup.Lng,
            PickupAddress = pickup.Address.Trim(),
            DropoffLat = (decimal)dropoff.Lat,
            DropoffLng = (decimal)dropoff.Lng,
            DropoffAddress = dropoff.Address.Trim()
        });

        trips.AddOutboxEvent(new QuoteRequested(
            Guid.NewGuid(), trip.Id, null, DateTime.UtcNow, trip.Id,
            pickup.Lat, pickup.Lng, dropoff.Lat, dropoff.Lng));

        await trips.AddAsync(trip);
        await trips.SaveChangesAsync();

        return new CreateTripResponse(trip.Id, trip.Status.ToString(),
            trip.Fare?.Price, trip.Fare?.DistanceKm, trip.Fare?.DurationMin, trip.Fare?.Strategy);
    }

    public async Task<TripDetailDto?> GetCurrentAsync(Guid riderId) =>
        (await trips.GetActiveByRiderAsync(riderId))?.ToTripDetailDto();

    public async Task<ConfirmTripResponse> ConfirmAsync(Guid tripId, Guid riderId, ConfirmTripRequest request,
        CancellationToken cancellationToken = default)
    {
        // Keep legacy accept=false callers on the same authorized cancellation path.
        if (!request.Accept)
            return new ConfirmTripResponse((await CancelAsync(tripId, riderId)).Status);

        var trip = await trips.GetByIdAsync(tripId)
            ?? throw new NotFoundException("TRIP_NOT_FOUND", $"Không tìm thấy chuyến đi với ID {tripId}");

        if (trip.RiderId != riderId)
            throw new ForbiddenException("FORBIDDEN", "Bạn không có quyền thao tác trên chuyến đi này.");

        if (trip.Status != TripStatus.Quoted)
            throw new InvalidTripStateException(
                $"INVALID_TRIP_STATE: Không thể xác nhận hoặc từ chối chuyến đi khi đang ở trạng thái '{trip.Status}'.");

        await _confirmation.EnsureQuoteNotExpiredAsync(trip);
        var paymentMethod = _confirmation.ValidatePaymentRequest(request);
        if (paymentMethod == PaymentMethod.Wallet)
            await _confirmation.EnsureSufficientWalletBalanceAsync(trip, cancellationToken);

        trip.Confirm(paymentMethod);
        trip.Fare!.CardToken = request.CardToken;
        _confirmation.RequestMatch(trip);

        await trips.SaveChangesAsync();
        return new ConfirmTripResponse(trip.Status.ToString());
    }

    // Rider của chuyến và tài xế đang được offer hoặc đã nhận chuyến mới được xem chi tiết.
    public async Task<TripDetailDto> GetByIdAsync(Guid tripId, Guid userId, string role)
    {
        var trip = await trips.GetByIdAsync(tripId)
            ?? throw new NotFoundException("TRIP_NOT_FOUND", $"Không tìm thấy chuyến đi với ID {tripId}");

        var isRiderOwner = string.Equals(role, "Rider", StringComparison.OrdinalIgnoreCase) && trip.RiderId == userId;
        var isAssignedDriver = string.Equals(role, "Driver", StringComparison.OrdinalIgnoreCase)
            && trip.Offers.Any(o => o.DriverId == userId && o.Status is OfferStatus.Pending or OfferStatus.Accepted);

        if (!isRiderOwner && !isAssignedDriver)
            throw new ForbiddenException("FORBIDDEN", "Bạn không có quyền xem chi tiết chuyến đi này.");

        return trip.ToTripDetailDto();
    }

    public async Task<CancelTripResponse> CancelAsync(Guid tripId, Guid riderId)
    {
        var trip = await trips.GetByIdAsync(tripId)
            ?? throw new NotFoundException("TRIP_NOT_FOUND", "Không tìm thấy chuyến đi.");
        if (trip.RiderId != riderId)
            throw new ForbiddenException("FORBIDDEN", "Bạn không có quyền hủy chuyến đi này.");

        if (trip.Status == TripStatus.Cancelled)
            return new CancelTripResponse(trip.Status.ToString());
        if (trip.Status is not (TripStatus.Requested or TripStatus.Quoted or TripStatus.FindingDriver))
            throw new InvalidTripStateException(
                $"INVALID_TRIP_STATE: Không thể hủy chuyến đi khi đang ở trạng thái '{trip.Status}'.");

        trip.Cancel();
        await trips.SaveChangesAsync(); // RowVersion prevents overwriting a concurrent match result.
        return new CancelTripResponse(trip.Status.ToString());
    }

    public Task<IReadOnlyList<DriverOfferDto>> GetOffersAsync(Guid driverId, CancellationToken ct) => _driverWorkflow.GetOffersAsync(driverId, ct);
    public Task<TripDetailDto?> GetCurrentTripAsync(Guid driverId, CancellationToken ct) => _driverWorkflow.GetCurrentTripAsync(driverId, ct);
    public Task<TripDriverActionResponse> AcceptOfferAsync(Guid tripId, Guid driverId, CancellationToken ct) => _driverWorkflow.AcceptOfferAsync(tripId, driverId, ct);
    public Task<TripDriverActionResponse> RejectOfferAsync(Guid tripId, Guid driverId, CancellationToken ct) => _driverWorkflow.RejectOfferAsync(tripId, driverId, ct);
    public Task<TripDriverActionResponse> MarkEnRouteAsync(Guid tripId, Guid driverId, CancellationToken ct) => _driverWorkflow.MarkEnRouteAsync(tripId, driverId, ct);
    public Task<TripDriverActionResponse> MarkPickedUpAsync(Guid tripId, Guid driverId, CancellationToken ct) => _driverWorkflow.MarkPickedUpAsync(tripId, driverId, ct);
    public Task<TripDriverActionResponse> MarkDroppedOffAsync(Guid tripId, Guid driverId, CancellationToken ct) => _dropoffPayment.MarkDroppedOffAsync(tripId, driverId, ct);
    public Task<TripDriverActionResponse> UpdateTripStatusAsync(Guid tripId, TripStatus status, CancellationToken ct) => _driverWorkflow.UpdateTripStatusAsync(tripId, status, ct);

    private static void ValidateLocation(LocationDto? loc, string label)
    {
        if (loc is null || !double.IsFinite(loc.Lat) || !double.IsFinite(loc.Lng) ||
            loc.Lat is < -90 or > 90 || loc.Lng is < -180 or > 180 || string.IsNullOrWhiteSpace(loc.Address))
            throw new ValidationException($"{label} phải có tọa độ và địa chỉ hợp lệ.");
    }
}
