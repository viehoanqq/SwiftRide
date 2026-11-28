using Microsoft.EntityFrameworkCore;
using PaymentService.Application.DTOs;
using PaymentService.Application.Exceptions;
using PaymentService.Infrastructure.Messaging;
using PaymentService.Infrastructure.Repositories;
using SwiftRide.Contracts.Payments;

namespace PaymentService.Tests;

public sealed class FakeCardGatewayTests
{
    [PostgresFact]
    public async Task Gateway_AuthorizationLookupAndRefundAreIdempotentAcrossContexts()
    {
        await using var database = await PaymentConsumerDatabase.CreateAsync();
        const string authorizationKey = "gateway-auth-1";
        const string refundKey = "gateway-refund-1";
        await using (var db = database.Context())
        {
            var gateway = new FakeCardAuthorizationGateway(db);
            await new UnitOfWork(db).ExecuteAsync(async ct =>
                await gateway.AuthorizeAsync(FakeCardTokens.Approved, authorizationKey, 50_000m, ct),
                CancellationToken.None);
        }
        await using (var db = database.Context())
        {
            var gateway = new FakeCardAuthorizationGateway(db);
            Assert.Equal(CardAuthorizationResult.Approved,
                await gateway.FindAuthorizationAsync(authorizationKey, CancellationToken.None));
            await new UnitOfWork(db).ExecuteAsync(async ct =>
            {
                Assert.Equal(CardAuthorizationResult.Approved,
                    await gateway.AuthorizeAsync(FakeCardTokens.Approved, authorizationKey, 50_000m, ct));
                await gateway.RefundAsync(authorizationKey, refundKey, 50_000m, ct);
                return 0;
            }, CancellationToken.None);
        }
        await using (var db = database.Context())
        {
            var gateway = new FakeCardAuthorizationGateway(db);
            await new UnitOfWork(db).ExecuteAsync(async ct =>
            {
                await gateway.RefundAsync(authorizationKey, refundKey, 50_000m, ct);
                await Assert.ThrowsAsync<ConflictException>(() =>
                    gateway.AuthorizeAsync(FakeCardTokens.Declined, authorizationKey, 50_000m, ct));
                await Assert.ThrowsAsync<ConflictException>(() =>
                    gateway.RefundAsync(authorizationKey, "different-refund-key", 50_000m, ct));
                return 0;
            }, CancellationToken.None);
            Assert.Single(await db.FakeCardAuthorizations.ToListAsync());
            Assert.Single(await db.FakeCardRefunds.ToListAsync());
        }
    }
}
