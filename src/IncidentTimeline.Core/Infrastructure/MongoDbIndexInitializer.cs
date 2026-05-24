using IncidentTimeline.Core.Configuration;
using IncidentTimeline.Core.Models;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using MongoDB.Driver;

namespace IncidentTimeline.Core.Infrastructure;

public class MongoDbIndexInitializer(IMongoDatabase database, IOptions<MongoDbSettings> settings, ILogger<MongoDbIndexInitializer> logger)
{
    public async Task InitializeAsync()
    {
        await EnsureEventIndexesAsync();
        await EnsureIncidentIndexesAsync();
    }

    private async Task EnsureEventIndexesAsync()
    {
        var collection = database.GetCollection<IncidentEvent>(settings.Value.EventsCollection);

        // Reconstruction window queries
        var windowIndex = new CreateIndexModel<IncidentEvent>(
            Builders<IncidentEvent>.IndexKeys
                .Ascending(e => e.Timestamp)
                .Ascending(e => e.Service));

        // Deduplication — unique compound index
        var dedupIndex = new CreateIndexModel<IncidentEvent>(
            Builders<IncidentEvent>.IndexKeys
                .Ascending(e => e.Timestamp)
                .Ascending(e => e.Source)
                .Ascending(e => e.Service)
                .Ascending(e => e.Message),
            new CreateIndexOptions { Unique = true });

        await collection.Indexes.CreateManyAsync([windowIndex, dedupIndex]);
        logger.LogInformation("Event collection indexes ensured.");
    }

    private async Task EnsureIncidentIndexesAsync()
    {
        var collection = database.GetCollection<Incident>(settings.Value.IncidentsCollection);

        var incidentIdIndex = new CreateIndexModel<Incident>(
            Builders<Incident>.IndexKeys.Ascending(i => i.IncidentId),
            new CreateIndexOptions { Unique = true });

        await collection.Indexes.CreateManyAsync([incidentIdIndex]);
        logger.LogInformation("Incident collection indexes ensured.");
    }
}
