using TripService.Infrastructure;
using TripService.Api.Middleware;
using TripService.Api.Security;
using TripService.Application.Services;
using TripService.Application.Interfaces;
using TripService.Application.Options;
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

builder.Services.AddTripSecurity(builder.Configuration);

var app = builder.Build();
app.UseMiddleware<SwiftRide.Messaging.CorrelationLoggingMiddleware>();

if (!app.Environment.IsEnvironment("Testing"))
    await app.Services.MigrateDatabaseAsync();
app.UseMiddleware<ExceptionMiddleware>();

if (app.Environment.IsDevelopment() || app.Configuration.GetValue<bool>("Swagger:Enabled"))
{
    app.UseSwagger();
    app.UseSwaggerUI();
}

app.UseAuthentication();
app.UseAuthorization();

app.MapControllers();
SwiftRide.Messaging.ServiceLogEndpointExtensions.MapSwiftRideLogs(app, "trip-service", "Trip Service (:5001)");

app.Run();

public partial class Program { }
