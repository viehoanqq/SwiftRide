using Microsoft.EntityFrameworkCore;
using Npgsql;
using PaymentService.Application.DTOs;
using PaymentService.Application.Options;
using PaymentService.Application.Services;
using PaymentService.Infrastructure.Persistence;
using PaymentService.Infrastructure.Repositories;
using SwiftRide.Contracts.Payments;

namespace PaymentService.Tests;

// Explicit opt-in against PostgreSQL. Each test creates and deletes its own isolated database.
public sealed class PostgresFactAttribute : FactAttribute
{
    public PostgresFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("SWIFTRIDE_TEST_POSTGRES")))
            Skip = "Set SWIFTRIDE_TEST_POSTGRES to a PostgreSQL connection string with CREATE DATABASE permission.";
    }
}

internal sealed class PostgresTestDatabase : IAsyncDisposable
{
    private readonly string _adminConnection;
    private readonly string _connection;
    private readonly string _name = "swiftride_pay_tests_" + Guid.NewGuid().ToString("N");

    private PostgresTestDatabase()
    {
        var raw = Environment.GetEnvironmentVariable("SWIFTRIDE_TEST_POSTGRES")!;
        var builder = new NpgsqlConnectionStringBuilder(raw);
        _adminConnection = new NpgsqlConnectionStringBuilder(raw) { Database = "postgres" }.ConnectionString;
        builder.Database = _name;
        _connection = builder.ConnectionString;
    }

    public PayDbContext Context() => new(new DbContextOptionsBuilder<PayDbContext>()
        .UseNpgsql(_connection)
        .UseSnakeCaseNamingConvention()
        .Options);

    public static async Task<PostgresTestDatabase> CreateAsync()
    {
        var database = new PostgresTestDatabase();
        try
        {
            await using var db = database.Context();
            await db.Database.MigrateAsync();
            return database;
        }
        catch
        {
            await database.DisposeAsync();
            throw;
        }
    }

    public static PaymentCheckoutService Checkout(PayDbContext db) => new(
        new PaymentRepository(db), new AccountRepository(db), new UnitOfWork(db),
        new PaymentOptions { DriverRate = 0.75m });

    public static RefundAppService Refunds(PayDbContext db) => new(
        new PaymentRepository(db), new RefundRepository(db), new AccountRepository(db), new UnitOfWork(db));

    public static CreatePaymentRequest WalletRequest() => new(Guid.NewGuid(),
        Guid.Parse("11111111-0000-0000-0000-000000000001"),
        Guid.Parse("22222222-0000-0000-0000-000000000001"), 50000.01m,
        PaymentMethod.WALLET, Guid.NewGuid().ToString());

    public async ValueTask DisposeAsync()
    {
        if (!_name.StartsWith("swiftride_pay_tests_", StringComparison.Ordinal))
            throw new InvalidOperationException("Unexpected test database name.");

        NpgsqlConnection.ClearAllPools();
        await using var conn = new NpgsqlConnection(_adminConnection);
        await conn.OpenAsync();
        await using (var terminateCmd = conn.CreateCommand())
        {
            terminateCmd.CommandText = "SELECT pg_terminate_backend(pid) FROM pg_stat_activity WHERE datname = @name AND pid <> pg_backend_pid();";
            terminateCmd.Parameters.AddWithValue("name", _name);
            await terminateCmd.ExecuteNonQueryAsync();
        }

        await using var dropCmd = conn.CreateCommand();
        dropCmd.CommandText = $"""DROP DATABASE IF EXISTS "{_name}";""";
        await dropCmd.ExecuteNonQueryAsync();
    }
}
