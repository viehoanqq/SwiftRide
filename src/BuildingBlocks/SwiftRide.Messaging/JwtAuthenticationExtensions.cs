using System.Text;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.Tokens;

namespace SwiftRide.Messaging;

public static class JwtAuthenticationExtensions
{
    public static IServiceCollection AddSwiftRideJwtAuthentication(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
            .AddJwtBearer();

        services.AddOptions<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme)
            .Configure<IServiceProvider>((options, serviceProvider) =>
            {
                var config = serviceProvider.GetService<IConfiguration>() ?? configuration;
                var jwt = config.GetSection("Jwt");
                var key = jwt["Key"];

                options.MapInboundClaims = false;
                options.TokenValidationParameters = new TokenValidationParameters
                {
                    ValidateIssuer = true,
                    ValidIssuer = jwt["Issuer"],
                    ValidateAudience = true,
                    ValidAudience = jwt["Audience"],
                    ValidateLifetime = true,
                    ValidateIssuerSigningKey = true,
                    IssuerSigningKey = string.IsNullOrEmpty(key)
                        ? null
                        : new SymmetricSecurityKey(Encoding.UTF8.GetBytes(key)),
                    ValidAlgorithms = [SecurityAlgorithms.HmacSha256],
                    ClockSkew = TimeSpan.FromSeconds(30),
                    NameClaimType = "name",
                    RoleClaimType = "role"
                };

                options.Events = new JwtBearerEvents
                {
                    OnChallenge = async context =>
                    {
                        context.HandleResponse();
                        context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                        context.Response.Headers.WWWAuthenticate = "Bearer";

                        var (code, message) = context.AuthenticateFailure switch
                        {
                            SecurityTokenExpiredException => ("TOKEN_EXPIRED", "Phiên đăng nhập đã hết hạn."),
                            not null => ("TOKEN_INVALID", "Token không hợp lệ."),
                            _ => ("UNAUTHORIZED", "Bạn cần đăng nhập để thực hiện thao tác này.")
                        };

                        await context.Response.WriteAsJsonAsync(new { code, message });
                    },
                    OnForbidden = async context =>
                    {
                        context.Response.StatusCode = StatusCodes.Status403Forbidden;
                        await context.Response.WriteAsJsonAsync(new
                        {
                            code = "FORBIDDEN",
                            message = "Bạn không có quyền thực hiện thao tác này."
                        });
                    }
                };
            })
            .Validate(options =>
            {
                var parameters = options.TokenValidationParameters;
                return !string.IsNullOrWhiteSpace(parameters.ValidIssuer) &&
                    !string.IsNullOrWhiteSpace(parameters.ValidAudience) &&
                    parameters.IssuerSigningKey is SymmetricSecurityKey signingKey &&
                    signingKey.Key.Length >= 32;
            }, "Configure Jwt:Issuer, Jwt:Audience and a Jwt:Key of at least 32 bytes.")
            .ValidateOnStart();

        return services;
    }
}
