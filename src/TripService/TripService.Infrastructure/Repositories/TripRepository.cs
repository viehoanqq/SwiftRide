using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using SwiftRide.Contracts.Events;
using TripService.Application.DTOs;
using TripService.Application.Interfaces;
using TripService.Domain.Entities;
using TripService.Domain.Enums;
using TripService.Infrastructure.Outbox;
using TripService.Infrastructure.Persistence;

namespace TripService.Infrastructure.Repositories;

public class TripRepository(TripDbContext db) : ITripRepository
{
    // Các trạng thái coi như chuyến đã kết thúc
    private static readonly TripStatus[] FinishedStatuses =
        [TripStatus.Paid, TripStatus.Cancelled, TripStatus.Failed, TripStatus.PaymentFailed,
            TripStatus.RefundPending, TripStatus.Refunded, TripStatus.RefundNeedsAttention];

    public async Task AddAsync(Trip trip) =>
        await db.Trips.AddAsync(trip);          // chỉ đưa vào context, chưa ghi DB

    public void AddOffer(TripDriverOffer offer) =>
        db.TripDriverOffers.Add(offer);

    public void AddOutboxEvent(IIntegrationEvent integrationEvent)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        if (integrationEvent.EventId == Guid.Empty || integrationEvent.CorrelationId == Guid.Empty ||
            integrationEvent.OccurredAt.Kind != DateTimeKind.Utc || integrationEvent.SchemaVersion < 1)
            throw new ArgumentException("Integration event metadata is invalid.", nameof(integrationEvent));
        if (integrationEvent is not (MatchRequested or QuoteRequested or TripAccepted or RideCompleted or TripClosed or ProcessPayment or ProcessPaymentTimedOut or RefundPayment))
            throw new ArgumentException("Unsupported Trip outbox event type.", nameof(integrationEvent));

        db.OutboxMessages.Add(new OutboxMessage
        {
            Id = integrationEvent.EventId,
            Type = integrationEvent.GetType().Name,
            Payload = JsonSerializer.Serialize(integrationEvent, integrationEvent.GetType()),
            CorrelationId = integrationEvent.CorrelationId,
            OccurredAt = integrationEvent.OccurredAt
        });
    }

    public async Task<RideCompleted?> GetRideCompletedAsync(Guid eventId, CancellationToken cancellationToken)
    {
        var payload = await db.OutboxMessages.AsNoTracking()
            .Where(m => m.Id == eventId && m.Type == nameof(RideCompleted))
            .Select(m => m.Payload).SingleOrDefaultAsync(cancellationToken);
        if (payload is null) return null;
        var ride = JsonSerializer.Deserialize<RideCompleted>(payload);
        return ride?.EventId == eventId ? ride : null;
    }

    public Task<ProcessedPaymentResult?> GetProcessedPaymentResultAsync(Guid eventId, CancellationToken cancellationToken) =>
        db.ProcessedPaymentResults.AsNoTracking()
            .Where(m => m.EventId == eventId)
            .Select(m => new ProcessedPaymentResult(m.EventId, m.TripId, m.EventType, m.PayloadHash))
            .SingleOrDefaultAsync(cancellationToken);

    public void AddProcessedPaymentResult(ProcessedPaymentResult result) =>
        db.ProcessedPaymentResults.Add(new ProcessedPaymentResultMessage
        {
            EventId = result.EventId,
            TripId = result.TripId,
            EventType = result.EventType,
            PayloadHash = result.PayloadHash,
            ProcessedAt = DateTime.UtcNow
        });

    public Task<Trip?> GetByIdAsync(Guid id) =>
        WithDetails().FirstOrDefaultAsync(t => t.Id == id);

    public Task<Trip?> GetActiveByRiderAsync(Guid riderId) =>
        WithDetails()
            .Where(t => t.RiderId == riderId && !FinishedStatuses.Contains(t.Status))
            .OrderByDescending(t => t.CreatedAt)
            .FirstOrDefaultAsync();

    public async Task<IReadOnlyList<Trip>> GetTripsWithPendingOffersForDriverAsync(
        Guid driverId,
        CancellationToken cancellationToken) =>
        await WithDetails()
            .AsNoTracking()
            .Where(trip =>
                trip.Status == TripStatus.DriverOffered &&
                trip.Offers.Any(offer =>
                    offer.DriverId == driverId &&
                    offer.Status == OfferStatus.Pending))
            .OrderByDescending(trip => trip.CreatedAt)
            .ThenBy(trip => trip.Id)
            .ToListAsync(cancellationToken);

    public Task<Trip?> GetActiveByDriverAsync(
        Guid driverId,
        CancellationToken cancellationToken) =>
        WithDetails()
            .Where(trip =>
                !FinishedStatuses.Contains(trip.Status) &&
                trip.Offers.Any(offer =>
                    offer.DriverId == driverId &&
                    offer.Status == OfferStatus.Accepted))
            .OrderByDescending(trip => trip.UpdatedAt)
            .FirstOrDefaultAsync(cancellationToken);

    public async Task SaveChangesAsync()
    {
        db.ChangeTracker.DetectChanges();
        var changed = db.ChangeTracker.Entries<Trip>()
            .Where(e => e.State == EntityState.Modified && e.Property(t => t.Status).IsModified &&
                (e.Entity.Status == TripStatus.DriverAccepted || e.Entity.Status == TripStatus.PaymentPending))
            .Select(e => e.Entity).ToList();
        if (changed.Count == 0)
        {
            await db.SaveChangesAsync();
            return;
        }

        await DriverAssignmentLockCommitter.SaveWithDriverAssignmentLocksAsync(db, changed);
    }

    // Trip là aggregate root: luôn load kèm các bảng con, tránh Fare/History bị null khi dùng
    private IQueryable<Trip> WithDetails() =>
        db.Trips
            .Include(t => t.Location)
            .Include(t => t.Fare)
            .Include(t => t.Offers)
            .Include(t => t.History.OrderBy(h => h.Id));   // lịch sử theo đúng thứ tự xảy ra
}
