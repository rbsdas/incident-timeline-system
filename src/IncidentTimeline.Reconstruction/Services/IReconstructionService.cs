using IncidentTimeline.Reconstruction.Dtos;

namespace IncidentTimeline.Reconstruction.Services;

public interface IReconstructionService
{
    /// <summary>
    /// Returns null when <see cref="ReconstructRequest.IncidentId"/> is provided but does not
    /// match an existing incident. Never creates a new record under a caller-supplied ID.
    /// </summary>
    Task<ReconstructResponse?> ReconstructAsync(ReconstructRequest request, CancellationToken cancellationToken = default);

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