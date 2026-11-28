using Moq;
using Moq.Protected;
using SwiftRide.Contracts.Payments;
using TripService.Infrastructure.Clients;

namespace TripService.Tests.Clients;

internal static class PaymentClientTestHelper
{
    public static CreatePaymentRequest SampleRequest(Guid? tripId = null)
    {
        var id = tripId ?? Guid.NewGuid();
        return new CreatePaymentRequest(
            id, Guid.NewGuid(), Guid.NewGuid(), 50000m,
            PaymentMethod.WALLET, PaymentProtocol.TripPaymentKey(id));
    }

    public static PaymentClient CreateClient(Mock<HttpMessageHandler> handlerMock)
    {
        var httpClient = new HttpClient(handlerMock.Object)
        {
            BaseAddress = new Uri("http://localhost:5003")
        };
        return new PaymentClient(httpClient);
    }

    public static Mock<HttpMessageHandler> MockHandler(Func<HttpRequestMessage, HttpResponseMessage> responder)
    {
        var handlerMock = new Mock<HttpMessageHandler>();
        handlerMock.Protected()
            .Setup<Task<HttpResponseMessage>>(
                "SendAsync",
                ItExpr.IsAny<HttpRequestMessage>(),
                ItExpr.IsAny<CancellationToken>())
            .Returns((HttpRequestMessage req, CancellationToken _) => Task.FromResult(responder(req)));
        return handlerMock;
    }
}
