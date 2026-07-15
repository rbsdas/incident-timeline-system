using System.Globalization;
using IncidentTimeline.Core.Models;
using IncidentTimeline.Reconstruction.Configuration;
using IncidentTimeline.Reconstruction.Dtos;
using IncidentTimeline.Reconstruction.Repositories;
using IncidentTimeline.Sanitization.Models;
using IncidentTimeline.Sanitization.Services;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using MongoDB.Bson;

namespace IncidentTimeline.Reconstruction.Services;

public class ReconstructionService(
    IEventQueryRepository eventQueryRepository,
    IIncidentRepository incidentRepository,
    ISanitizationService sanitizationService,
    IIncidentContextRetriever contextRetriever,
    IIncidentAIService aiService,
    IOptions<ConfidentModeGateSettings> gateSettings,
    ILogger<ReconstructionService> logger) : IReconstructionService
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
        // Dual-mode gate (Feature 11): evaluated entirely in .NET, before any LLM
        // involvement. Only a gate-passing (confident-shaped) timeline reaches
        // AttemptConfidentAnalysisAsync — and therefore context retrieval and the real
        // Anthropic call — at all. A thin-signal timeline gets a humble-mode AIResult
        // built directly here instead. AttemptConfidentAnalysisAsync itself never
        // throws; failures on that path surface as AIResult.Mode == Unavailable.
        var gate = EvaluateConfidentModeGate(sanitized, gateSettings.Value);
        var aiResult = gate.Passed
            ? await AttemptConfidentAnalysisAsync(sanitized, cancellationToken)
            : BuildHumbleResult(sanitized, gate);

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
            DiscoveredBy = request.DiscoveredBy ?? existing?.DiscoveredBy,
            Severity = request.Severity ?? existing?.Severity,
            Notes = request.Notes ?? existing?.Notes,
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
            DiscoveredBy = incident.DiscoveredBy,
            Severity = incident.Severity,
            Notes = incident.Notes,
            CreatedAt = incident.CreatedAt,
            UpdatedAt = incident.UpdatedAt,
            Ai = incident.Ai,
            Timeline = events.Select(ToTimelineEventDto).ToList()
        };
    }

    // Wrapped by the dual-mode gate (Feature 11, ReconstructAsync above) — only called
    // when EvaluateConfidentModeGate passes, so a thin-signal incident that resolves to
    // humble mode never pays for context retrieval either (matters once Scaling Phase 1
    // swaps in a real vector-DB call). Context retrieval is bundled with the AI call in
    // this one private method specifically so the gate can wrap both together with a
    // single check (see dev_notes.md item X).
    private async Task<AIResult> AttemptConfidentAnalysisAsync(
        SanitizedTimeline sanitized, CancellationToken cancellationToken)
    {
        IEnumerable<ReferenceIncident> context;
        try
        {
            context = await contextRetriever.GetRelevantContextAsync(sanitized, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // IIncidentContextRetriever is documented as never-throws; this is a defensive
            // backstop for a future implementation (e.g. VectorIncidentContextRetriever's real
            // network call) that violates the contract — degrade rather than fail the reconstruct.
            logger.LogWarning(ex, "[ReconstructionService] Context retrieval failed for incident {IncidentId}; proceeding without reference context", sanitized.IncidentId);
            context = [];
        }
        return await aiService.AnalyzeAsync(sanitized, context, cancellationToken);
    }

    // Confident-mode thresholds (dev_notes.md's "Confident Mode Rules" table /
    // design_document.md §9). Evaluated entirely from the already-sanitized timeline —
    // the gate itself never involves the model. Any single failed condition routes to
    // humble mode; MissingSignal/Reason on the resulting AIResult enumerate every
    // failed condition, not just the first one.
    private sealed record FailedCondition(string ReasonPhrase, string MissingSignalPhrase);

    private sealed record GateEvaluation(bool Passed, List<FailedCondition> Failures);

    private static GateEvaluation EvaluateConfidentModeGate(
        SanitizedTimeline sanitized, ConfidentModeGateSettings settings)
    {
        var events = sanitized.Events;
        var deploymentCount = events.Count(e => e.Source == "deployment");
        var totalCount = events.Count;
        var sourceDiversity = events.Select(e => e.Source).Distinct().Count();
        // Correlation window = the full event span (latest - earliest timestamp) across
        // all events, not a filter on which events count toward the other thresholds.
        // An empty timeline always fails the count/deployment thresholds anyway, so 0.0
        // here is a safe placeholder that avoids Min/Max throwing on an empty sequence.
        var spanMinutes = events.Count == 0
            ? 0.0
            : (events.Max(e => e.Timestamp) - events.Min(e => e.Timestamp)).TotalMinutes;

        var failures = new List<FailedCondition>();
        if (deploymentCount < settings.MinDeploymentEvents)
            failures.Add(new FailedCondition(
                $"no deployment events (minimum {settings.MinDeploymentEvents})",
                "No deployment event in window"));
        if (totalCount < settings.MinEventCount)
            failures.Add(new FailedCondition(
                $"{totalCount} events (minimum {settings.MinEventCount})",
                $"fewer than the required {settings.MinEventCount} events"));
        if (sourceDiversity < settings.MinSourceDiversity)
            failures.Add(new FailedCondition(
                $"only {sourceDiversity} source(s) (minimum {settings.MinSourceDiversity})",
                $"fewer than the required {settings.MinSourceDiversity} sources"));
        if (spanMinutes > settings.CorrelationWindowMinutes)
            failures.Add(new FailedCondition(
                $"event span of {spanMinutes:F0} minutes (maximum {settings.CorrelationWindowMinutes})",
                $"event span exceeds the {settings.CorrelationWindowMinutes}-minute correlation window"));

        return new GateEvaluation(failures.Count == 0, failures);
    }

    // Constructed directly in .NET when the gate fails — never calls IIncidentAIService
    // or IIncidentContextRetriever. ReferenceIncidents/Summary/RootCauseHypotheses/
    // TruncatedEventCount are left unset: humble mode never retrieves context or
    // produces a hypothesis, by design (dev_notes.md item X).
    private static AIResult BuildHumbleResult(SanitizedTimeline sanitized, GateEvaluation gate)
    {
        var reasonBody = string.Join(", ", gate.Failures.Select(f => f.ReasonPhrase));
        var missingSignal = gate.Failures.Select(f => f.MissingSignalPhrase).ToList();
        missingSignal[0] = char.ToUpperInvariant(missingSignal[0][0]) + missingSignal[0][1..];

        return new AIResult
        {
            Mode = AIMode.Humble,
            Reason = $"Signal quality below the confident-mode threshold: {reasonBody}.",
            MissingSignal = string.Join("; ", missingSignal) + ".",
            MostAnomalousEvent = SelectMostAnomalousEvent(sanitized.Events)
        };
    }

    // Prefers the earliest anomaly-flagged event; falls back to the earliest error-typed
    // event when nothing is anomaly-flagged; null when neither exists. anomaly is only
    // reliably set in seed/test data at MVP (see CLAUDE.md), so the error-type fallback
    // gives humble mode something to point to even for non-seed data.
    private static TriggerEventRef? SelectMostAnomalousEvent(List<TimelineEventEntry> events)
    {
        var chosen = events.Where(e => e.Anomaly == true).OrderBy(e => e.Timestamp).FirstOrDefault()
                  ?? events.Where(e => e.Type == "error").OrderBy(e => e.Timestamp).FirstOrDefault();

        return chosen is null ? null : new TriggerEventRef
        {
            EventId = chosen.Id,
            Timestamp = chosen.Timestamp,
            Service = chosen.Service,
            Type = chosen.Type
        };
    }

    public async Task<ReconstructResponse?> GetIncidentAsync(
        string incidentId,
        CancellationToken cancellationToken = default)
    {
        var incident = await incidentRepository.GetByIncidentIdAsync(incidentId, cancellationToken);
        if (incident is null) return null;

        return await BuildResponseAsync(incident, cancellationToken);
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

        // Normalized once and reused for both the match and the echoed Filters.Type, so a
        // caller passing e.g. ?type=ERROR sees the same casing that was actually matched
        // against (event types are stored lowercase) rather than their raw input echoed back.
        var normalizedTypeFilter = typeFilter?.ToLowerInvariant();

        var filtered = events.AsEnumerable();
        if (normalizedTypeFilter is not null)
            filtered = filtered.Where(e => e.Type == normalizedTypeFilter);
        if (anomalyFilter.HasValue)
            filtered = filtered.Where(e => e.Anomaly == anomalyFilter.Value);

        var result = filtered.ToList();
        return new IncidentEventsResult
        {
            IncidentId = incidentId,
            Filters = new EventFiltersDto { Type = normalizedTypeFilter, Anomaly = anomalyFilter },
            EventCount = result.Count,
            Events = result.Select(ToEventDetail).ToList()
        };
    }

    public async Task<IReadOnlyList<IncidentSummaryDto>> ListIncidentsAsync(
        CancellationToken cancellationToken = default)
    {
        var incidents = await incidentRepository.GetAllAsync(cancellationToken);
        return incidents.Select(ToSummaryDto).ToList();
    }

    // Known, accepted MVP gap (see dev_notes.md item AE): this read-modify-write full-document
    // replace has no version/optimistic-concurrency check, and races with ReconstructAsync's
    // own read-modify-write on the same document. A concurrent PATCH and window-update
    // reconstruct on the same incidentId can silently drop whichever write lands second, with
    // no error to either caller. Left unfixed at MVP given the single-user/localhost-only
    // deployment scope.
    public async Task<ReconstructResponse?> PatchIncidentAsync(
        string incidentId, PatchIncidentRequest request, CancellationToken cancellationToken = default)
    {
        var existing = await incidentRepository.GetByIncidentIdAsync(incidentId, cancellationToken);
        if (existing is null) return null;

        existing.DiscoveredBy = request.DiscoveredBy ?? existing.DiscoveredBy;
        existing.Severity = request.Severity ?? existing.Severity;
        existing.Notes = request.Notes ?? existing.Notes;
        existing.UpdatedAt = DateTime.UtcNow;

        await incidentRepository.UpsertAsync(existing, cancellationToken);

        return await BuildResponseAsync(existing, cancellationToken);
    }

    public Task<bool> DeleteIncidentAsync(string incidentId, CancellationToken cancellationToken = default) =>
        incidentRepository.DeleteAsync(incidentId, cancellationToken);

    // Shared by GetIncidentAsync and PatchIncidentAsync — both return the same
    // ReconstructResponse shape re-assembled from the incident's current (stored) window,
    // re-querying events fresh rather than trusting any cached timeline. ReconstructAsync
    // does not use this: it already holds the events it fetched before the AI gate ran and
    // would otherwise pay for a duplicate query.
    private async Task<ReconstructResponse> BuildResponseAsync(Incident incident, CancellationToken cancellationToken)
    {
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
            Timeline = events.Select(ToTimelineEventDto).ToList()
        };
    }

    private static IncidentSummaryDto ToSummaryDto(Incident incident) => new()
    {
        IncidentId = incident.IncidentId,
        Window = new ReconstructWindowDto
        {
            Start = incident.Window.From.ToString("O"),
            End = incident.Window.To.ToString("O")
        },
        Services = incident.Services,
        EventCount = incident.EventCount,
        AnomalyCount = incident.AnomalyCount,
        Severity = incident.Severity,
        DiscoveredBy = incident.DiscoveredBy,
        CreatedAt = incident.CreatedAt,
        UpdatedAt = incident.UpdatedAt,
        AiMode = incident.Ai?.Mode
    };

    private static DateTime ParseUtc(string value)
    {
        var dt = DateTime.Parse(value, null, DateTimeStyles.RoundtripKind);
        return dt.Kind == DateTimeKind.Utc ? dt : dt.ToUniversalTime();
    }

    private static TimelineEventDto ToTimelineEventDto(IncidentEvent e) => new()
    {
        Timestamp = e.Timestamp,
        Source = e.Source,
        Service = e.Service,
        Type = e.Type,
        Message = e.Message,
        Anomaly = e.Anomaly
    };

    private static EventDetailDto ToEventDetail(IncidentEvent e) => new()
    {
        Id = e.Id,
        Timestamp = e.Timestamp,
        Source = e.Source,
        Service = e.Service,
        Type = e.Type,
        Message = e.Message,
        Anomaly = e.Anomaly,
        IngestedAt = e.IngestedAt,
        NormalizedAt = e.NormalizedAt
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
