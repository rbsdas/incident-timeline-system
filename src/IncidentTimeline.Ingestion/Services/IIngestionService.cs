using IncidentTimeline.Ingestion.Dtos;

namespace IncidentTimeline.Ingestion.Services;

public interface IIngestionService
{
    Task<IngestionResult> IngestAsync(
        IReadOnlyList<IngestEventDto> events,
        CancellationToken cancellationToken = default);
}
