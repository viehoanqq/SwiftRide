using System.IdentityModel.Tokens.Jwt;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using SwiftRide.Messaging;

namespace MatchingService.Tests;

public class JwtAuthenticationTests
{
    [Theory]
    [InlineData(null, "swiftride", "test-only-signing-key-with-32-plus-bytes")]
    [InlineData("swiftride-identity", null, "test-only-signing-key-with-32-plus-bytes")]
    [InlineData("swiftride-identity", "swiftride", "too-short-key")]
    [InlineData("swiftride-identity", "swiftride", null)]
    public async Task AddSwiftRideJwtAuthentication_InvalidConfig_FailsFastOnStart(
        string? issuer,
        string? audience,
        string? key)
    {
        using var host = Host.CreateDefaultBuilder()
            .ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(
                new Dictionary<string, string?>
                {
                    ["Jwt:Issuer"] = issuer,
                    ["Jwt:Audience"] = audience,
                    ["Jwt:Key"] = key
                }))
            .ConfigureServices((context, services) =>
                services.AddSwiftRideJwtAuthentication(context.Configuration))
            .Build();

        var ex = await Assert.ThrowsAsync<OptionsValidationException>(() => host.StartAsync());
        Assert.Contains("at least 32 bytes", ex.Message);
    }

    [Fact]
    public async Task AddSwiftRideJwtAuthentication_ValidConfig_ConfiguresStrictValidation()
    {
        using var host = Host.CreateDefaultBuilder()
            .ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(
                new Dictionary<string, string?>
                {
                    ["Jwt:Issuer"] = "swiftride-identity",
                    ["Jwt:Audience"] = "swiftride",
                    ["Jwt:Key"] = "test-only-signing-key-with-32-plus-bytes"
                }))
            .ConfigureServices((context, services) =>
                services.AddSwiftRideJwtAuthentication(context.Configuration))
            .Build();

        await host.StartAsync();
        try
        {
            var options = host.Services
                .GetRequiredService<IOptionsMonitor<JwtBearerOptions>>()
                .Get(JwtBearerDefaults.AuthenticationScheme);

            Assert.False(options.MapInboundClaims);
            Assert.True(options.TokenValidationParameters.ValidateIssuer);
            Assert.True(options.TokenValidationParameters.ValidateAudience);
            Assert.True(options.TokenValidationParameters.ValidateLifetime);
            Assert.True(options.TokenValidationParameters.ValidateIssuerSigningKey);
            Assert.Equal("swiftride-identity", options.TokenValidationParameters.ValidIssuer);
            Assert.Equal("swiftride", options.TokenValidationParameters.ValidAudience);
            Assert.Equal(TimeSpan.FromSeconds(30), options.TokenValidationParameters.ClockSkew);
            Assert.Equal("name", options.TokenValidationParameters.NameClaimType);
            Assert.Equal("role", options.TokenValidationParameters.RoleClaimType);
            Assert.Equal([SecurityAlgorithms.HmacSha256], options.TokenValidationParameters.ValidAlgorithms);
        }
        finally
        {
            await host.StopAsync();
        }
    }
}
