using PaymentService.Domain.Enums;
using PaymentService.Domain.Exceptions;

namespace PaymentService.Tests;

public class PaymentDomainStateTransitionTests
{
    [Fact]
    public void MarkSucceeded_WithoutBeginAttempt_ThrowsInvalidPaymentState()
    {
        var payment = PaymentDomainEdgeTests.CreatePendingPayment();

        var ex = Assert.Throws<PaymentRuleException>(() => payment.MarkSucceeded());
        Assert.Equal("INVALID_PAYMENT_STATE", ex.Code);
    }

    [Fact]
    public void MarkFailed_WithoutBeginAttempt_ThrowsInvalidPaymentState()
    {
        var payment = PaymentDomainEdgeTests.CreatePendingPayment(method: PaymentMethodType.Card);

        var ex = Assert.Throws<PaymentRuleException>(() => payment.MarkFailed("CARD_DECLINED"));
        Assert.Equal("INVALID_PAYMENT_STATE", ex.Code);
    }

    [Fact]
    public void BeginAttempt_CalledTwice_ThrowsPaymentAlreadyAttempted()
    {
        var payment = PaymentDomainEdgeTests.CreatePendingPayment();
        payment.BeginAttempt();

        var ex = Assert.Throws<PaymentRuleException>(() => payment.BeginAttempt());
        Assert.Equal("PAYMENT_ALREADY_ATTEMPTED", ex.Code);
    }

    [Fact]
    public void BeginAttempt_WithInvalidEnumMethod_ThrowsValidationError()
    {
        var payment = PaymentDomainEdgeTests.CreatePendingPayment(method: (PaymentMethodType)999);

        var ex = Assert.Throws<PaymentRuleException>(() => payment.BeginAttempt());
        Assert.Equal("VALIDATION_ERROR", ex.Code);
    }

    [Fact]
    public void MarkFailed_MismatchedReasonForMethod_ThrowsValidationError()
    {
        var walletPayment = PaymentDomainEdgeTests.CreatePendingPayment(method: PaymentMethodType.Wallet);
        walletPayment.BeginAttempt();

        var ex1 = Assert.Throws<PaymentRuleException>(() => walletPayment.MarkFailed("CARD_DECLINED"));
        Assert.Equal("VALIDATION_ERROR", ex1.Code);

        var cardPayment = PaymentDomainEdgeTests.CreatePendingPayment(method: PaymentMethodType.Card);
        cardPayment.BeginAttempt();

        var ex2 = Assert.Throws<PaymentRuleException>(() => cardPayment.MarkFailed("INSUFFICIENT_FUNDS"));
        Assert.Equal("VALIDATION_ERROR", ex2.Code);
    }

    [Fact]
    public void MarkSucceeded_AfterAlreadyFailed_ThrowsInvalidPaymentState()
    {
        var payment = PaymentDomainEdgeTests.CreatePendingPayment(method: PaymentMethodType.Card);
        payment.BeginAttempt();
        payment.MarkFailed("CARD_DECLINED");

        var ex = Assert.Throws<PaymentRuleException>(() => payment.MarkSucceeded());
        Assert.Equal("INVALID_PAYMENT_STATE", ex.Code);
    }
}
