using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using PaymentService.Infrastructure.Persistence;

namespace PaymentService.Tests;

internal sealed class SqlitePayDbFixture : IDisposable
{
    private readonly DbContextOptions<PayDbContext> _options;
    private readonly SqliteConnection _connection;

    public SqlitePayDbFixture()
    {
        _connection = new SqliteConnection("Data Source=:memory:");
        _connection.Open();
        _options = new DbContextOptionsBuilder<PayDbContext>().UseSqlite(_connection).Options;

        using var context = new PayDbContext(_options);
        context.Database.ExecuteSqlRaw(@"
            CREATE TABLE Accounts (
                Id TEXT PRIMARY KEY,
                OwnerId TEXT NOT NULL,
                OwnerType INTEGER NOT NULL,
                Balance TEXT NOT NULL,
                Version INTEGER NOT NULL
            );
            CREATE TABLE Payments (
                Id TEXT PRIMARY KEY,
                TripId TEXT NOT NULL,
                IdempotencyKey TEXT NOT NULL,
                RiderId TEXT NOT NULL,
                DriverId TEXT NOT NULL,
                Amount TEXT NOT NULL,
                Method INTEGER NOT NULL,
                CardToken TEXT NULL,
                Status INTEGER NOT NULL,
                AttemptCount INTEGER NOT NULL,
                FailureReason TEXT NULL,
                CreatedAt TEXT NOT NULL,
                UpdatedAt TEXT NOT NULL
            );
            CREATE TABLE LedgerEntries (
                Id INTEGER PRIMARY KEY AUTOINCREMENT,
                PaymentId TEXT NOT NULL,
                AccountId TEXT NOT NULL,
                EntryType INTEGER NOT NULL,
                Amount TEXT NOT NULL,
                CreatedAt TEXT NULL,
                FOREIGN KEY (PaymentId) REFERENCES Payments(Id)
            );
        ");
    }

    public PayDbContext CreateContext() => new(_options);

    public void Dispose() => _connection.Dispose();
}
