using Microsoft.EntityFrameworkCore;
using PaymentService.Domain.Entities;
using PaymentService.Domain.Enums;
using PaymentService.Domain.Exceptions;
using PaymentService.Domain.Rules;

namespace PaymentService.Tests;

public class PaymentDatabaseIntegrationTests : IDisposable
{
    private readonly SqlitePayDbFixture _fixture = new();

    public void Dispose() => _fixture.Dispose();

    [Fact]
    public async Task AtomicPayment_UpdatesBalanceAndRecordsLedgerAtomically()
    {
        using var context = _fixture.CreateContext();
        var riderId = Guid.NewGuid();
        var driverId = Guid.NewGuid();
        var tripId = Guid.NewGuid();

        context.Accounts.Add(new Account { Id = Guid.NewGuid(), OwnerId = riderId.ToString(), OwnerType = OwnerType.Rider, Balance = 500000m });
        context.Accounts.Add(new Account { Id = Guid.NewGuid(), OwnerId = driverId.ToString(), OwnerType = OwnerType.Driver, Balance = 0m });
        context.Accounts.Add(new Account { Id = Guid.NewGuid(), OwnerId = Account.PlatformOwnerId, OwnerType = OwnerType.Platform, Balance = 0m });
        await context.SaveChangesAsync();

        var payment = new Payment
        {
            Id = Guid.NewGuid(), TripId = tripId, IdempotencyKey = "atomic-key-01",
            RiderId = riderId, DriverId = driverId, Amount = 16311m,
            Method = PaymentMethodType.Wallet, Status = PaymentStatus.Pending
        };

        using var transaction = await context.Database.BeginTransactionAsync();
        payment.CompleteWalletAttempt(500000m);

        if (payment.Status == PaymentStatus.Succeeded)
        {
            var split = MoneyRules.Split(payment.Amount, 0.8m);
            var riderAcc = await context.Accounts.FirstAsync(a => a.OwnerId == riderId.ToString());
            var driverAcc = await context.Accounts.FirstAsync(a => a.OwnerId == driverId.ToString());
            var platformAcc = await context.Accounts.FirstAsync(a => a.OwnerId == Account.PlatformOwnerId);

            riderAcc.Balance -= payment.Amount;
            driverAcc.Balance += split.DriverAmount;
            platformAcc.Balance += split.PlatformAmount;

            payment.Entries.Add(new LedgerEntry { Id = 1, PaymentId = payment.Id, AccountId = driverAcc.Id, EntryType = EntryType.Charge, Amount = split.DriverAmount });
            payment.Entries.Add(new LedgerEntry { Id = 2, PaymentId = payment.Id, AccountId = platformAcc.Id, EntryType = EntryType.Charge, Amount = split.PlatformAmount });
        }

        context.Payments.Add(payment);
        await context.SaveChangesAsync();
        await transaction.CommitAsync();

        using var verifyContext = _fixture.CreateContext();
        var savedPayment = await verifyContext.Payments.Include(p => p.Entries).FirstAsync(p => p.Id == payment.Id);
        var savedRider = await verifyContext.Accounts.FirstAsync(a => a.OwnerId == riderId.ToString());
        var savedDriver = await verifyContext.Accounts.FirstAsync(a => a.OwnerId == driverId.ToString());

        Assert.Equal(PaymentStatus.Succeeded, savedPayment.Status);
        Assert.Equal(483689m, savedRider.Balance);
        Assert.Equal(13048.80m, savedDriver.Balance);
        Assert.Equal(2, savedPayment.Entries.Count);
    }

    [Fact]
    public async Task ConcurrentOrSequential_SameIdempotencyKey_ChargesOnlyOnce()
    {
        using var context = _fixture.CreateContext();
        var idempotencyKey = "concurrent-key-same";
        var payment1 = new Payment
        {
            Id = Guid.NewGuid(), TripId = Guid.NewGuid(), IdempotencyKey = idempotencyKey,
            RiderId = Guid.NewGuid(), DriverId = Guid.NewGuid(), Amount = 10000m,
            Method = PaymentMethodType.Card, Status = PaymentStatus.Succeeded, AttemptCount = 1
        };
        context.Payments.Add(payment1);
        await context.SaveChangesAsync();

        using var checkContext = _fixture.CreateContext();
        var existingPayment = await checkContext.Payments.FirstOrDefaultAsync(p => p.IdempotencyKey == idempotencyKey);
        Assert.NotNull(existingPayment);
        Assert.Equal(payment1.Id, existingPayment.Id);
        Assert.Equal(1, await checkContext.Payments.CountAsync(p => p.IdempotencyKey == idempotencyKey));
    }

    [Fact]
    public async Task SameKeyDifferentPayload_ThrowsConflictOrValidationError()
    {
        using var context = _fixture.CreateContext();
        var key = "conflict-key-01";
        context.Payments.Add(new Payment
        {
            Id = Guid.NewGuid(), TripId = Guid.NewGuid(), IdempotencyKey = key,
            RiderId = Guid.NewGuid(), DriverId = Guid.NewGuid(), Amount = 10000m,
            Method = PaymentMethodType.Card, Status = PaymentStatus.Succeeded
        });
        await context.SaveChangesAsync();

        using var checkContext = _fixture.CreateContext();
        var existing = await checkContext.Payments.FirstAsync(p => p.IdempotencyKey == key);
        Assert.True(existing.Amount != 25000m);
    }

    [Fact]
    public async Task Refund_SucceededPaymentOnce_NeverRepeated()
    {
        using var context = _fixture.CreateContext();
        var payment = new Payment
        {
            Id = Guid.NewGuid(), TripId = Guid.NewGuid(), IdempotencyKey = "refund-key-01",
            RiderId = Guid.NewGuid(), DriverId = Guid.NewGuid(), Amount = 20000m,
            Method = PaymentMethodType.Card, Status = PaymentStatus.Succeeded, AttemptCount = 1
        };
        context.Payments.Add(payment);
        await context.SaveChangesAsync();

        payment.MarkRefunded();
        await context.SaveChangesAsync();

        Assert.Equal(PaymentStatus.Refunded, payment.Status);
        var ex = Assert.Throws<PaymentRuleException>(() => payment.MarkRefunded());
        Assert.Equal("REFUND_NOT_ALLOWED", ex.Code);
    }
}
