using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using TripService.Infrastructure.Persistence;

namespace TripService.Tests.Persistence;

// Explicit opt-in. Each test creates and deletes its own uniquely named database.
public sealed class SqlServerFactAttribute : FactAttribute
{
    public SqlServerFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("SWIFTRIDE_TEST_SQLSERVER")))
            Skip = "Set SWIFTRIDE_TEST_SQLSERVER to a SQL Server connection with CREATE DATABASE permission.";
    }
}

internal sealed class SqlServerTestDatabase : IAsyncDisposable
{
    private readonly string _connection;
    private readonly string _name = "SwiftRideTests_" + Guid.NewGuid().ToString("N");

    private SqlServerTestDatabase()
    {
        var builder = new SqlConnectionStringBuilder(
            Environment.GetEnvironmentVariable("SWIFTRIDE_TEST_SQLSERVER"));
        builder.InitialCatalog = _name;
        _connection = builder.ConnectionString;
    }

    public TripDbContext Context() => new(new DbContextOptionsBuilder<TripDbContext>()
        .UseSqlServer(_connection).Options);

    public static async Task<SqlServerTestDatabase> CreateAsync()
    {
        var database = new SqlServerTestDatabase();
        try
        {
            await using var db = database.Context();
            await db.Database.EnsureCreatedAsync();
            return database;
        }
        catch
        {
            await database.DisposeAsync();
            throw;
        }
    }

    public async ValueTask DisposeAsync()
    {
        // Never delete the database supplied in the environment variable.
        if (new SqlConnectionStringBuilder(_connection).InitialCatalog != _name ||
            !_name.StartsWith("SwiftRideTests_", StringComparison.Ordinal))
            throw new InvalidOperationException("Unexpected test database name.");
        await using var db = Context();
        await db.Database.EnsureDeletedAsync();
    }
}
