using TripService.Infrastructure;
using TripService.Api.Middleware;              // thÃªm
using TripService.Application.Services;  
using TripService.Application.Interfaces;
using TripService.Application.Options;

using System.Text;                                       // thÃªm
using Microsoft.AspNetCore.Authentication.JwtBearer;     // thÃªm
using Microsoft.IdentityModel.Tokens;                    // thÃªm
using Microsoft.OpenApi; 

SwiftRide.Messaging.DotEnvLoader.Load();
var builder = WebApplication.CreateBuilder(args);

builder.Services.AddInfrastructure(builder.Configuration, builder.Environment);
builder.Services.AddScoped<TripAppService>();
builder.Services.AddScoped<ITripDriverWorkflow>(serviceProvider =>
    serviceProvider.GetRequiredService<TripAppService>());
builder.Services.AddOptions<TripWorkflowOptions>()
    .Bind(builder.Configuration.GetSection(TripWorkflowOptions.SectionName))
    .Validate(o => o.QuoteConfirmationTimeoutSeconds is >= 1 and <= 86400 &&
        o.QuoteExpiryPollSeconds is >= 1 and <= 300 && o.QuoteExpiryBatchSize is >= 1 and <= 500,
        "Trip quote expiry configuration is invalid.")
    .ValidateOnStart();
builder.Services.AddSingleton(sp => sp.GetRequiredService<
    Microsoft.Extensions.Options.IOptions<TripWorkflowOptions>>().Value);

builder.Services.AddControllers();
builder.Services.AddEndpointsApiExplorer();



// â† Sá»¬A: thÃªm nÃºt "Authorize" vÃ o Swagger Ä‘á»ƒ dÃ¡n token khi test
builder.Services.AddSwaggerGen(options =>
{
    options.AddSecurityDefinition("Bearer", new OpenApiSecurityScheme
    {
        Type = SecuritySchemeType.Http,
        Scheme = "bearer",
        BearerFormat = "JWT",
        Description = "POST /auth/login"
    });
    options.AddSecurityRequirement(document => new OpenApiSecurityRequirement
    {
        [new OpenApiSecuritySchemeReference("Bearer", document)] = []
    });
});


var jwt = builder.Configuration.GetSection("Jwt");
builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer(options =>
    {
        options.MapInboundClaims = false;            // giá»¯ nguyÃªn tÃªn claim "sub", "name", "role"
        options.TokenValidationParameters = new TokenValidationParameters
        {
            ValidIssuer = jwt["Issuer"],             // pháº£i khá»›p lÃºc kÃ½ trong JwtTokenService
            ValidAudience = jwt["Audience"],
            IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwt["Key"]!)),
            ClockSkew = TimeSpan.FromSeconds(30),    // cho lá»‡ch giá» tá»‘i Ä‘a 30s (máº·c Ä‘á»‹nh 5 phÃºt)
            NameClaimType = "name",
            RoleClaimType = "role"                   // Ä‘á»ƒ sau nÃ y [Authorize(Roles = "Driver")] Ä‘á»c Ä‘Ãºng
        };
        options.Events = new JwtBearerEvents
{
    OnForbidden = async context =>
    {
        context.Response.StatusCode = StatusCodes.Status403Forbidden;

        await context.Response.WriteAsJsonAsync(new
        {
            code = "FORBIDDEN",
            message = "Bạn không có quyền thực hiện thao tác này."
        });
    },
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
    }
};
    });
builder.Services.AddAuthorization();



var app = builder.Build();
app.UseMiddleware<SwiftRide.Messaging.CorrelationLoggingMiddleware>();





if (!app.Environment.IsEnvironment("Testing"))
    await app.Services.MigrateDatabaseAsync();
app.UseMiddleware<ExceptionMiddleware>();              // â† thÃªm, Ä‘áº·t TRÆ¯á»šC Swagger vÃ  MapControllers

if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();
}

app.UseAuthentication();     // â† THÃŠM: Ä‘á»c vÃ  kiá»ƒm tra token. PHáº¢I Ä‘á»©ng TRÆ¯á»šC UseAuthorization

app.UseAuthorization();

app.MapControllers();
SwiftRide.Messaging.ServiceLogEndpointExtensions.MapSwiftRideLogs(app, "trip-service", "Trip Service (:5001)");

app.Run();

public partial class Program { }

