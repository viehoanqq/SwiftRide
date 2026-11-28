using System.Net;
using System.Net.Http.Json;
using Moq;
using PaymentService.Application.DTOs;
using SwiftRide.Contracts.Events;
using SwiftRide.Contracts.Payments;

namespace PaymentService.Tests;

public class PaymentReadApiTests
{
    [Theory]
    [InlineData("service-read", HttpStatusCode.OK)]
    [InlineData("service-refund", HttpStatusCode.Forbidden)]
    [InlineData("Rider", HttpStatusCode.Forbidden)]
    public async Task RefundReceiptLookup_RequiresInternalReadScope(string identity, HttpStatusCode expected)
    {
        using var app = new PaymentReadFactory();
        app.Payments.Setup(p => p.FindRefundByKeyInternalAsync("refund-key", It.IsAny<CancellationToken>()))
            .ReturnsAsync(new RefundReceiptStatusResponse(app.PaymentId, "APPROVED_CUSTOMER_REFUND", PaymentState.REFUNDED));
        using var client = app.CreateClient();
        client.DefaultRequestHeaders.Authorization = new("Bearer", app.Token(identity));
        using var response = await client.GetAsync("/payments/refunds/by-key/refund-key");
        Assert.Equal(expected, response.StatusCode);
        if (expected == HttpStatusCode.OK)
            Assert.Equal(app.PaymentId, (await response.Content.ReadFromJsonAsync<RefundReceiptStatusResponse>())!.PaymentId);
    }

    [Theory]
    [InlineData("identity-wallet", "Driver", 204)]
    [InlineData("identity-wallet", "Rider", 204)]
    [InlineData("identity-wallet", "Platform", 400)]
    [InlineData("Rider", "Rider", 403)]
    [InlineData("Driver", "Driver", 403)]
    [InlineData("service-create", "Rider", 403)]
    [InlineData("anonymous", "Rider", 401)]
    public async Task WalletRegistration_RequiresIdentityScope_AndValidRole(string identity, string role, int expected)
    {
        using var app = new PaymentReadFactory();
        using var client = app.CreateClient();
        if (identity != "anonymous") client.DefaultRequestHeaders.Authorization = new("Bearer", app.Token(identity));
        using var response = await client.PutAsJsonAsync($"/internal/accounts/users/{app.UserId}", new UserRegistered(app.UserId, role));
        Assert.Equal((HttpStatusCode)expected, response.StatusCode);
        app.Accounts.Verify(a => a.EnsureUserAccountAsync(app.UserId,
            It.IsAny<PaymentService.Domain.Enums.OwnerType>(), It.IsAny<CancellationToken>()),
            expected == 204 ? Times.Once() : Times.Never());
    }

    [Theory]
    [InlineData("service-create", false, 201)]
    [InlineData("service-create", true, 200)]
    [InlineData("Rider", false, 403)]
    [InlineData("Driver", false, 403)]
    [InlineData("service-refund", false, 403)]
    [InlineData("anonymous", false, 401)]
    public async Task Create_IsInternal_AndReturnsCreatedOrReplay(string identity, bool replay, int expected)
    {
        using var app = new PaymentReadFactory();
        using var client = app.CreateClient();
        app.Payments.Setup(p => p.CreateAsync(It.IsAny<CreatePaymentRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new PaymentCreationResult(new(app.PaymentId, PaymentState.SUCCEEDED), replay));
        if (identity != "anonymous") client.DefaultRequestHeaders.Authorization = new("Bearer", app.Token(identity));
        var request = new CreatePaymentRequest(app.TripId, app.UserId, Guid.NewGuid(), 100m, PaymentMethod.WALLET, "create-once");
        using var response = await client.PostAsJsonAsync("/payments", request);
        Assert.Equal((HttpStatusCode)expected, response.StatusCode);
        app.Payments.Verify(p => p.CreateAsync(It.IsAny<CreatePaymentRequest>(), It.IsAny<CancellationToken>()),
            expected is 200 or 201 ? Times.Once() : Times.Never());
        if (expected is 200 or 201)
        {
            var body = await response.Content.ReadFromJsonAsync<CreatePaymentResponse>();
            Assert.Equal(app.PaymentId, body!.PaymentId);
            Assert.Equal(PaymentState.SUCCEEDED, body.Status);
        }
    }

    [Theory]
    [InlineData("Rider", "id", 200)]
    [InlineData("Driver", "id", 403)]
    [InlineData("Rider", "trip", 200)]
    [InlineData("Driver", "trip", 200)]
    [InlineData("Rider", "wallet", 200)]
    [InlineData("Driver", "wallet", 200)]
    [InlineData("service-create", "refund", 403)]
    [InlineData("service-refund", "refund", 200)]
    [InlineData("Rider", "refund", 403)]
    [InlineData("Driver", "refund", 403)]
    [InlineData("service-refund", "wallet", 403)]
    [InlineData("anonymous", "wallet", 401)]
    public async Task Policies_UseVerifiedCallerAndKeepRefundInternal(string identity, string endpoint, int expected)
    {
        using var app = new PaymentReadFactory();
        using var client = app.CreateClient();
        if (identity != "anonymous") client.DefaultRequestHeaders.Authorization = new("Bearer", app.Token(identity));
        var path = endpoint switch
        {
            "id" => $"/payments/{app.PaymentId}", "trip" => $"/payments/by-trip/{app.TripId}",
            "refund" => $"/payments/{app.PaymentId}/refund", _ => "/wallets/me"
        };
        client.DefaultRequestHeaders.Add(PaymentProtocol.IdempotencyHeader, "refund-test");
        using var response = endpoint == "refund"
            ? await client.PostAsJsonAsync(path, new RefundPaymentRequest("Customer request"))
            : await client.GetAsync(path);
        Assert.Equal((HttpStatusCode)expected, response.StatusCode);
        if (expected == 200 && endpoint == "wallet")
            app.Wallets.Verify(w => w.GetMineAsync(app.UserId, identity, It.IsAny<CancellationToken>()), Times.Once);
        if (expected == 200 && endpoint == "id")
            app.Payments.Verify(p => p.GetByIdAsync(app.PaymentId, app.UserId, It.IsAny<CancellationToken>()), Times.Once);
        if (expected == 200 && endpoint == "trip")
            app.Payments.Verify(p => p.GetByTripAsync(app.TripId, app.UserId, identity, It.IsAny<CancellationToken>()), Times.Once);
        if (endpoint == "refund")
            app.Payments.Verify(p => p.RefundAsync(app.PaymentId, It.IsAny<RefundPaymentRequest>(), "refund-test", It.IsAny<CancellationToken>()),
                expected == 200 ? Times.Once() : Times.Never());
    }
}
