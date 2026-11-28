namespace MatchingService.Domain.Pricing;

/// <summary>Tính giá giờ cao điểm: áp dụng hệ số surge S và không áp dụng giảm giá Eta.</summary>
public sealed class SurgePricing : IPricingStrategy
{
    public string Name => "Surge";

    public decimal Calculate(
        double distanceKm,
        double durationMin,
        PricingParameters parameters)
        => PricingCalculator.Calculate(
            distanceKm, durationMin, parameters, applySurge: true, applyPromo: false);
}