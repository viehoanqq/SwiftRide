using SwiftRide.Contracts.Events;
using TripService.Application.DTOs;
using TripService.Application.Exceptions;
using TripService.Application.Interfaces;
using TripService.Application.Options;
using TripService.Domain.Entities;
using TripService.Domain.Enums;

namespace TripService.Application.Services;

internal sealed class TripDriverWorkflowService(
    ITripRepository trips,
    IDriverStatusClient driverStatusClient,
    TripWorkflowOptions? workflowOptions,
    TripConfirmationHelper confirmationHelper)
{
    public async Task<IReadOnlyList<DriverOfferDto>> GetOffersAsync(
        Guid driverId,
        CancellationToken cancellationToken)
    {
        var tripsWithOffers = await trips.GetTripsWithPendingOffersForDriverAsync(driverId, cancellationToken);
        var result = new List<DriverOfferDto>();
        foreach (var t in tripsWithOffers)
        {
            var offer = t.Offers.FirstOrDefault(o => o.DriverId == driverId && o.Status == OfferStatus.Pending);
            if (offer == null) continue;

            result.Add(new DriverOfferDto(
                offer.Id,
                t.Id,
                new LocationDto((double)t.Location.PickupLat, (double)t.Location.PickupLng, t.Location.PickupAddress),
                new LocationDto((double)t.Location.DropoffLat, (double)t.Location.DropoffLng, t.Location.DropoffAddress),
                t.Fare?.Price ?? 0,
                offer.DistanceToPickupKm,
                new DateTimeOffset(DateTime.SpecifyKind(offer.CreatedAt, DateTimeKind.Utc))
            ));
        }
        return result;
    }

    public async Task<TripDetailDto?> GetCurrentTripAsync(Guid driverId, CancellationToken cancellationToken)
    {
        var trip = await trips.GetActiveByDriverAsync(driverId, cancellationToken);
        return trip?.ToTripDetailDto();
    }

    public async Task<TripDriverActionResponse> AcceptOfferAsync(
        Guid tripId,
        Guid driverId,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var trip = await trips.GetByIdAsync(tripId)
            ?? throw new NotFoundException("TRIP_NOT_FOUND", "Không tìm thấy chuyến đi.");

        if (!trip.Offers.Any(offer => offer.DriverId == driverId))
            throw new ForbiddenException("FORBIDDEN", "Bạn không được mời nhận chuyến đi này.");

        // Domain kiểm tra trạng thái Trip, đúng offer Pending, cập nhật offer và ghi history.
        trip.AcceptOffer(driverId);
        trips.AddOutboxEvent(new TripAccepted(
            Guid.NewGuid(), trip.Id, null, DateTime.UtcNow, trip.Id, driverId));
        await trips.SaveChangesAsync();

        return new TripDriverActionResponse(trip.Status.ToString());
    }

    public async Task<TripDriverActionResponse> RejectOfferAsync(
        Guid tripId,
        Guid driverId,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var trip = await GetDriverTripAsync(tripId, driverId, false);
        trip.RejectOffer(driverId);
        var maxAttempts = workflowOptions?.MaxOfferAttempts ?? 2;
        if (trip.Offers.Count >= maxAttempts)
            trip.MarkFailed();
        else
            confirmationHelper.RequestMatch(trip);

        await trips.SaveChangesAsync();
        return new TripDriverActionResponse(trip.Status.ToString());
    }

    public Task<TripDriverActionResponse> MarkEnRouteAsync(
        Guid tripId, Guid driverId, CancellationToken cancellationToken)
        => ApplyDriverActionAsync(tripId, driverId, trip => trip.MarkEnRoute(), cancellationToken);

    public Task<TripDriverActionResponse> MarkPickedUpAsync(
        Guid tripId, Guid driverId, CancellationToken cancellationToken)
        => ApplyDriverActionAsync(tripId, driverId, trip => trip.MarkPickedUp(), cancellationToken);

    public async Task<TripDriverActionResponse> UpdateTripStatusAsync(
        Guid tripId,
        TripStatus status,
        CancellationToken cancellationToken)
    {
        var trip = await trips.GetByIdAsync(tripId)
            ?? throw new NotFoundException("TRIP_NOT_FOUND", $"Không tìm thấy chuyến đi với ID {tripId}");

        if (status == TripStatus.EnRoute) trip.MarkEnRoute();
        else if (status == TripStatus.PickedUp) trip.MarkPickedUp();
        else if (status == TripStatus.DroppedOff) trip.MarkDroppedOff();

        await trips.SaveChangesAsync();
        return new TripDriverActionResponse(trip.Status.ToString());
    }

    public async Task<Trip> GetDriverTripAsync(Guid tripId, Guid driverId, bool requireAccepted)
    {
        var trip = await trips.GetByIdAsync(tripId)
            ?? throw new NotFoundException("TRIP_NOT_FOUND", "Không tìm thấy chuyến đi.");
        if (!trip.Offers.Any(o => o.DriverId == driverId &&
                (!requireAccepted || o.Status == OfferStatus.Accepted)))
            throw new ForbiddenException("FORBIDDEN", "Bạn không có quyền thao tác trên chuyến đi này.");
        return trip;
    }

    private async Task<TripDriverActionResponse> ApplyDriverActionAsync(
        Guid tripId, Guid driverId, Action<Trip> action, CancellationToken cancellationToken,
        DriverAvailabilityStatus? matchingStatus = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var trip = await GetDriverTripAsync(tripId, driverId, true);
        action(trip);
        await trips.SaveChangesAsync();
        if (matchingStatus.HasValue)
            await driverStatusClient.SetStatusAsync(driverId, matchingStatus.Value, cancellationToken);
        return new TripDriverActionResponse(trip.Status.ToString());
    }
}
