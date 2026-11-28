using PaymentService.Domain.Enums;
using PaymentService.Domain.Exceptions;

namespace PaymentService.Domain.Entities;

internal static class WalletTopUpValidator
{
    public static void ValidateCreation(
        Guid riderId,
        Guid accountId,
        decimal amount,
        string idempotencyKey,
        string provider)
    {
        if (riderId == Guid.Empty)
            throw new PaymentRuleException(
                "INVALID_RIDER",
                "RiderId không hợp lệ.");

        if (accountId == Guid.Empty)
            throw new PaymentRuleException(
                "INVALID_ACCOUNT",
                "AccountId không hợp lệ.");

        if (amount <= 0 || amount > 100_000_000)
            throw new PaymentRuleException(
                "INVALID_AMOUNT",
                "Số tiền nạp phải lớn hơn 0 và không vượt quá 100 triệu.");

        if (string.IsNullOrWhiteSpace(idempotencyKey) || idempotencyKey.Length > 100)
            throw new PaymentRuleException(
                "INVALID_IDEMPOTENCY_KEY",
                "IdempotencyKey không hợp lệ.");

        if (string.IsNullOrWhiteSpace(provider) || provider.Length > 50)
            throw new PaymentRuleException(
                "INVALID_PROVIDER",
                "Nhà cung cấp thanh toán không hợp lệ.");
    }

    public static void EnsurePending(WalletTopUpStatus status)
    {
        if (status != WalletTopUpStatus.Pending)
            throw new PaymentRuleException(
                "INVALID_TOPUP_STATE",
                "Chỉ giao dịch Pending mới được phép cập nhật.");
    }

    public static void ValidateCheckoutUrl(string checkoutUrl)
    {
        if (string.IsNullOrWhiteSpace(checkoutUrl))
            throw new PaymentRuleException(
                "INVALID_CHECKOUT_URL",
                "Checkout URL không hợp lệ.");
    }

    public static void ValidateProviderTransactionId(string providerTransactionId)
    {
        if (string.IsNullOrWhiteSpace(providerTransactionId))
            throw new PaymentRuleException(
                "INVALID_PROVIDER_TRANSACTION",
                "Mã giao dịch từ Gateway không hợp lệ.");
    }
}
