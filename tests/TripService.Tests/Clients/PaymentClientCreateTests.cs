using System.Net;
using System.Net.Http.Json;
using Moq;
using Moq.Protected;
using SwiftRide.Contracts.Payments;
using TripService.Application.Exceptions;

namespace TripService.Tests.Clients;

public class PaymentClientCreateTests
{
    [Theory]
    [InlineData(HttpStatusCode.Created, PaymentState.SUCCEEDED)]
    [InlineData(HttpStatusCode.OK, PaymentState.FAILED)]
    public async Task CreateAsync_Accepts201And200_AndSendsIdempotencyHeader(
        HttpStatusCode statusCode,
        PaymentState expectedState)
    {
        var request = PaymentClientTestHelper.SampleRequest();
        var paymentId = Guid.NewGuid();
        HttpRequestMessage? captured = null;

        var handlerMock = PaymentClientTestHelper.MockHandler(req =>
        {
            captured = req;
            return new HttpResponseMessage(statusCode)
            {
                Content = JsonContent.Create(new CreatePaymentResponse(paymentId, expectedState))
            };
        });

        var client = PaymentClientTestHelper.CreateClient(handlerMock);
        var response = await client.CreateAsync(request, CancellationToken.None);

        Assert.Equal(paymentId, response.PaymentId);
        Assert.Equal(expectedState, response.Status);
        Assert.NotNull(captured);
        Assert.Equal(HttpMethod.Post, captured.Method);
        Assert.Equal("/payments", captured.RequestUri!.AbsolutePath);
        Assert.True(captured.Headers.TryGetValues(PaymentProtocol.IdempotencyHeader, out var values));
        Assert.Equal(request.IdempotencyKey, Assert.Single(values));
    }

    [Fact]
    public async Task CreateAsync_Throws504_WhenTimedOut()
    {
        var handlerMock = new Mock<HttpMessageHandler>();
        handlerMock.Protected()
            .Setup<Task<HttpResponseMessage>>("SendAsync", ItExpr.IsAny<HttpRequestMessage>(), ItExpr.IsAny<CancellationToken>())
            .ThrowsAsync(new TaskCanceledException("Simulated timeout"));

        var ex = await Assert.ThrowsAsync<DownstreamException>(() =>
            PaymentClientTestHelper.CreateClient(handlerMock).CreateAsync(PaymentClientTestHelper.SampleRequest(), CancellationToken.None));

        Assert.Equal(504, ex.StatusCode);
        Assert.Equal(PaymentErrorCodes.PaymentTimeout, ex.Code);
    }

    [Theory]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(HttpStatusCode.Conflict)]
    [InlineData(HttpStatusCode.BadRequest)]
    public async Task CreateAsync_Throws502_WhenPaymentReturnsErrorStatus(HttpStatusCode statusCode)
    {
        var handlerMock = PaymentClientTestHelper.MockHandler(_ => new HttpResponseMessage(statusCode));

        var ex = await Assert.ThrowsAsync<DownstreamException>(() =>
            PaymentClientTestHelper.CreateClient(handlerMock).CreateAsync(PaymentClientTestHelper.SampleRequest(), CancellationToken.None));

        Assert.Equal(502, ex.StatusCode);
        Assert.Equal(PaymentErrorCodes.PaymentUnavailable, ex.Code);
    }

    [Fact]
    public async Task CreateAsync_Throws502_WhenNetworkFails()
    {
        var handlerMock = new Mock<HttpMessageHandler>();
        handlerMock.Protected()
            .Setup<Task<HttpResponseMessage>>("SendAsync", ItExpr.IsAny<HttpRequestMessage>(), ItExpr.IsAny<CancellationToken>())
            .ThrowsAsync(new HttpRequestException("Connection refused"));

        var ex = await Assert.ThrowsAsync<DownstreamException>(() =>
            PaymentClientTestHelper.CreateClient(handlerMock).CreateAsync(PaymentClientTestHelper.SampleRequest(), CancellationToken.None));

        Assert.Equal(502, ex.StatusCode);
        Assert.Equal(PaymentErrorCodes.PaymentUnavailable, ex.Code);
    }

    [Fact]
    public async Task CreateAsync_Throws502InvalidResponse_WhenPayloadInvalid()
    {
        var handlerMock = PaymentClientTestHelper.MockHandler(_ => new HttpResponseMessage(HttpStatusCode.Created)
        {
            Content = JsonContent.Create(new CreatePaymentResponse(Guid.Empty, PaymentState.SUCCEEDED))
        });

        var ex = await Assert.ThrowsAsync<DownstreamException>(() =>
            PaymentClientTestHelper.CreateClient(handlerMock).CreateAsync(PaymentClientTestHelper.SampleRequest(), CancellationToken.None));

        Assert.Equal(502, ex.StatusCode);
        Assert.Equal(PaymentErrorCodes.InvalidPaymentResponse, ex.Code);
    }
}
