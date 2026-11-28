using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Moq;
using PaymentService.Application.Interfaces;
using PaymentService.Application.Services;
using PaymentService.Domain.Enums;
using PaymentService.Infrastructure.Repositories;
using SwiftRide.Contracts.Events;
using SwiftRide.Contracts.Payments;

namespace PaymentService.Tests;

public sealed class RefundPaymentConsumerTests
{
    [PostgresFact]
    public async Task RefundCommand_CommitsLedgerReceiptCheckpointAndOutbox_OnlyOnce()
    {
        await using var database = await PaymentConsumerDatabase.CreateAsync();
        var command = await RefundPaymentConsumerTestHelper.CreateCommandAsync(database);

        await RefundPaymentConsumerTestHelper.DeliverAsync(database, command);
        await RefundPaymentConsumerTestHelper.DeliverAsync(database, command);

        await using var verify = database.Context();
        var payment = await verify.Payments.Include(p => p.Entries).SingleAsync();
        Assert.Equal(PaymentStatus.Refunded, payment.Status);
        Assert.Equal(6, payment.Entries.Count);
        Assert.All(payment.Entries.GroupBy(e => e.AccountId), entries =>
            Assert.Equal(0m, entries.Sum(e => e.Amount)));
        Assert.Single(await verify.RefundReceipts.ToListAsync());
        var receipt = await new RefundRepository(verify).GetByIdempotencyKeyAsync(
            command.IdempotencyKey, CancellationToken.None);
        Assert.Equal(command.PaymentId, receipt!.PaymentId);
        Assert.Equal(command.ReasonCode, receipt.Reason);
        var lookup = await new PaymentAppService(Mock.Of<IPaymentCheckoutService>(),
            Mock.Of<IPaymentRepository>(), Mock.Of<IRefundAppService>(),
            new RefundRepository(verify)).FindRefundByKeyInternalAsync(
            command.IdempotencyKey, CancellationToken.None);
        Assert.Equal(command.PaymentId, lookup!.PaymentId);
        Assert.Equal(PaymentState.REFUNDED, lookup.Status);
        Assert.Single(await verify.ProcessedMessages.ToListAsync());
        var outcome = JsonSerializer.Deserialize<PaymentRefunded>(
            Assert.Single(await verify.OutboxMessages.ToListAsync()).Payload)!;
        Assert.Equal(command.EventId, outcome.CausationId);
        Assert.Equal(command.PaymentId, outcome.PaymentId);
    }

    [PostgresFact]
    public async Task InsufficientRecipientFunds_RecordsDefinitiveFailureWithoutRefund()
    {
        await using var database = await PaymentConsumerDatabase.CreateAsync();
        var command = await RefundPaymentConsumerTestHelper.CreateCommandAsync(database);
        await using (var db = database.Context())
        {
            var driver = await db.Accounts.SingleAsync(a => a.OwnerId == RefundPaymentConsumerTestHelper.DriverId.ToString("D"));
            driver.Balance = 0;
            await db.SaveChangesAsync();
        }

        await RefundPaymentConsumerTestHelper.DeliverAsync(database, command);
        await RefundPaymentConsumerTestHelper.DeliverAsync(database, command);

        await using var verify = database.Context();
        var payment = await verify.Payments.Include(p => p.Entries).SingleAsync();
        Assert.Equal(PaymentStatus.Succeeded, payment.Status);
        Assert.Equal(3, payment.Entries.Count);
        Assert.Empty(await verify.RefundReceipts.ToListAsync());
        Assert.Single(await verify.ProcessedMessages.ToListAsync());
        var outcome = JsonSerializer.Deserialize<PaymentRefundFailed>(
            Assert.Single(await verify.OutboxMessages.ToListAsync()).Payload)!;
        Assert.Equal(SagaRefundFailureCodes.InsufficientRecipientFunds, outcome.FailureCode);
        Assert.Equal(command.EventId, outcome.CausationId);
    }

    [PostgresFact]
    public async Task WrongTripOrAmount_RecordsMismatchAndDoesNotRefund()
    {
        await using var database = await PaymentConsumerDatabase.CreateAsync();
        var command = await RefundPaymentConsumerTestHelper.CreateCommandAsync(database);
        command = command with { Amount = command.Amount + 1m };

        await RefundPaymentConsumerTestHelper.DeliverAsync(database, command);

        await using var verify = database.Context();
        Assert.Equal(PaymentStatus.Succeeded, (await verify.Payments.SingleAsync()).Status);
        Assert.Empty(await verify.RefundReceipts.ToListAsync());
        var outcome = JsonSerializer.Deserialize<PaymentRefundFailed>(
            Assert.Single(await verify.OutboxMessages.ToListAsync()).Payload)!;
        Assert.Equal(SagaRefundFailureCodes.PaymentMismatch, outcome.FailureCode);
    }

    [PostgresFact]
    public async Task ApprovedCard_RefundsGatewayAndLedgerInSameTransaction()
    {
        await using var database = await PaymentConsumerDatabase.CreateAsync();
        var command = await RefundPaymentConsumerTestHelper.CreateCommandAsync(database, card: true);

        await RefundPaymentConsumerTestHelper.DeliverAsync(database, command, card: true);
        await RefundPaymentConsumerTestHelper.DeliverAsync(database, command, card: true);

        await using var verify = database.Context();
        Assert.Equal(PaymentStatus.Refunded, (await verify.Payments.SingleAsync()).Status);
        Assert.Equal(6, await verify.LedgerEntries.CountAsync());
        Assert.Single(await verify.FakeCardRefunds.ToListAsync());
        Assert.Single(await verify.RefundReceipts.ToListAsync());
        Assert.Single(await verify.ProcessedMessages.ToListAsync());
        Assert.Equal(nameof(PaymentRefunded),
            (await verify.OutboxMessages.SingleAsync()).Type);
    }
}
