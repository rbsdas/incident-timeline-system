using IncidentTimeline.Core.Models;

namespace IncidentTimeline.Reconstruction.Repositories;

public interface IIncidentRepository
{
    Task UpsertAsync(Incident incident, CancellationToken cancellationToken = default);
    Task<Incident?> GetByIncidentIdAsync(string incidentId, CancellationToken cancellationToken = default);
}