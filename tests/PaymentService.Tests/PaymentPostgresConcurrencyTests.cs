using Microsoft.EntityFrameworkCore;
using Npgsql;
using PaymentService.Application.DTOs;
using PaymentService.Application.Services;
using PaymentService.Domain.Entities;
using PaymentService.Domain.Enums;
using PaymentService.Infrastructure.Repositories;
using SwiftRide.Contracts.Payments;

namespace PaymentService.Tests;

public class PaymentPostgresConcurrencyTests
{
    [PostgresFact]
    public async Task UniqueConstraints_EnforceIdempotencyAndRefundReceipts()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        await using var db = database.Context();
        var payments = new PaymentRepository(db);
        var refunds = new RefundRepository(db);
        var uow = new UnitOfWork(db);

        var tripId = Guid.NewGuid();
        var key = PaymentProtocol.TripPaymentKey(tripId);
        var payment = new Payment
        {
            Id = Guid.NewGuid(), TripId = tripId, IdempotencyKey = key,
            RiderId = Guid.NewGuid(), DriverId = Guid.NewGuid(), Amount = 50000m,
            Method = PaymentMethodType.Wallet, Status = PaymentStatus.Pending,
            CreatedAt = DateTime.UtcNow, UpdatedAt = DateTime.UtcNow
        };
        payment.CompleteWalletAttempt(50000m);

        await uow.ExecuteAsync(async ct => { await payments.AddAsync(payment, ct); return 0; }, CancellationToken.None);

        var duplicateKeyEx = await Assert.ThrowsAsync<DbUpdateException>(() => uow.ExecuteAsync(async ct =>
        {
            await payments.AddAsync(new Payment
            {
                Id = Guid.NewGuid(), TripId = Guid.NewGuid(), IdempotencyKey = key,
                RiderId = payment.RiderId, DriverId = payment.DriverId, Amount = 50000m,
                Method = PaymentMethodType.Wallet, Status = PaymentStatus.Pending,
                CreatedAt = DateTime.UtcNow, UpdatedAt = DateTime.UtcNow
            }, ct);
            return 0;
        }, CancellationToken.None));
        Assert.Equal(PostgresErrorCodes.UniqueViolation, Assert.IsType<PostgresException>(duplicateKeyEx.InnerException).SqlState);

        var duplicateTripEx = await Assert.ThrowsAsync<DbUpdateException>(() => uow.ExecuteAsync(async ct =>
        {
            await payments.AddAsync(new Payment
            {
                Id = Guid.NewGuid(), TripId = tripId, IdempotencyKey = key + ":other",
                RiderId = payment.RiderId, DriverId = payment.DriverId, Amount = 50000m,
                Method = PaymentMethodType.Wallet, Status = PaymentStatus.Pending,
                CreatedAt = DateTime.UtcNow, UpdatedAt = DateTime.UtcNow
            }, ct);
            return 0;
        }, CancellationToken.None));
        Assert.Equal(PostgresErrorCodes.UniqueViolation, Assert.IsType<PostgresException>(duplicateTripEx.InnerException).SqlState);

        await uow.ExecuteAsync(async ct =>
        {
            await refunds.AddAsync(new RefundReceipt("refund-key-1", payment.Id, "Driver did not complete",
                new RefundPaymentResponse(PaymentState.REFUNDED), DateTime.UtcNow), ct);
            return 0;
        }, CancellationToken.None);

        var duplicateRefundPaymentEx = await Assert.ThrowsAsync<DbUpdateException>(() => uow.ExecuteAsync(async ct =>
        {
            await refunds.AddAsync(new RefundReceipt("refund-key-2", payment.Id, "Second refund attempt",
                new RefundPaymentResponse(PaymentState.REFUNDED), DateTime.UtcNow), ct);
            return 0;
        }, CancellationToken.None));
        Assert.Equal(PostgresErrorCodes.UniqueViolation, Assert.IsType<PostgresException>(duplicateRefundPaymentEx.InnerException).SqlState);

        var storedReceipt = await refunds.GetByIdempotencyKeyAsync("refund-key-1", CancellationToken.None);
        Assert.NotNull(storedReceipt);
        Assert.Equal(PaymentState.REFUNDED, storedReceipt.Response.Status);
    }

    [PostgresFact]
    public async Task ConcurrentUpdates_SerializeWithGetForUpdate()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        var accountId = Guid.NewGuid();
        await using (var seedDb = database.Context())
        {
            await new UnitOfWork(seedDb).ExecuteAsync(async ct =>
            {
                await new AccountRepository(seedDb).AddAsync(new Account
                {
                    Id = accountId, OwnerId = Guid.NewGuid().ToString("D"), OwnerType = OwnerType.Rider, Balance = 100000m
                }, ct);
                return 0;
            }, CancellationToken.None);
        }

        async Task DebitAsync(decimal amount)
        {
            await using var ctx = database.Context();
            var accounts = new AccountRepository(ctx);
            await new UnitOfWork(ctx).ExecuteAsync(async ct =>
            {
                var acc = Assert.Single(await accounts.GetForUpdateAsync([accountId], ct));
                await Task.Delay(50, ct);
                acc.Balance -= amount;
                return 0;
            }, CancellationToken.None);
        }

        await Task.WhenAll(DebitAsync(30000m), DebitAsync(20000m));
        await using var verifyDb = database.Context();
        Assert.Equal(50000m, (await verifyDb.Accounts.SingleAsync(a => a.Id == accountId)).Balance);
    }

    [PostgresFact]
    public async Task Registration_ConcurrentDelivery_CreatesZeroBalance_AndPreservesExistingMoney()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        var userId = Guid.NewGuid();
        async Task Register()
        {
            await using var db = database.Context();
            await new AccountRegistrationService(new AccountRepository(db))
                .RegisterAsync(userId, new(userId, "Rider"), CancellationToken.None);
        }
        await Task.WhenAll(Register(), Register(), Register());
        Guid accountId;
        await using (var db = database.Context())
        {
            var account = Assert.Single(await db.Accounts.Where(a => a.OwnerId == userId.ToString()).ToListAsync());
            Assert.Equal(0m, account.Balance);
            accountId = account.Id;
            account.Balance = 12345m;
            await db.SaveChangesAsync();
        }
        await Register();
        await using var verify = database.Context();
        Assert.Equal(12345m, (await verify.Accounts.SingleAsync(a => a.Id == accountId)).Balance);
        Assert.Empty(await verify.LedgerEntries.Where(e => e.AccountId == accountId).ToListAsync());
    }
}
