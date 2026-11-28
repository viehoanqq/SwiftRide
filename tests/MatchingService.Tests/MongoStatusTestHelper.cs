using MatchingService.Application.Services;
using MatchingService.Infrastructure.Mongo;
using MatchingService.Infrastructure.Repositories;
using MongoDB.Driver;

namespace MatchingService.Tests;

public class MongoStatusFactAttribute : FactAttribute
{
    public MongoStatusFactAttribute()
    {
        if (Environment.GetEnvironmentVariable("SWIFTRIDE_TEST_MONGO") is null)
            Skip = "Set SWIFTRIDE_TEST_MONGO to run an isolated MongoDB test.";
    }
}

internal static class MongoStatusTestHelper
{
    public static (MongoUrlBuilder Url, string DbName, MongoContext Context) CreateContext(string prefix)
    {
        var url = new MongoUrlBuilder(Environment.GetEnvironmentVariable("SWIFTRIDE_TEST_MONGO"));
        var name = prefix + Guid.NewGuid().ToString("N");
        url.DatabaseName = name;
        return (url, name, new MongoContext(url.ToString()));
    }

    public static TripLifecycleHandler CreateHandler(MongoContext context) =>
        new(new DriverRepository(context));

    public static Task DropAsync(MongoUrlBuilder url, string name) =>
        new MongoClient(url.ToString()).DropDatabaseAsync(name);
}
