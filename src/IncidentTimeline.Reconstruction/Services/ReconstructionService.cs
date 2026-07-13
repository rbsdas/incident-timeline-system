using System.Globalization;
using IncidentTimeline.Core.Models;
using IncidentTimeline.Reconstruction.Dtos;
using IncidentTimeline.Reconstruction.Repositories;
using IncidentTimeline.Sanitization.Models;
using IncidentTimeline.Sanitization.Services;
using MongoDB.Bson;

namespace IncidentTimeline.Reconstruction.Services;

public class ReconstructionService(
    IEventQueryRepository eventQueryRepository,
    IIncidentRepository incidentRepository,
    ISanitizationService sanitizationService,
    IIncidentAIService aiService) : IReconstructionService
{
    public async Task<ReconstructResponse?> ReconstructAsync(
        ReconstructRequest request,
        CancellationToken cancellationToken = default)
    {
        var isNew = string.IsNullOrWhiteSpace(request.IncidentId);

        // Load existing up front — a caller-supplied incidentId that doesn't exist is a 404,
        // never an implicit "create under this ID" (that would let a caller mint an incident
        // record under an arbitrary string of their choosing).
        Incident? existing = null;
        if (!isNew)
        {
            existing = await incidentRepository.GetByIncidentIdAsync(request.IncidentId!, cancellationToken);
            if (existing is null)
                return null;
        }

        var from = ParseUtc(request.Window.Start);
        var to = ParseUtc(request.Window.End);
        var services = request.Services is { Count: > 0 } ? request.Services.AsReadOnly() : null;

        var events = await eventQueryRepository.GetByWindowAsync(from, to, services, cancellationToken);

        var reconstructed = new ReconstructedTimeline
        {
            IncidentId = string.IsNullOrWhiteSpace(request.IncidentId) ? "(pending)" : request.IncidentId,
            WindowStart = from,
            WindowEnd = to,
            Services = services?.ToList() ?? [],
            Events = events.Select(ToSanitizableEvent).ToList()
        };

        // Sanitize before any AI analysis — the type boundary ensures unsanitized data never reaches the LLM.
        var sanitized = sanitizationService.Sanitize(reconstructed);
        // Unconditional confident-mode attempt on every reconstruct — Feature 11's dual-mode
        // gate will later decide whether to call this at all. Never throws; failures surface
        // as AIResult.Mode == Unavailable.
        var aiResult = await aiService.AnalyzeAsync(sanitized, cancellationToken);

        var eventCount = events.Count;
        var anomalyCount = events.Count(e => e.Anomaly == true);

        var now = DateTime.UtcNow;
        var incidentId = isNew ? Guid.NewGuid().ToString("N") : request.IncidentId!;

        var incident = new Incident
        {
            Id = existing?.Id ?? ObjectId.GenerateNewId().ToString(),
            IncidentId = incidentId,
            Window = new IncidentWindow { From = from, To = to },
            Services = services?.ToList() ?? [],
            EventCount = eventCount,
            AnomalyCount = anomalyCount,
            DiscoveredBy = request.DiscoveredBy,
            Severity = request.Severity,
            Notes = request.Notes,
            CreatedAt = existing?.CreatedAt ?? now,
            UpdatedAt = now,
            Ai = aiResult
        };

        await incidentRepository.UpsertAsync(incident, cancellationToken);

        return new ReconstructResponse
        {
            IncidentId = incidentId,
            Window = new ReconstructWindowDto
            {
                Start = from.ToString("O"),
                End = to.ToString("O")
            },
            Services = incident.Services,
            EventCount = eventCount,
            AnomalyCount = anomalyCount,
            DiscoveredBy = request.DiscoveredBy,
            Severity = request.Severity,
            Notes = request.Notes,
            CreatedAt = incident.CreatedAt,
            UpdatedAt = incident.UpdatedAt,
            Ai = incident.Ai,
            Timeline = events.Select(ToTimelineItem).ToList()
        };
    }

    public async Task<ReconstructResponse?> GetIncidentAsync(
        string incidentId,
        CancellationToken cancellationToken = default)
    {
        var incident = await incidentRepository.GetByIncidentIdAsync(incidentId, cancellationToken);
        if (incident is null) return null;

        var services = incident.Services.Count > 0 ? (IReadOnlyList<string>)incident.Services : null;
        var events = await eventQueryRepository.GetByWindowAsync(
            incident.Window.From,
            incident.Window.To,
            services,
            cancellationToken);

        return new ReconstructResponse
        {
            IncidentId = incident.IncidentId,
            Window = new ReconstructWindowDto
            {
                Start = incident.Window.From.ToString("O"),
                End = incident.Window.To.ToString("O")
            },
            Services = incident.Services,
            EventCount = events.Count,
            AnomalyCount = events.Count(e => e.Anomaly == true),
            DiscoveredBy = incident.DiscoveredBy,
            Severity = incident.Severity,
            Notes = incident.Notes,
            CreatedAt = incident.CreatedAt,
            UpdatedAt = incident.UpdatedAt,
            Ai = incident.Ai,
            Timeline = events.Select(ToTimelineItem).ToList()
        };
    }

    public async Task<IncidentEventsResult?> GetEventsForIncidentAsync(
        string incidentId,
        string? typeFilter,
        bool? anomalyFilter,
        CancellationToken cancellationToken = default)
    {
        var incident = await incidentRepository.GetByIncidentIdAsync(incidentId, cancellationToken);
        if (incident is null) return null;

        var services = incident.Services.Count > 0 ? (IReadOnlyList<string>)incident.Services : null;
        var events = await eventQueryRepository.GetByWindowAsync(
            incident.Window.From,
            incident.Window.To,
            services,
            cancellationToken);

        var filtered = events.AsEnumerable();
        if (typeFilter is not null)
            filtered = filtered.Where(e => e.Type == typeFilter.ToLowerInvariant());
        if (anomalyFilter.HasValue)
            filtered = filtered.Where(e => e.Anomaly == anomalyFilter.Value);

        var result = filtered.ToList();
        return new IncidentEventsResult
        {
            Events = result.Select(ToTimelineItem).ToList(),
            Total = result.Count
        };
    }

    private static DateTime ParseUtc(string value)
    {
        var dt = DateTime.Parse(value, null, DateTimeStyles.RoundtripKind);
        return dt.Kind == DateTimeKind.Utc ? dt : dt.ToUniversalTime();
    }

    private static EventTimelineItem ToTimelineItem(IncidentEvent e) => new()
    {
        Id = e.Id,
        Timestamp = e.Timestamp,
        Source = e.Source,
        Service = e.Service,
        Type = e.Type,
        Message = e.Message,
        Anomaly = e.Anomaly
    };

    private static TimelineEventEntry ToSanitizableEvent(IncidentEvent e) => new()
    {
        Id = e.Id,
        Timestamp = e.Timestamp,
        Source = e.Source,
        Service = e.Service,
        Type = e.Type,
        Message = e.Message,
        Detail = e.Detail,
        Anomaly = e.Anomaly
    };
}
