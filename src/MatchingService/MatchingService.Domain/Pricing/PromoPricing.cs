namespace MatchingService.Domain.Pricing;

/// <summary>Tính giá khuyến mãi: áp dụng hệ số giảm giá Eta trên giá chuẩn, không cộng hệ số surge S.</summary>
public sealed class PromoPricing : IPricingStrategy
{
    public string Name => "Promo";

    public decimal Calculate(
        double distanceKm,
        double durationMin,
        PricingParameters parameters)
        => PricingCalculator.Calculate(
            distanceKm, durationMin, parameters, applySurge: false, applyPromo: true);
}