namespace MatchingService.Domain.Pricing;

/// <summary>Tính giá chuẩn: luôn giữ S = 1 và Eta = 1, bỏ qua hệ số cao điểm và khuyến mãi.</summary>
public sealed class StandardPricing : IPricingStrategy
{
    public string Name => "Standard";

    public decimal Calculate(
        double distanceKm,
        double durationMin,
        PricingParameters parameters)
        => PricingCalculator.Calculate(
            distanceKm, durationMin, parameters, applySurge: false, applyPromo: false);
}