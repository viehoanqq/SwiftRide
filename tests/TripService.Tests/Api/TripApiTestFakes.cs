using System.Text.Json;
using SwiftRide.Contracts.Events;
using TripService.Application.DTOs;
using TripService.Application.Interfaces;
using TripService.Application.Sagas;
using TripService.Domain.Entities;
using TripService.Domain.Enums;

namespace TripService.Tests.Api;

// A committed snapshot store, not EF: each request works with detached copies until SaveChanges.
public sealed class TripStore
{
    public Dictionary<Guid, Trip> Committed { get; } = new();
    public List<IIntegrationEvent> Events { get; } = [];
    public Dictionary<Guid, ProcessedPaymentResult> ProcessedPaymentResults { get; } = new();
    public Dictionary<Guid, PaymentSagaInstance> Sagas { get; } = new();
    public List<PaymentSagaInstance> PendingSagas { get; } = [];
    public Exception? SaveFailure { get; set; }
    public static Trip Copy(Trip trip)
    {
        var copy = JsonSerializer.Deserialize<Trip>(JsonSerializer.Serialize(trip))!;
        typeof(Trip).GetProperty(nameof(Trip.Status))!.SetValue(copy, trip.Status);
        return copy;
    }
}

internal sealed class MemoryTripRepository(TripStore store) : ITripRepository
{
    private readonly Dictionary<Guid, Trip> tracked = new();
    private readonly List<IIntegrationEvent> pendingEvents = [];
    private readonly List<ProcessedPaymentResult> pendingPaymentResults = [];
    private static bool Active(Trip t) => t.Status is not
        (TripStatus.Paid or TripStatus.Cancelled or TripStatus.Failed or TripStatus.PaymentFailed);
    private Trip Track(Trip t)
    {
        if (!tracked.TryGetValue(t.Id, out var copy)) tracked[t.Id] = copy = TripStore.Copy(t);
        return copy;
    }
    public Task AddAsync(Trip trip) { tracked[trip.Id] = trip; return Task.CompletedTask; }
    public void AddOffer(TripDriverOffer offer) { }
    public void AddOutboxEvent(IIntegrationEvent integrationEvent) => pendingEvents.Add(integrationEvent);
    public Task<RideCompleted?> GetRideCompletedAsync(Guid eventId, CancellationToken ct) => Task.FromResult(
        store.Events.OfType<RideCompleted>().FirstOrDefault(e => e.EventId == eventId));
    public Task<ProcessedPaymentResult?> GetProcessedPaymentResultAsync(Guid eventId, CancellationToken ct) => Task.FromResult(
        store.ProcessedPaymentResults.GetValueOrDefault(eventId));
    public void AddProcessedPaymentResult(ProcessedPaymentResult result) => pendingPaymentResults.Add(result);
    public Task<Trip?> GetByIdAsync(Guid id) => Task.FromResult(
        store.Committed.TryGetValue(id, out var trip) ? Track(trip) : null);
    public Task<Trip?> GetActiveByRiderAsync(Guid riderId) => Task.FromResult(
        store.Committed.Values.Where(t => t.RiderId == riderId && Active(t)).Select(Track).FirstOrDefault());
    public Task<IReadOnlyList<Trip>> GetTripsWithPendingOffersForDriverAsync(Guid driverId, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<Trip>>(store.Committed.Values.Where(t => t.Status == TripStatus.DriverOffered &&
            t.Offers.Any(o => o.DriverId == driverId && o.Status == OfferStatus.Pending)).Select(Track).ToList());
    public Task<Trip?> GetActiveByDriverAsync(Guid driverId, CancellationToken ct) => Task.FromResult(
        store.Committed.Values.Where(t => Active(t) && t.Offers.Any(o => o.DriverId == driverId &&
            o.Status == OfferStatus.Accepted)).Select(Track).FirstOrDefault());
    public Task SaveChangesAsync()
    {
        if (store.SaveFailure is not null) throw store.SaveFailure;
        foreach (var trip in tracked.Values)
        {
            foreach (var offer in trip.Offers) offer.DriverName = "Driver";
            for (var i = 0; i < trip.History.Count; i++) trip.History[i].Id = i + 1;
            store.Committed[trip.Id] = TripStore.Copy(trip);
        }
        store.Events.AddRange(pendingEvents);
        pendingEvents.Clear();
        foreach (var saga in store.PendingSagas) store.Sagas[saga.TripId] = saga;
        store.PendingSagas.Clear();
        foreach (var result in pendingPaymentResults)
            store.ProcessedPaymentResults.Add(result.EventId, result);
        pendingPaymentResults.Clear();
        return Task.CompletedTask;
    }
}

internal sealed class MemoryPaymentSagaRepository(TripStore store, ITripRepository trips) : IPaymentSagaRepository
{
    public Task<PaymentSagaInstance?> GetByTripIdAsync(Guid tripId, CancellationToken ct) =>
        Task.FromResult(store.Sagas.GetValueOrDefault(tripId));
    public void Add(PaymentSagaInstance saga) => store.PendingSagas.Add(saga);
    public Task SaveChangesAsync(CancellationToken ct) => trips.SaveChangesAsync();
}
