using IncidentTimeline.Core.Configuration;
using IncidentTimeline.Core.Models;
using Microsoft.Extensions.Options;
using MongoDB.Driver;

namespace IncidentTimeline.Ingestion.Repositories;

public class MongoEventRepository(IMongoDatabase database, IOptions<MongoDbSettings> settings) : IEventRepository
{
    private IMongoCollection<IncidentEvent> Collection =>
        database.GetCollection<IncidentEvent>(settings.Value.EventsCollection);

    public async Task<(int inserted, int duplicates)> BulkInsertAsync(
        IReadOnlyList<IncidentEvent> events,
        CancellationToken cancellationToken = default)
    {
        if (events.Count == 0) return (0, 0);

        try
        {
            await Collection.InsertManyAsync(events, new InsertManyOptions { IsOrdered = false }, cancellationToken);
            return (events.Count, 0);
        }
        catch (MongoBulkWriteException<IncidentEvent> ex)
        {
            int duplicates = ex.WriteErrors.Count(e => e.Code == 11000);
            return ((int)ex.Result.InsertedCount, duplicates);
        }
    }
}
