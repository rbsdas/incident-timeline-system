using IncidentTimeline.Core.Models;

namespace IncidentTimeline.Reconstruction.Repositories;

public interface IIncidentRepository
{
    Task UpsertAsync(Incident incident, CancellationToken cancellationToken = default);
    Task<Incident?> GetByIncidentIdAsync(string incidentId, CancellationToken cancellationToken = default);

    /// <summary>Every stored incident, sorted by UpdatedAt descending. No pagination
    /// at MVP. Empty list, never null, when the collection is empty.</summary>
    Task<IReadOnlyList<Incident>> GetAllAsync(CancellationToken cancellationToken = default);

    /// <summary>Hard-deletes the incident document. Returns true when a document was
    /// actually removed, false when incidentId did not match any document.</summary>
    Task<bool> DeleteAsync(string incidentId, CancellationToken cancellationToken = default);
}