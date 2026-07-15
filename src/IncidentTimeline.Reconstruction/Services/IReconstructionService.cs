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

    /// <summary>
    /// Lean incident summaries (no timeline, no full AI result), sorted by UpdatedAt
    /// descending. No pagination at MVP. Empty list, never null.
    /// </summary>
    Task<IReadOnlyList<IncidentSummaryDto>> ListIncidentsAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Metadata-only merge update — only Severity/Notes/DiscoveredBy are patchable;
    /// Window/Services remain reconstruct-only. A null/absent property in the request
    /// means "leave unchanged," not "clear the field" (same semantics as ReconstructAsync's
    /// update path). Returns null when incidentId is not found. Re-queries events for the
    /// response's timeline, consistent with GetIncidentAsync's "always reflects current
    /// state" contract. Never re-invokes the AI service.
    /// </summary>
    Task<ReconstructResponse?> PatchIncidentAsync(
        string incidentId, PatchIncidentRequest request, CancellationToken cancellationToken = default);

    /// <summary>
    /// Hard-deletes the incidents-collection document only — never touches the events
    /// collection. Returns false when incidentId is not found; true when deleted.
    /// </summary>
    Task<bool> DeleteIncidentAsync(string incidentId, CancellationToken cancellationToken = default);
}