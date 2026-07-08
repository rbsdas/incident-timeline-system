using IncidentTimeline.Reconstruction.Dtos;

namespace IncidentTimeline.Reconstruction.Services;

public interface IPullReconstructionService
{
    /// <summary>
    /// Pulls events from the requested connector, writes them through the normal ingestion
    /// pipeline (dedup included), then reconstructs identically to
    /// <see cref="IReconstructionService.ReconstructAsync"/>.
    /// </summary>
    Task<ReconstructResponse> ReconstructFromConnectorAsync(
        PullReconstructRequest request, CancellationToken cancellationToken = default);
}
