using System.Globalization;
using IncidentTimeline.Core.Models;
using IncidentTimeline.Ingestion.Dtos;
using IncidentTimeline.Ingestion.Exceptions;
using IncidentTimeline.Ingestion.Repositories;

namespace IncidentTimeline.Ingestion.Services;

public class IngestionService(IEventRepository repository) : IIngestionService
{
    private static readonly HashSet<string> ValidSources =
        new(StringComparer.OrdinalIgnoreCase) { "logs", "deployment" };

    public async Task<IngestionResult> IngestAsync(
        IReadOnlyList<IngestEventDto> events,
        CancellationToken cancellationToken = default)
    {
        var mapped = events.Select(Map).ToList();
        var (inserted, duplicates) = await repository.BulkInsertAsync(mapped, cancellationToken);

        return new IngestionResult { Ingested = inserted, DuplicatesDropped = duplicates };
    }

    private static IncidentEvent Map(IngestEventDto dto)
    {
        if (!DateTime.TryParse(dto.Timestamp, null, DateTimeStyles.RoundtripKind, out var ts))
            throw new InvalidTimestampException(dto.Timestamp);

        if (!ValidSources.Contains(dto.Source))
            throw new InvalidSourceException(dto.Source);

        return new IncidentEvent
        {
            Timestamp = ts.ToUniversalTime(),
            Source = dto.Source.ToLowerInvariant(),
            Service = dto.Service,
            Type = dto.Type,
            Message = dto.Message,
            Anomaly = dto.Anomaly,
            IngestedAt = DateTime.UtcNow
        };
    }
}
