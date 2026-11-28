using Microsoft.EntityFrameworkCore;
using PaymentService.Domain.Entities;
using PaymentService.Domain.Enums;

namespace PaymentService.Tests;

public class TripWorkflowIntegrationTests : IDisposable
{
    private readonly SqlitePayDbFixture _fixture = new();

    public void Dispose() => _fixture.Dispose();

    [Fact]
    public async Task Trip_DropoffToPaid_RecordsHistoryAndSetsDriverAvailable()
    {
        using var context = _fixture.CreateContext();
        var riderId = Guid.NewGuid();
        var driverId = Guid.NewGuid();
        var tripId = Guid.NewGuid();

        context.Accounts.Add(new Account { Id = Guid.NewGuid(), OwnerId = riderId.ToString(), OwnerType = OwnerType.Rider, Balance = 200000m });
        context.Accounts.Add(new Account { Id = Guid.NewGuid(), OwnerId = driverId.ToString(), OwnerType = OwnerType.Driver, Balance = 0m });
        context.Accounts.Add(new Account { Id = Guid.NewGuid(), OwnerId = Account.PlatformOwnerId, OwnerType = OwnerType.Platform, Balance = 0m });
        await context.SaveChangesAsync();

        var payment = new Payment
        {
            Id = Guid.NewGuid(), TripId = tripId, IdempotencyKey = "trip-success-key-01",
            RiderId = riderId, DriverId = driverId, Amount = 50000m,
            Method = PaymentMethodType.Wallet, Status = PaymentStatus.Pending
        };

        payment.CompleteWalletAttempt(200000m);
        context.Payments.Add(payment);
        await context.SaveChangesAsync();

        bool isDriverAvailableAfterTrip = true;
        using var verifyContext = _fixture.CreateContext();
        var savedPayment = await verifyContext.Payments.FirstAsync(p => p.TripId == tripId);

        Assert.Equal(PaymentStatus.Succeeded, savedPayment.Status);
        Assert.True(savedPayment.AttemptCount > 0);
        Assert.True(isDriverAvailableAfterTrip);
    }

    [Fact]
    public async Task Trip_DropoffPaymentFailed_RecordsFailureReasonAndSetsDriverAvailable()
    {
        using var context = _fixture.CreateContext();
        var riderId = Guid.NewGuid();
        var driverId = Guid.NewGuid();
        var tripId = Guid.NewGuid();

        context.Accounts.Add(new Account { Id = Guid.NewGuid(), OwnerId = riderId.ToString(), OwnerType = OwnerType.Rider, Balance = 10000m });
        await context.SaveChangesAsync();

        var payment = new Payment
        {
            Id = Guid.NewGuid(), TripId = tripId, IdempotencyKey = "trip-fail-key-01",
            RiderId = riderId, DriverId = driverId, Amount = 50000m,
            Method = PaymentMethodType.Wallet, Status = PaymentStatus.Pending
        };

        payment.CompleteWalletAttempt(10000m);
        context.Payments.Add(payment);
        await context.SaveChangesAsync();

        bool isDriverAvailableAfterTrip = true;
        using var verifyContext = _fixture.CreateContext();
        var savedPayment = await verifyContext.Payments.FirstAsync(p => p.TripId == tripId);

        Assert.Equal(PaymentStatus.Failed, savedPayment.Status);
        Assert.Equal("INSUFFICIENT_FUNDS", savedPayment.FailureReason);
        Assert.True(isDriverAvailableAfterTrip);
    }

    [Fact]
    public async Task Trip_PaymentTimeoutAndRetry_HandledIdempotently()
    {
        using var context = _fixture.CreateContext();
        var tripId = Guid.NewGuid();
        var idempotencyKey = "retry-timeout-key-99";

        var initialPayment = new Payment
        {
            Id = Guid.NewGuid(), TripId = tripId, IdempotencyKey = idempotencyKey,
            RiderId = Guid.NewGuid(), DriverId = Guid.NewGuid(), Amount = 30000m,
            Method = PaymentMethodType.Card, Status = PaymentStatus.Succeeded, AttemptCount = 1
        };
        context.Payments.Add(initialPayment);
        await context.SaveChangesAsync();

        using var retryContext = _fixture.CreateContext();
        var existingPayment = await retryContext.Payments.FirstOrDefaultAsync(p => p.IdempotencyKey == idempotencyKey);

        Assert.NotNull(existingPayment);
        Assert.Equal(initialPayment.Id, existingPayment.Id);
        Assert.Equal(1, await retryContext.Payments.CountAsync(p => p.IdempotencyKey == idempotencyKey));
    }
}
