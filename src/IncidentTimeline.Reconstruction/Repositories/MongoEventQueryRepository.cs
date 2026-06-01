using IncidentTimeline.Core.Configuration;
using IncidentTimeline.Core.Models;
using Microsoft.Extensions.Options;
using MongoDB.Driver;

namespace IncidentTimeline.Reconstruction.Repositories;

public class MongoEventQueryRepository(IMongoDatabase database, IOptions<MongoDbSettings> settings) : IEventQueryRepository
{
    private IMongoCollection<IncidentEvent> Collection =>
        database.GetCollection<IncidentEvent>(settings.Value.EventsCollection);

    public async Task<IReadOnlyList<IncidentEvent>> GetByWindowAsync(
        DateTime from,
        DateTime to,
        IReadOnlyList<string>? services,
        CancellationToken cancellationToken = default)
    {
        var builder = Builders<IncidentEvent>.Filter;
        var filter = builder.Gte(e => e.Timestamp, from) & builder.Lte(e => e.Timestamp, to);

        if (services is { Count: > 0 })
            filter &= builder.In(e => e.Service, services);

        return await Collection
            .Find(filter)
            .Sort(Builders<IncidentEvent>.Sort.Ascending(e => e.Timestamp))
            .ToListAsync(cancellationToken);
    }
}