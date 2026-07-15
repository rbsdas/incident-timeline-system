using IncidentTimeline.Core.Configuration;
using IncidentTimeline.Core.Models;
using Microsoft.Extensions.Options;
using MongoDB.Driver;

namespace IncidentTimeline.Reconstruction.Repositories;

public class MongoIncidentRepository(IMongoDatabase database, IOptions<MongoDbSettings> settings) : IIncidentRepository
{
    private IMongoCollection<Incident> Collection =>
        database.GetCollection<Incident>(settings.Value.IncidentsCollection);

    public async Task UpsertAsync(Incident incident, CancellationToken cancellationToken = default)
    {
        var filter = Builders<Incident>.Filter.Eq(i => i.IncidentId, incident.IncidentId);
        await Collection.ReplaceOneAsync(filter, incident, new ReplaceOptions { IsUpsert = true }, cancellationToken);
    }

    public async Task<Incident?> GetByIncidentIdAsync(string incidentId, CancellationToken cancellationToken = default)
    {
        return await Collection
            .Find(Builders<Incident>.Filter.Eq(i => i.IncidentId, incidentId))
            .FirstOrDefaultAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<Incident>> GetAllAsync(CancellationToken cancellationToken = default)
    {
        return await Collection
            .Find(FilterDefinition<Incident>.Empty)
            .SortByDescending(i => i.UpdatedAt)
            .ToListAsync(cancellationToken);
    }

    public async Task<bool> DeleteAsync(string incidentId, CancellationToken cancellationToken = default)
    {
        var filter = Builders<Incident>.Filter.Eq(i => i.IncidentId, incidentId);
        var result = await Collection.DeleteOneAsync(filter, cancellationToken);
        return result.DeletedCount > 0;
    }
}