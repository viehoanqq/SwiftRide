using Microsoft.EntityFrameworkCore;
using PaymentService.Application.DTOs;
using PaymentService.Domain.Entities;
using PaymentService.Infrastructure.Persistence;
using SwiftRide.Contracts.Payments;

namespace PaymentService.Tests;

public class PaymentDbModelTests
{
    [Fact]
    public void PayDbContextModel_ConfiguresUniqueConstraintsConcurrencyAndRefundReceipts()
    {
        using var db = PaymentInfrastructureTests.CreateContext();
        Assert.False(db.Database.HasPendingModelChanges());
        var model = db.Model;

        var accountEntity = model.FindEntityType(typeof(Account))!;
        Assert.Equal("accounts", accountEntity.GetTableName());
        var accountOwnerIndex = accountEntity.GetIndexes()
            .Single(i => i.Properties.Select(p => p.Name).SequenceEqual(["OwnerId", "OwnerType"]));
        Assert.True(accountOwnerIndex.IsUnique);
        var versionProp = accountEntity.FindProperty(nameof(Account.Version))!;
        Assert.True(versionProp.IsConcurrencyToken);
        Assert.Equal("xmin", versionProp.GetColumnName());

        var paymentEntity = model.FindEntityType(typeof(Payment))!;
        Assert.Equal("payments", paymentEntity.GetTableName());
        var idempotencyProp = paymentEntity.FindProperty(nameof(Payment.IdempotencyKey))!;
        Assert.Equal(100, idempotencyProp.GetMaxLength());
        Assert.True(paymentEntity.GetIndexes().Single(i => i.Properties.Single().Name == nameof(Payment.IdempotencyKey)).IsUnique);
        Assert.True(paymentEntity.GetIndexes().Single(i => i.Properties.Single().Name == nameof(Payment.TripId)).IsUnique);

        var receiptEntity = model.FindEntityType(typeof(RefundReceipt))!;
        Assert.Equal("refund_receipts", receiptEntity.GetTableName());
        Assert.Equal(nameof(RefundReceipt.IdempotencyKey), receiptEntity.FindPrimaryKey()!.Properties.Single().Name);
        Assert.Equal(100, receiptEntity.FindProperty(nameof(RefundReceipt.IdempotencyKey))!.GetMaxLength());
        Assert.Equal(500, receiptEntity.FindProperty(nameof(RefundReceipt.Reason))!.GetMaxLength());
        Assert.True(receiptEntity.GetIndexes().Single(i => i.Properties.Single().Name == nameof(RefundReceipt.PaymentId)).IsUnique);

        var fk = Assert.Single(receiptEntity.GetForeignKeys());
        Assert.Equal(typeof(Payment), fk.PrincipalEntityType.ClrType);
        Assert.Equal(DeleteBehavior.Restrict, fk.DeleteBehavior);

        var responseProp = receiptEntity.FindProperty(nameof(RefundReceipt.Response))!;
        Assert.Equal("status", responseProp.GetColumnName());
        Assert.Equal(10, responseProp.GetMaxLength());
        var converter = responseProp.GetValueConverter()!;
        Assert.Equal("REFUNDED", converter.ConvertToProvider(new RefundPaymentResponse(PaymentState.REFUNDED)));
        var roundTrip = Assert.IsType<RefundPaymentResponse>(converter.ConvertFromProvider("REFUNDED"));
        Assert.Equal(PaymentState.REFUNDED, roundTrip.Status);
    }
}
