using MatchingService.Infrastructure;
using MatchingService.Application.Interfaces;
using MatchingService.Application.Services;
using MatchingService.Domain.Pricing;
using Microsoft.OpenApi;
using MatchingService.Api.Middleware;
using MatchingService.Api.Security;

SwiftRide.Messaging.DotEnvLoader.Load();
var builder = WebApplication.CreateBuilder(args);

builder.Services.AddInfrastructure(builder.Configuration, builder.Environment);
builder.Services.AddScoped<MatchingService.Application.Services.MatchAppService>();
builder.Services.AddScoped<QuoteAppService>();
builder.Services.AddControllers();
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(options =>
{
    options.AddSecurityDefinition("Bearer", new OpenApiSecurityScheme
    {
        Type = SecuritySchemeType.Http,
        Scheme = "bearer",
        BearerFormat = "JWT",
        Description = "Dán accessToken lấy từ POST /auth/login (Identity Service)"
    });
    options.AddSecurityRequirement(document => new OpenApiSecurityRequirement
    {
        [new OpenApiSecuritySchemeReference("Bearer", document)] = []
    });
});

builder.Services.AddMatchingSecurity(builder.Configuration);

var pricingSection = builder.Configuration.GetRequiredSection("Pricing");

var pricingParameters = new PricingParameters(
    pricingSection.GetValue<decimal>("Cd"),
    pricingSection.GetValue<decimal>("Ct"),
    pricingSection.GetValue<decimal>("S"),
    pricingSection.GetValue<decimal>("Cm"),
    pricingSection.GetValue<decimal>("Eta"),
    pricingSection.GetValue<decimal>("Tax"));

_ = new StandardPricing().Calculate(0, 0, pricingParameters);

builder.Services.AddSingleton(pricingParameters);
builder.Services.AddSingleton<StandardPricing>();
builder.Services.AddSingleton<SurgePricing>();
builder.Services.AddSingleton<PromoPricing>();
builder.Services.AddSingleton<
    IPricingStrategySelector, PricingStrategySelector>();

var app = builder.Build();
app.UseMiddleware<SwiftRide.Messaging.CorrelationLoggingMiddleware>();

await app.Services.InitializeDatabaseAsync();
app.UseMiddleware<ExceptionMiddleware>();

if (app.Environment.IsDevelopment() || app.Configuration.GetValue<bool>("Swagger:Enabled"))
{
    app.UseSwagger();
    app.UseSwaggerUI();
}
app.UseAuthentication();
app.UseAuthorization();
app.MapControllers();
SwiftRide.Messaging.ServiceLogEndpointExtensions.MapSwiftRideLogs(app, "matching-service", "Matching Service (:5002)");

app.Run();
