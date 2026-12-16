using IdentityService.Infrastructure;
using IdentityService.Api.Middleware;
using IdentityService.Api.Security;
using IdentityService.Application.Services;
using IdentityService.Infrastructure.Persistence;
using IdentityService.Application.Interfaces;
using Microsoft.OpenApi;

SwiftRide.Messaging.DotEnvLoader.Load();
var builder = WebApplication.CreateBuilder(args);

builder.Services.AddInfrastructure(builder.Configuration, builder.Environment);
builder.Services.AddScoped<AuthAppService>();         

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


builder.Services.AddIdentitySecurity(builder.Configuration);



var app = builder.Build();
app.UseMiddleware<SwiftRide.Messaging.CorrelationLoggingMiddleware>();





if (!app.Environment.IsEnvironment("Testing"))
    await app.Services.MigrateDatabaseAsync();
if (!app.Environment.IsEnvironment("Testing"))
{
    using var scope = app.Services.CreateScope();
    await AdminBootstrapper.ProvisionAsync(
        scope.ServiceProvider.GetRequiredService<UserDbContext>(),
        scope.ServiceProvider.GetRequiredService<IPasswordHasher>(),
        app.Configuration);
}
app.UseMiddleware<ExceptionMiddleware>();

if (app.Environment.IsDevelopment() || app.Configuration.GetValue<bool>("Swagger:Enabled"))
{
    app.UseSwagger();
    app.UseSwaggerUI();
}

app.UseAuthentication();

app.UseAuthorization();

app.MapControllers();
SwiftRide.Messaging.ServiceLogEndpointExtensions.MapSwiftRideLogs(app, "identity-service", "Identity Service (:5004)");

app.Run();

public partial class Program { }

