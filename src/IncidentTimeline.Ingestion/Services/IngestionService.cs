using System.Globalization;
using IncidentTimeline.Core.Models;
using IncidentTimeline.Core.Services;
using IncidentTimeline.Ingestion.Configuration;
using IncidentTimeline.Ingestion.Dtos;
using IncidentTimeline.Ingestion.Exceptions;
using IncidentTimeline.Ingestion.Repositories;
using Microsoft.Extensions.Options;

namespace IncidentTimeline.Ingestion.Services;

public class IngestionService(
    IEventRepository repository,
    INormalizationService normalizationService,
    IOptions<IngestionSettings> settings) : IIngestionService
{
    private static readonly HashSet<string> ValidSources =
        new(StringComparer.OrdinalIgnoreCase) { "logs", "deployment" };

    public async Task<IngestionResult> IngestAsync(
        IReadOnlyList<IngestEventDto> events,
        CancellationToken cancellationToken = default)
    {
        var maxItems = settings.Value.MaxItems;
        if (events.Count > maxItems)
            throw new MaxItemsExceededException(events.Count, maxItems);

        var mapped = events.Select(Map).ToList();
        var normalized = normalizationService.NormalizeAll(mapped);
        var (inserted, duplicates) = await repository.BulkInsertAsync(normalized, cancellationToken);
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
            Timestamp = ts,
            Source = dto.Source,
            Service = dto.Service,
            Type = dto.Type,
            Message = dto.Message,
            Anomaly = dto.Anomaly,
            IngestedAt = DateTime.UtcNow
        };
    }
}
