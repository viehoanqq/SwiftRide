using MatchingService.Application.DTOs;
using MatchingService.Application.Exceptions;
using MatchingService.Application.Interfaces;
using MatchingService.Application.Services;
using MatchingService.Domain.Entities;
using MatchingService.Domain.Pricing;
using Moq;

namespace MatchingService.Tests.Services;

/// <summary>
/// Kiểm thử use-case báo giá (QuoteAppService):
/// không nhập PromoCode dùng Standard, nhập đúng mã áp dụng PromoPricing, mã sai bị từ chối và Surge luôn được ưu tiên.
/// </summary>
public class QuoteAppServiceTests
{
    private static PricingParameters DefaultParameters =>
        new(10000m, 1000m, 1m, 5000m, 1m, 0.1m);

    private static PricingStrategySelector CreateSelector() =>
        new(new StandardPricing(), new SurgePricing(), new PromoPricing());

    private static QuoteRequest SampleRequest(string? promoCode = null) =>
        new(Guid.NewGuid(), new(10.77, 106.69), new(10.80, 106.72), promoCode);

    [Fact]
    public async Task CalculateAsync_WithoutPromoCode_UsesStandardStrategy()
    {
        var drivers = new Mock<IDriverRepository>();
        drivers.Setup(r => r.AnyAvailableNearAsync(It.IsAny<GeoPoint>(), 5)).ReturnsAsync(true);
        var service = new QuoteAppService(drivers.Object, CreateSelector(), DefaultParameters);

        var quote = await service.CalculateAsync(SampleRequest());

        Assert.Equal("Standard", quote.Strategy);
        Assert.Equal(1m, quote.Params.Eta);
    }

    [Theory]
    [InlineData("GIAM20", 0.8)]
    [InlineData(" swiftride20 ", 0.8)]
    [InlineData("GIAM10", 0.9)]
    [InlineData("GIAM50", 0.5)]
    public async Task CalculateAsync_WithValidPromoCode_SelectsPromoAndAppliesEta(
        string promoCode, double expectedEta)
    {
        var drivers = new Mock<IDriverRepository>();
        drivers.Setup(r => r.AnyAvailableNearAsync(It.IsAny<GeoPoint>(), 5)).ReturnsAsync(true);
        var service = new QuoteAppService(drivers.Object, CreateSelector(), DefaultParameters);

        var standard = await service.CalculateAsync(SampleRequest());
        var discounted = await service.CalculateAsync(SampleRequest(promoCode));

        Assert.Equal("Promo", discounted.Strategy);
        Assert.Equal((decimal)expectedEta, discounted.Params.Eta);
        Assert.Equal(standard.Price * (decimal)expectedEta, discounted.Price);
    }

    [Fact]
    public async Task CalculateAsync_WithInvalidPromoCode_ThrowsValidationBeforeDriverQuery()
    {
        var drivers = new Mock<IDriverRepository>();
        var service = new QuoteAppService(drivers.Object, CreateSelector(), DefaultParameters);

        await Assert.ThrowsAsync<ValidationException>(() =>
            service.CalculateAsync(SampleRequest("KHONGTONTAI")));

        drivers.Verify(r => r.AnyAvailableNearAsync(It.IsAny<GeoPoint>(), It.IsAny<double>()), Times.Never);
    }

    [Fact]
    public async Task CalculateAsync_WhenSurgeActiveAndPromoProvided_PrioritizesSurgeWithoutPromo()
    {
        var drivers = new Mock<IDriverRepository>();
        drivers.Setup(r => r.AnyAvailableNearAsync(It.IsAny<GeoPoint>(), 5)).ReturnsAsync(true);
        var surgeParams = DefaultParameters with { S = 1.5m };
        var service = new QuoteAppService(drivers.Object, CreateSelector(), surgeParams);

        var surgeOnly = await service.CalculateAsync(SampleRequest());
        var surgeWithPromo = await service.CalculateAsync(SampleRequest("GIAM20"));

        Assert.Equal("Surge", surgeWithPromo.Strategy);
        Assert.Equal(surgeOnly.Price, surgeWithPromo.Price);
    }
}
