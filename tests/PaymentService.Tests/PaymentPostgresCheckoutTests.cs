using Microsoft.EntityFrameworkCore;
using PaymentService.Application.DTOs;
using PaymentService.Application.Exceptions;
using PaymentService.Application.Options;
using PaymentService.Application.Services;
using PaymentService.Domain.Entities;
using PaymentService.Domain.Enums;
using PaymentService.Domain.Rules;
using PaymentService.Infrastructure.Repositories;
using SwiftRide.Contracts.Payments;

namespace PaymentService.Tests;

public class PaymentPostgresCheckoutTests
{
    [PostgresFact]
    public async Task Checkout_ConcurrentReplay_ChargesOnce_AndRejectsDifferentPayload()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        var request = new CreatePaymentRequest(Guid.NewGuid(),
            Guid.Parse("11111111-0000-0000-0000-000000000001"),
            Guid.Parse("22222222-0000-0000-0000-000000000001"),
            50000m, PaymentMethod.WALLET, Guid.NewGuid().ToString());
        async Task<PaymentCreationResult> Pay(CreatePaymentRequest input)
        {
            await using var db = database.Context();
            var checkout = new PaymentCheckoutService(new PaymentRepository(db), new AccountRepository(db),
                new UnitOfWork(db), new PaymentOptions { DriverRate = 0.8m });
            return await checkout.CreateAsync(input, CancellationToken.None);
        }
        var results = await Task.WhenAll(Pay(request), Pay(request));
        Assert.Single(results, r => !r.IsReplay);
        Assert.Single(results, r => r.IsReplay);
        Assert.Equal(results[0].Response, results[1].Response);
        var conflict = await Assert.ThrowsAsync<ConflictException>(() => Pay(request with { Amount = 60000m }));
        Assert.Equal(PaymentErrorCodes.IdempotencyConflict, conflict.Code);
        var tripConflict = await Assert.ThrowsAsync<ConflictException>(() => Pay(request with { IdempotencyKey = "another-key" }));
        Assert.Equal(PaymentErrorCodes.TripPaymentExists, tripConflict.Code);
        await using var verify = database.Context();
        Assert.Equal(1, await verify.Payments.CountAsync());
        Assert.Equal(3, await verify.LedgerEntries.CountAsync());
        Assert.Equal(450000m, (await verify.Accounts.SingleAsync(a => a.OwnerId == request.RiderId.ToString())).Balance);
        Assert.Equal(40000m, (await verify.Accounts.SingleAsync(a => a.OwnerId == request.DriverId.ToString())).Balance);
        Assert.Equal(10000m, (await verify.Accounts.SingleAsync(a => a.OwnerId == Account.PlatformOwnerId)).Balance);
        var insufficient = request with { TripId = Guid.NewGuid(), Amount = 900000m, IdempotencyKey = "insufficient" };
        Assert.Equal(PaymentState.FAILED, (await Pay(insufficient)).Response.Status);
        Assert.True((await Pay(insufficient)).IsReplay);
        Assert.Equal(3, await verify.LedgerEntries.CountAsync());
    }

    [PostgresFact]
    public async Task UnitOfWork_PersistsPaymentBalanceAndLedgerAtomically_AndRollsBackOnError()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        await using var db = database.Context();
        var accounts = new AccountRepository(db);
        var payments = new PaymentRepository(db);
        var ledgers = new LedgerRepository(db);
        var uow = new UnitOfWork(db);

        var riderId = Guid.NewGuid();
        var driverId = Guid.NewGuid();
        var riderAccount = new Account { Id = Guid.NewGuid(), OwnerId = riderId.ToString("D"), OwnerType = OwnerType.Rider, Balance = 100000m };
        var driverAccount = new Account { Id = Guid.NewGuid(), OwnerId = driverId.ToString("D"), OwnerType = OwnerType.Driver, Balance = 0m };
        await uow.ExecuteAsync(async ct => { await accounts.AddAsync(riderAccount, ct); await accounts.AddAsync(driverAccount, ct); return 0; }, CancellationToken.None);
        var platformAccount = (await accounts.GetByOwnerAsync(Account.PlatformOwnerId, OwnerType.Platform, CancellationToken.None))!;

        var failedTripId = Guid.NewGuid();
        await Assert.ThrowsAsync<InvalidOperationException>(() => uow.ExecuteAsync<int>(async ct =>
        {
            var locked = await accounts.GetForUpdateAsync([riderAccount.Id, driverAccount.Id, platformAccount.Id], ct);
            Assert.Equal(3, locked.Count);
            locked.Single(a => a.Id == riderAccount.Id).Balance -= 50000m;
            var payment = new Payment
            {
                Id = Guid.NewGuid(), TripId = failedTripId, IdempotencyKey = PaymentProtocol.TripPaymentKey(failedTripId),
                RiderId = riderId, DriverId = driverId, Amount = 50000m, Method = PaymentMethodType.Wallet,
                Status = PaymentStatus.Pending, CreatedAt = DateTime.UtcNow, UpdatedAt = DateTime.UtcNow
            };
            payment.CompleteWalletAttempt(100000m);
            await payments.AddAsync(payment, ct);
            throw new InvalidOperationException("Simulated mid-transaction crash");
        }, CancellationToken.None));
        Assert.Empty(db.ChangeTracker.Entries());

        var tripId = Guid.NewGuid();
        var key = PaymentProtocol.TripPaymentKey(tripId);
        var paymentId = await uow.ExecuteAsync(async ct =>
        {
            var locked = await accounts.GetForUpdateAsync([riderAccount.Id, driverAccount.Id, platformAccount.Id], ct);
            var riderAcc = locked.Single(a => a.Id == riderAccount.Id);
            var driverAcc = locked.Single(a => a.Id == driverAccount.Id);
            var platAcc = locked.Single(a => a.Id == platformAccount.Id);
            var payment = new Payment
            {
                Id = Guid.NewGuid(), TripId = tripId, IdempotencyKey = key, RiderId = riderId, DriverId = driverId,
                Amount = 50000m, Method = PaymentMethodType.Wallet, Status = PaymentStatus.Pending,
                CreatedAt = DateTime.UtcNow, UpdatedAt = DateTime.UtcNow
            };
            payment.CompleteWalletAttempt(riderAcc.Balance);
            var split = MoneyRules.Split(payment.Amount, 0.8m);
            riderAcc.Balance -= split.Total;
            driverAcc.Balance += split.DriverAmount;
            platAcc.Balance += split.PlatformAmount;
            await payments.AddAsync(payment, ct);
            await ledgers.AddRangeAsync([
                new LedgerEntry { PaymentId = payment.Id, AccountId = riderAcc.Id, EntryType = EntryType.Charge, Amount = -split.Total, CreatedAt = DateTime.UtcNow },
                new LedgerEntry { PaymentId = payment.Id, AccountId = driverAcc.Id, EntryType = EntryType.Charge, Amount = split.DriverAmount, CreatedAt = DateTime.UtcNow },
                new LedgerEntry { PaymentId = payment.Id, AccountId = platAcc.Id, EntryType = EntryType.Charge, Amount = split.PlatformAmount, CreatedAt = DateTime.UtcNow }
            ], ct);
            return payment.Id;
        }, CancellationToken.None);

        await using var verify = database.Context();
        Assert.Null(await new PaymentRepository(verify).GetByTripIdAsync(failedTripId, CancellationToken.None));
        var saved = (await new PaymentRepository(verify).GetByIdempotencyKeyAsync(key, CancellationToken.None))!;
        Assert.Equal(paymentId, saved.Id);
        Assert.Equal(3, saved.Entries.Count);
        Assert.Equal(0m, saved.Entries.Sum(e => e.Amount));
        Assert.Equal(50000m, (await new AccountRepository(verify).GetByOwnerAsync(riderId.ToString("D"), OwnerType.Rider, CancellationToken.None))!.Balance);
        Assert.Equal(40000m, (await new AccountRepository(verify).GetByOwnerAsync(driverId.ToString("D"), OwnerType.Driver, CancellationToken.None))!.Balance);
        Assert.Equal(10000m, (await new AccountRepository(verify).GetByOwnerAsync(Account.PlatformOwnerId, OwnerType.Platform, CancellationToken.None))!.Balance);
        var paymentLedgers = await new LedgerRepository(verify).GetByPaymentAsync(paymentId, CancellationToken.None);
        Assert.Equal(3, paymentLedgers.Count);
        Assert.Equal(paymentLedgers.OrderBy(e => e.Id).Select(e => e.Id), paymentLedgers.Select(e => e.Id));
    }
}
