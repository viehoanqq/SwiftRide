using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Http;
using Moq;
using Moq.Protected;
using TripService.Infrastructure.Clients;

namespace TripService.Tests.Clients;

internal static class MatchingClientTestHelper
{
    public static MatchingClient CreateClient(
        Mock<HttpMessageHandler> handlerMock,
        Mock<IHttpContextAccessor>? accessor = null)
    {
        accessor ??= new Mock<IHttpContextAccessor>();
        var httpClient = new HttpClient(
            new ForwardRequestHeadersHandler(accessor.Object) { InnerHandler = handlerMock.Object })
        {
            BaseAddress = new Uri("http://localhost:5002")
        };
        return new MatchingClient(httpClient, accessor.Object);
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

    public static Mock<HttpMessageHandler> MockJson<T>(HttpStatusCode statusCode, T body) =>
        MockHandler(_ => new HttpResponseMessage(statusCode) { Content = JsonContent.Create(body) });
}
