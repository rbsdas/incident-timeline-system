using IncidentTimeline.Connectors.Exceptions;
using IncidentTimeline.Connectors.Mapping;
using IncidentTimeline.Connectors.Models;
using IncidentTimeline.Connectors.MongoDb;
using Microsoft.Extensions.Options;
using MongoDB.Bson;
using MongoDB.Driver;

namespace IncidentTimeline.Connectors.Tests;

/// <summary>
/// Requires a running MongoDB instance (docker-compose). Run with
/// `dotnet test --filter Category=Integration`; excluded from plain unit runs via
/// `dotnet test --filter Category!=Integration`.
/// </summary>
[Trait("Category", "Integration")]
public class MongoDbEventSourceConnectorIntegrationTests : IAsyncLifetime
{
    private static string ConnectionString =>
        Environment.GetEnvironmentVariable("MONGO_CONNECTOR_TEST_CONNECTION_STRING") ?? "mongodb://localhost:27017";

    private const string DatabaseName = "incident_timeline";
    private readonly string _collectionName = $"connector-test-{Guid.NewGuid():N}";
    private IMongoDatabase _database = null!;

    public async Task InitializeAsync()
    {
        _database = new MongoClient(ConnectionString).GetDatabase(DatabaseName);
        var collection = _database.GetCollection<BsonDocument>(_collectionName);
        await collection.InsertManyAsync(
        [
            new BsonDocument
            {
                { "timestamp", new DateTime(2026, 3, 15, 14, 3, 0, DateTimeKind.Utc) },
                { "source", "logs" }, { "service", "payment-api" }, { "type", "error" },
                { "message", "Payment gateway timeout." }, { "anomaly", true }
            },
            new BsonDocument
            {
                { "timestamp", new DateTime(2026, 3, 15, 14, 10, 0, DateTimeKind.Utc) },
                { "source", "logs" }, { "service", "order-processor" }, { "type", "info" },
                { "message", "Order processed." }
            },
            new BsonDocument
            {
                { "timestamp", new DateTime(2026, 3, 15, 15, 0, 0, DateTimeKind.Utc) },
                { "source", "logs" }, { "service", "payment-api" }, { "type", "info" },
                { "message", "Outside window." }
            }
        ]);
    }

    public async Task DisposeAsync() => await _database.DropCollectionAsync(_collectionName);

    private MongoDbEventSourceConnector BuildConnector(int timeoutSeconds = 10, string? defaultCollection = null) =>
        new(
            new MongoClient(ConnectionString).GetDatabase(DatabaseName),
            Options.Create(new MongoConnectorSettings
            {
                ConnectionString = ConnectionString,
                DatabaseName = DatabaseName,
                DefaultCollection = defaultCollection ?? _collectionName,
                TimeoutSeconds = timeoutSeconds
            }),
            new IdentityEventMapper());

    private static TimeWindow SeededWindow => new(
        new DateTime(2026, 3, 15, 14, 0, 0, DateTimeKind.Utc),
        new DateTime(2026, 3, 15, 14, 30, 0, DateTimeKind.Utc));

    [Fact]
    public async Task PullEventsAsync_FiltersByWindow()
    {
        var connector = BuildConnector();

        var result = await connector.PullEventsAsync(SeededWindow, services: null);

        Assert.Equal(2, result.Count);
        Assert.DoesNotContain(result, e => e.Message == "Outside window.");
    }

    [Fact]
    public async Task PullEventsAsync_FiltersByServices()
    {
        var connector = BuildConnector();

        var result = await connector.PullEventsAsync(SeededWindow, services: ["payment-api"]);

        Assert.Single(result);
        Assert.Equal("payment-api", result[0].Service);
    }

    [Fact]
    public async Task PullEventsAsync_SourceOverride_ReadsFromOverriddenCollection()
    {
        var connector = BuildConnector(defaultCollection: "some-other-collection-not-seeded");

        var result = await connector.PullEventsAsync(SeededWindow, services: null, sourceOverride: _collectionName);

        Assert.Equal(2, result.Count);
    }

    [Fact]
    public async Task PullEventsAsync_UnreachableHost_ThrowsConnectorUnavailableException()
    {
        const string unreachableConnectionString =
            "mongodb://10.255.255.1:27017/?serverSelectionTimeoutMS=1000&connectTimeoutMS=1000";
        var connector = new MongoDbEventSourceConnector(
            new MongoClient(unreachableConnectionString).GetDatabase(DatabaseName),
            Options.Create(new MongoConnectorSettings
            {
                ConnectionString = unreachableConnectionString,
                DatabaseName = DatabaseName,
                DefaultCollection = _collectionName,
                TimeoutSeconds = 5
            }),
            new IdentityEventMapper());

        await Assert.ThrowsAsync<ConnectorUnavailableException>(
            () => connector.PullEventsAsync(SeededWindow, services: null));
    }

    [Fact]
    public async Task PullEventsAsync_TimeoutElapsed_ThrowsConnectorTimeoutException()
    {
        // A near-zero connector timeout reliably fires before a local query can complete.
        var connector = BuildConnector(timeoutSeconds: 0);

        await Assert.ThrowsAsync<ConnectorTimeoutException>(
            () => connector.PullEventsAsync(SeededWindow, services: null));
    }

    [Fact]
    public async Task PullEventsAsync_CallerCancels_PropagatesOperationCanceledExceptionUnchanged()
    {
        var connector = BuildConnector(timeoutSeconds: 30); // generous — only caller cancellation should fire
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => connector.PullEventsAsync(SeededWindow, services: null, cancellationToken: cts.Token));
    }

    [Fact]
    public async Task PullEventsAsync_ServicesFilterMixedCase_MatchesLowercaseStoredValue()
    {
        var connector = BuildConnector();

        var result = await connector.PullEventsAsync(SeededWindow, services: ["Payment-API"]);

        Assert.Single(result);
        Assert.Equal("payment-api", result[0].Service);
    }
}
