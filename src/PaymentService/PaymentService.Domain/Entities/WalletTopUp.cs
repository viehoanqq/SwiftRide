using PaymentService.Domain.Enums;

namespace PaymentService.Domain.Entities;

public class WalletTopUp
{
    public Guid Id { get; private set; }
    public Guid RiderId { get; private set; }
    public Guid AccountId { get; private set; }
    public decimal Amount { get; private set; }
    public WalletTopUpStatus Status { get; private set; }
    public string IdempotencyKey { get; private set; } = null!;
    public string Provider { get; private set; } = null!;
    public string? ProviderOrderCode { get; private set; }
    public string? ProviderTransactionId { get; private set; }
    public string? CheckoutUrl { get; private set; }
    public string? FailureReason { get; private set; }
    public DateTime CreatedAt { get; private set; }
    public DateTime UpdatedAt { get; private set; }
    public DateTime? ExpiresAt { get; private set; }
    public DateTime? CompletedAt { get; private set; }

    // EF Core
    private WalletTopUp()
    {
    }

    public WalletTopUp(
        Guid riderId,
        Guid accountId,
        decimal amount,
        string idempotencyKey,
        string provider)
    {
        WalletTopUpValidator.ValidateCreation(riderId, accountId, amount, idempotencyKey, provider);

        Id = Guid.NewGuid();
        RiderId = riderId;
        AccountId = accountId;
        Amount = amount;
        IdempotencyKey = idempotencyKey;
        Provider = provider.Trim().ToUpperInvariant();
        Status = WalletTopUpStatus.Pending;
        CreatedAt = DateTime.UtcNow;
        UpdatedAt = CreatedAt;
    }

    public void SetCheckout(
        string? providerOrderCode,
        string checkoutUrl,
        DateTime? expiresAt)
    {
        WalletTopUpValidator.EnsurePending(Status);
        WalletTopUpValidator.ValidateCheckoutUrl(checkoutUrl);

        ProviderOrderCode = providerOrderCode;
        CheckoutUrl = checkoutUrl;
        ExpiresAt = expiresAt;
        UpdatedAt = DateTime.UtcNow;
    }

    public void MarkSucceeded(string providerTransactionId)
    {
        WalletTopUpValidator.EnsurePending(Status);
        WalletTopUpValidator.ValidateProviderTransactionId(providerTransactionId);

        ProviderTransactionId = providerTransactionId;
        Status = WalletTopUpStatus.Succeeded;
        FailureReason = null;
        CompletedAt = DateTime.UtcNow;
        UpdatedAt = CompletedAt.Value;
    }

    public void MarkFailed(string reason)
    {
        WalletTopUpValidator.EnsurePending(Status);

        Status = WalletTopUpStatus.Failed;
        FailureReason = string.IsNullOrWhiteSpace(reason) ? "PAYMENT_FAILED" : reason;
        CompletedAt = DateTime.UtcNow;
        UpdatedAt = CompletedAt.Value;
    }

    public void MarkExpired()
    {
        WalletTopUpValidator.EnsurePending(Status);

        Status = WalletTopUpStatus.Expired;
        FailureReason = "PAYMENT_EXPIRED";
        CompletedAt = DateTime.UtcNow;
        UpdatedAt = CompletedAt.Value;
    }
}
