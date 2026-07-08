using IncidentTimeline.Connectors.Exceptions;
using IncidentTimeline.Connectors.Mapping;
using IncidentTimeline.Connectors.Models;
using IncidentTimeline.Connectors.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using MongoDB.Bson;
using MongoDB.Driver;

namespace IncidentTimeline.Connectors.MongoDb;

/// <summary>
/// First IEventSourceConnector implementation. Reads from a second, otherwise-unused Mongo
/// collection (assumed to store the "timestamp" field as a native BSON date) — an architecture
/// proof for the pull-connector abstraction, not a real external integration. See the MVP plan
/// for why this differs from the file connector's real-world ICP fit.
/// </summary>
public class MongoDbEventSourceConnector : IEventSourceConnector
{
    private readonly IMongoDatabase _database;
    private readonly MongoConnectorSettings _settings;
    private readonly IConnectorEventMapper _mapper;

    public MongoDbEventSourceConnector(
        [FromKeyedServices("connector-source")] IMongoDatabase database,
        IOptions<MongoConnectorSettings> settings,
        IConnectorEventMapper mapper)
    {
        _database = database;
        _settings = settings.Value;
        _mapper = mapper;
    }

    public async Task<IReadOnlyList<PulledEvent>> PullEventsAsync(
        TimeWindow window,
        string[]? services,
        string? sourceOverride = null,
        CancellationToken cancellationToken = default)
    {
        var collectionName = string.IsNullOrWhiteSpace(sourceOverride) ? _settings.DefaultCollection : sourceOverride;
        var collection = _database.GetCollection<BsonDocument>(collectionName);

        var filter = Builders<BsonDocument>.Filter.Gte("timestamp", window.Start)
            & Builders<BsonDocument>.Filter.Lte("timestamp", window.End);

        if (services is { Length: > 0 })
            filter &= Builders<BsonDocument>.Filter.In("service", services.Select(s => s.ToLowerInvariant()));

        using var timeoutCts = new CancellationTokenSource(TimeSpan.FromSeconds(_settings.TimeoutSeconds));
        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeoutCts.Token);

        try
        {
            var documents = await collection.Find(filter).ToListAsync(linkedCts.Token);
            return documents.Select(_mapper.Map).ToList();
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new ConnectorTimeoutException(
                $"Pulling events from MongoDB collection '{collectionName}' timed out after {_settings.TimeoutSeconds}s.");
        }
        catch (TimeoutException ex)
        {
            // The driver's own server-selection timeout (couldn't find any suitable server) —
            // distinct from our own per-call timeout above, which is caller-configured.
            throw new ConnectorUnavailableException(
                $"Could not select a MongoDB server for collection '{collectionName}'.", ex);
        }
        catch (MongoConnectionException ex)
        {
            throw new ConnectorUnavailableException(
                $"Could not reach MongoDB source at collection '{collectionName}'.", ex);
        }
    }
}
