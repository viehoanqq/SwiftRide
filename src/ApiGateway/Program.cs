SwiftRide.Messaging.DotEnvLoader.Load();
var builder = WebApplication.CreateBuilder(args);
foreach (var (cluster, service) in new[]
{
    ("trip", "TripService"), ("matching", "MatchingService"),
    ("payment", "PaymentService"), ("identity", "IdentityService")
})
{
    var address = builder.Configuration[$"Services:{service}"];
    if (!Uri.TryCreate(address, UriKind.Absolute, out var uri) ||
        (uri.Scheme != "http" && uri.Scheme != "https"))
        throw new InvalidOperationException($"Services:{service} must contain an HTTP service URL.");
    builder.Configuration[$"GatewayServices:{cluster}-service"] = address;
    builder.Configuration[$"ReverseProxy:Clusters:{cluster}:Destinations:d1:Address"] = address;
}

builder.Services.AddControllers();
builder.Services.AddHttpClient();   // cung cấp IHttpClientFactory để gọi sang các service
var corsOrigins = builder.Configuration.GetSection("Cors:AllowedOrigins").Get<string[]>() ?? [];
builder.Services.AddCors(options => options.AddDefaultPolicy(policy => policy
    .WithOrigins(corsOrigins)
    .AllowAnyHeader()
    .AllowAnyMethod()));
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen();
// YARP: chuyển tiếp request theo cấu hình "ReverseProxy" trong appsettings.json
builder.Services.AddReverseProxy()
    .LoadFromConfig(builder.Configuration.GetSection("ReverseProxy"));
var app = builder.Build();

app.UseCors();

if (app.Environment.IsDevelopment() || app.Configuration.GetValue<bool>("Swagger:Enabled"))
{
    app.UseSwagger();
    app.UseSwaggerUI(options =>
    {
        options.RoutePrefix = "swagger";
        options.SwaggerEndpoint("/_docs/identity/swagger/v1/swagger.json", "Identity Service");
        options.SwaggerEndpoint("/_docs/trip/swagger/v1/swagger.json", "Trip Service");
        options.SwaggerEndpoint("/_docs/matching/swagger/v1/swagger.json", "Matching Service");
        options.SwaggerEndpoint("/_docs/payment/swagger/v1/swagger.json", "Payment Service");
    });
}

app.Use(async (context, next) =>
{
    var segments = (context.Request.Path.Value ?? "")
        .Split('/', StringSplitOptions.RemoveEmptyEntries);

    var isBlockedPost = HttpMethods.IsPost(context.Request.Method) &&
        (
            (segments.Length == 1 &&
             string.Equals(segments[0], "payments", StringComparison.OrdinalIgnoreCase)) ||
            (segments.Length == 3 &&
             string.Equals(segments[0], "payments", StringComparison.OrdinalIgnoreCase) &&
             string.Equals(segments[2], "refund", StringComparison.OrdinalIgnoreCase))
        );

    if (isBlockedPost)
    {
        context.Response.StatusCode = StatusCodes.Status403Forbidden;
        await context.Response.WriteAsJsonAsync(new
        {
            code = "INTERNAL_ENDPOINT_ONLY",
            message = "API này chỉ dành cho giao tiếp nội bộ giữa các service."
        });
        return;
    }

    await next();
});

app.MapControllers();     // GET /health
app.MapReverseProxy();    // /auth/* → Identity Service
app.Run();
