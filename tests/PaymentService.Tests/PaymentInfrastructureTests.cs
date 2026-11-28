using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Moq;
using PaymentService.Application.Exceptions;
using PaymentService.Application.Interfaces;
using PaymentService.Application.Options;
using PaymentService.Application.Services;
using PaymentService.Infrastructure;
using PaymentService.Infrastructure.Persistence;
using PaymentService.Infrastructure.Repositories;
using SwiftRide.Contracts.Payments;

namespace PaymentService.Tests;

public class PaymentInfrastructureTests
{
    internal static PayDbContext CreateContext()
    {
        var options = new DbContextOptionsBuilder<PayDbContext>()
            .UseNpgsql("Host=localhost;Port=5433;Database=PayDb;Username=swiftride;Password=swiftride")
            .UseSnakeCaseNamingConvention()
            .Options;
        return new PayDbContext(options);
    }

    [Theory]
    [InlineData("Development", true)]
    [InlineData("Testing", true)]
    [InlineData("Production", false)]
    public void FakeCardProcessor_IsRegisteredOnlyInAllowedEnvironments(string environmentName, bool available)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:PayDb"] = "Host=localhost;Port=5433;Database=PayDb;Username=swiftride;Password=swiftride"
        }).Build();
        var environment = new Mock<IHostEnvironment>();
        environment.SetupGet(e => e.EnvironmentName).Returns(environmentName);
        var services = new ServiceCollection();
        services.AddSingleton(new PaymentOptions
        {
            DriverRate = 0.8m,
            FakeCard = new FakeCardOptions { Enabled = true }
        });
        services.AddInfrastructure(configuration, environment.Object);
        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        var factory = scope.ServiceProvider.GetRequiredService<IPaymentMethodProcessorFactory>();

        if (available)
            Assert.IsType<CardPaymentProcessor>(factory.For(PaymentMethod.CARD));
        else
            Assert.Throws<ValidationException>(() => factory.For(PaymentMethod.CARD));
    }

    [Fact]
    public void AddInfrastructure_RegistersAllRepositoriesAndUnitOfWorkAsScoped()
    {
        var connSection = new Mock<IConfigurationSection>();
        connSection.Setup(s => s["PayDb"])
            .Returns("Host=localhost;Port=5433;Database=PayDb;Username=swiftride;Password=swiftride");
        var config = new Mock<IConfiguration>();
        config.Setup(c => c.GetSection("ConnectionStrings")).Returns(connSection.Object);

        var services = new ServiceCollection();
        services.AddInfrastructure(config.Object);
        using var provider = services.BuildServiceProvider();

        using var scope1 = provider.CreateScope();
        using var scope2 = provider.CreateScope();

        Assert.IsType<AccountRepository>(scope1.ServiceProvider.GetRequiredService<IAccountRepository>());
        Assert.IsType<PaymentRepository>(scope1.ServiceProvider.GetRequiredService<IPaymentRepository>());
        Assert.IsType<LedgerRepository>(scope1.ServiceProvider.GetRequiredService<ILedgerRepository>());
        Assert.IsType<RefundRepository>(scope1.ServiceProvider.GetRequiredService<IRefundRepository>());
        Assert.IsType<UnitOfWork>(scope1.ServiceProvider.GetRequiredService<IUnitOfWork>());

        Assert.Same(scope1.ServiceProvider.GetRequiredService<IUnitOfWork>(), scope1.ServiceProvider.GetRequiredService<IUnitOfWork>());
        Assert.NotSame(scope1.ServiceProvider.GetRequiredService<IUnitOfWork>(), scope2.ServiceProvider.GetRequiredService<IUnitOfWork>());
    }

    [Fact]
    public async Task AccountRepository_GetForUpdateAsync_RequiresActiveTransaction()
    {
        using var db = CreateContext();
        var repo = new AccountRepository(db);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            repo.GetForUpdateAsync([Guid.NewGuid()], CancellationToken.None));
    }

    [Fact]
    public async Task UnitOfWork_ExecuteAsync_RejectsNullOperation()
    {
        using var db = CreateContext();
        var uow = new UnitOfWork(db);

        await Assert.ThrowsAsync<ArgumentNullException>(() =>
            uow.ExecuteAsync<int>(null!, CancellationToken.None));
    }
}
