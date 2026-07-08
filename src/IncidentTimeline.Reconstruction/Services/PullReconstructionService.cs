using System.Globalization;
using IncidentTimeline.Connectors.Exceptions;
using IncidentTimeline.Connectors.Models;
using IncidentTimeline.Connectors.Services;
using IncidentTimeline.Ingestion.Dtos;
using IncidentTimeline.Ingestion.Services;
using IncidentTimeline.Reconstruction.Dtos;

namespace IncidentTimeline.Reconstruction.Services;

public class PullReconstructionService(
    IReconstructionService reconstructionService,
    IIngestionService ingestionService,
    IEventSourceConnectorResolver connectorResolver) : IPullReconstructionService
{
    public async Task<ReconstructResponse?> ReconstructFromConnectorAsync(
        PullReconstructRequest request,
        CancellationToken cancellationToken = default)
    {
        var connector = connectorResolver.Resolve(request.Connector.Type)
            ?? throw new UnknownConnectorTypeException(request.Connector.Type);

        var from = ParseUtc(request.Window.Start);
        var to = ParseUtc(request.Window.End);
        var servicesArray = request.Services is { Count: > 0 } ? request.Services.ToArray() : null;

        var pulledEvents = await connector.PullEventsAsync(
            new TimeWindow(from, to), servicesArray, request.Connector.Collection, cancellationToken);

        // Write-through the shared ingestion pipeline (dedup included) before reconstructing —
        // identical persistence treatment to pushed events. Counts are not surfaced here.
        var mapped = pulledEvents.Select(ToIngestEventDto).ToList();
        await ingestionService.IngestAsync(mapped, cancellationToken);

        var reconstructRequest = new ReconstructRequest
        {
            IncidentId = request.IncidentId,
            Window = request.Window,
            Services = request.Services,
            DiscoveredBy = request.DiscoveredBy,
            Severity = request.Severity,
            Notes = request.Notes
        };

        return await reconstructionService.ReconstructAsync(reconstructRequest, cancellationToken);
    }

    private static DateTime ParseUtc(string value)
    {
        var dt = DateTime.Parse(value, null, DateTimeStyles.RoundtripKind);
        return dt.Kind == DateTimeKind.Utc ? dt : dt.ToUniversalTime();
    }

    private static IngestEventDto ToIngestEventDto(PulledEvent e) => new()
    {
        Timestamp = e.Timestamp,
        Source = e.Source,
        Service = e.Service,
        Type = e.Type,
        Message = e.Message,
        Anomaly = e.Anomaly
    };
}
