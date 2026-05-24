using IncidentTimeline.Core.Models;

namespace IncidentTimeline.Ingestion.Repositories;

public interface IEventRepository
{
    Task<(int inserted, int duplicates)> BulkInsertAsync(
        IReadOnlyList<IncidentEvent> events,
        CancellationToken cancellationToken = default);
}
