using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using TripService.Application.Exceptions;
using TripService.Domain.Entities;
using TripService.Domain.Enums;
using TripService.Infrastructure.Persistence;

namespace TripService.Infrastructure.Repositories;

internal static class DriverAssignmentLockCommitter
{
    public static async Task SaveWithDriverAssignmentLocksAsync(TripDbContext db, IReadOnlyList<Trip> changed)
    {
        // Serialize driver assignments and commit Trip, offer and history together.
        await using var transaction = await db.Database.BeginTransactionAsync();
        try
        {
            // Serialize assignments across different Trip rows for the same driver.
            var assignments = changed.Select(trip => new
            {
                Trip = trip,
                DriverId = trip.Offers.Single(o => o.Status == OfferStatus.Accepted).DriverId
            }).OrderBy(x => x.DriverId).ToList();

            foreach (var assignment in assignments)
            {
                var resource = $"driver-assignment:{assignment.DriverId:D}";
                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    DECLARE @result int;
                    EXEC @result = sys.sp_getapplock @Resource={resource},
                        @LockMode='Exclusive', @LockOwner='Transaction', @LockTimeout=5000;
                    IF @result < 0 THROW 51000, 'Driver assignment lock unavailable.', 1;
                    """);
                if (assignment.Trip.Status == TripStatus.DriverAccepted &&
                    await db.Trips.AnyAsync(t => t.Id != assignment.Trip.Id &&
                        (t.Status == TripStatus.DriverAccepted || t.Status == TripStatus.EnRoute ||
                         t.Status == TripStatus.PickedUp || t.Status == TripStatus.DroppedOff ||
                         t.Status == TripStatus.PaymentPending) &&
                        t.Offers.Any(o => o.DriverId == assignment.DriverId && o.Status == OfferStatus.Accepted)))
                    throw new ConflictException("DRIVER_BUSY", "Tài xế đã nhận một chuyến khác.");
            }

            await db.SaveChangesAsync();
            await transaction.CommitAsync();
        }
        catch (SqlException ex) when (ex.Number == 51000)
        {
            await transaction.RollbackAsync();
            db.ChangeTracker.Clear();
            throw new ConflictException("DRIVER_BUSY", "Đang có yêu cầu cập nhật tài xế khác. Vui lòng thử lại.");
        }
        catch
        {
            await transaction.RollbackAsync();
            db.ChangeTracker.Clear();
            throw;
        }
    }
}
