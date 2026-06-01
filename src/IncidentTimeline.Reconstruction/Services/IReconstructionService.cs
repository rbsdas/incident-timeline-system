using IncidentTimeline.Reconstruction.Dtos;

namespace IncidentTimeline.Reconstruction.Services;

public interface IReconstructionService
{
    Task<ReconstructResponse> ReconstructAsync(ReconstructRequest request, CancellationToken cancellationToken = default);

    /// <summary>
    /// Returns null when the incident is not found.
    /// </summary>
    Task<ReconstructResponse?> GetIncidentAsync(string incidentId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Returns null when the incident is not found.
    /// </summary>
    Task<IncidentEventsResult?> GetEventsForIncidentAsync(
        string incidentId,
        string? typeFilter,
        bool? anomalyFilter,
        CancellationToken cancellationToken = default);
}