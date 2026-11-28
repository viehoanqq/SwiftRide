using MassTransit;
using Moq;
using PaymentService.Application.DTOs;
using PaymentService.Application.Options;
using PaymentService.Application.Services;
using PaymentService.Infrastructure.Messaging;
using PaymentService.Infrastructure.Repositories;
using SwiftRide.Contracts.Events;
using SwiftRide.Contracts.Payments;

namespace PaymentService.Tests;

internal static class RefundPaymentConsumerTestHelper
{
    public static readonly Guid RiderId = Guid.Parse("11111111-0000-0000-0000-000000000001");
    public static readonly Guid DriverId = Guid.Parse("22222222-0000-0000-0000-000000000001");

    public static async Task<RefundPayment> CreateCommandAsync(PaymentConsumerDatabase database, bool card = false)
    {
        var tripId = Guid.NewGuid();
        const decimal amount = 50_000m;
        Guid paymentId;
        await using (var db = database.Context())
        {
            var uow = new UnitOfWork(db);
            var accounts = new AccountRepository(db);
            var options = new PaymentOptions { DriverRate = 0.8m, FakeCard = new FakeCardOptions { Enabled = card } };
            var factory = new PaymentMethodProcessorFactory(card
                ? [new WalletPaymentProcessor(accounts, options),
                   new CardPaymentProcessor(accounts, new FakeCardAuthorizationGateway(db), options)]
                : [new WalletPaymentProcessor(accounts, options)]);
            var checkout = new PaymentCheckoutService(new PaymentRepository(db), accounts, uow, options, factory);
            paymentId = (await checkout.CreateAsync(new CreatePaymentRequest(tripId, RiderId,
                DriverId, amount, card ? PaymentMethod.CARD : PaymentMethod.WALLET,
                PaymentProtocol.TripPaymentKey(tripId), card ? FakeCardTokens.Approved : null),
                CancellationToken.None)).Response.PaymentId;
        }
        return new RefundPayment(Guid.NewGuid(), tripId, null, DateTime.UtcNow,
            tripId, paymentId, amount, SagaRefundReasonCodes.ApprovedCustomerRefund,
            PaymentProtocol.TripRefundKey(tripId));
    }

    public static async Task DeliverAsync(PaymentConsumerDatabase database, RefundPayment command, bool card = false)
    {
        await using var db = database.Context();
        var uow = new UnitOfWork(db);
        var refunds = new RefundRepository(db);
        var service = new RefundAppService(new PaymentRepository(db), refunds,
            new AccountRepository(db), uow, card ? new FakeCardAuthorizationGateway(db) : null);
        var consumer = new RefundPaymentConsumer(service, refunds, uow, db);
        var context = new Mock<ConsumeContext<RefundPayment>>();
        context.SetupGet(c => c.Message).Returns(command);
        context.SetupGet(c => c.CancellationToken).Returns(CancellationToken.None);
        await consumer.Consume(context.Object);
    }
}
