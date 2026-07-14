using System.Text.Json;
using Anthropic.Exceptions;
using IncidentTimeline.Core.Models;
using IncidentTimeline.Sanitization.Configuration;
using IncidentTimeline.Sanitization.Models;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace IncidentTimeline.Sanitization.Services;

/// <summary>
/// Confident-mode-only IIncidentAIService implementation backed by the
/// Anthropic API. Never throws — any failure (timeout, API error, malformed
/// structured output) is mapped to AIMode.Unavailable. Humble-mode
/// generation is out of scope here; the dual-mode gate that decides whether
/// to call this service at all is a separate feature.
/// </summary>
public sealed class AnthropicIncidentAIService(
    IAnthropicMessagesClient client,
    IOptions<AnthropicSettings> settings,
    ILogger<AnthropicIncidentAIService> logger) : IIncidentAIService
{
    private const string SystemPrompt = """
        You are an incident-analysis assistant for an engineering incident timeline system.
        You are given a chronologically ordered, sanitized timeline of logs and deployment
        events for a single incident window. Identify the most likely root cause(s) of the
        incident and produce a concise summary.

        Frame root cause hypotheses as ranked suggestions, not conclusions — an engineer will
        review them. Cite the specific triggering event for each hypothesis. Do not invent
        events, services, or timestamps that are not present in the supplied timeline. You may
        also be given summaries of similar past incidents as reference context — treat these as
        supplementary background only, never as confirmed causes; every hypothesis must still be
        grounded solely in the current timeline's own events.
        """;

    private const string ConfidentModeSchema = """
        {
          "type": "object",
          "properties": {
            "summary": { "type": "string" },
            "rootCauseHypotheses": {
              "type": "array",
              "items": {
                "type": "object",
                "properties": {
                  "rank": { "type": "integer" },
                  "confidence": { "type": "string", "enum": ["high", "medium", "low"] },
                  "description": { "type": "string" },
                  "triggerEvent": {
                    "type": "object",
                    "properties": {
                      "eventId": { "type": "string" },
                      "timestamp": { "type": "string", "format": "date-time" },
                      "service": { "type": "string" },
                      "type": { "type": "string" }
                    },
                    "required": ["eventId", "timestamp", "service", "type"],
                    "additionalProperties": false
                  }
                },
                "required": ["rank", "confidence", "description", "triggerEvent"],
                "additionalProperties": false
              }
            }
          },
          "required": ["summary", "rootCauseHypotheses"],
          "additionalProperties": false
        }
        """;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    public async Task<AIResult> AnalyzeAsync(
        SanitizedTimeline timeline,
        IEnumerable<ReferenceIncident>? context,
        CancellationToken cancellationToken = default)
    {
        var config = settings.Value;
        var referenceIncidents = context as IReadOnlyList<ReferenceIncident> ?? context?.ToList() ?? [];
        var echoedReferenceIncidents = referenceIncidents.Count > 0 ? referenceIncidents.ToList() : null;

        try
        {
            var (events, truncatedCount) = ApplyEventCap(timeline.Events, config.MaxEventsForAnalysis);
            var userPrompt = BuildUserPrompt(timeline, events, config.MaxDetailCharsForAnalysis, referenceIncidents);

            var json = await client.CreateStructuredJsonAsync(
                SystemPrompt,
                userPrompt,
                ConfidentModeSchema,
                config.Model,
                config.MaxOutputTokens,
                TimeSpan.FromSeconds(config.TimeoutSeconds),
                cancellationToken);

            var parsed = JsonSerializer.Deserialize<ConfidentModeResponse>(json, JsonOptions)
                ?? throw new JsonException("Anthropic returned null/empty structured output.");

            var knownEventIds = events.Select(e => e.Id).Where(id => id != null).ToHashSet();
            if (parsed.RootCauseHypotheses.Any(h => !knownEventIds.Contains(h.TriggerEvent.EventId)))
            {
                logger.LogWarning(
                    "[AnthropicIncidentAIService] AI response referenced an eventId not present in the source timeline for incident {IncidentId}",
                    timeline.IncidentId);
                return new AIResult
                {
                    Mode = AIMode.Unavailable,
                    Reason = "AI response referenced an event not present in the source timeline.",
                    ReferenceIncidents = echoedReferenceIncidents
                };
            }

            return new AIResult
            {
                Mode = AIMode.Confident,
                Summary = parsed.Summary,
                RootCauseHypotheses = parsed.RootCauseHypotheses
                    .Select(h => new RootCauseHypothesis
                    {
                        Rank = h.Rank,
                        Confidence = h.Confidence,
                        Description = h.Description,
                        TriggerEvent = new TriggerEventRef
                        {
                            EventId = h.TriggerEvent.EventId,
                            Timestamp = h.TriggerEvent.Timestamp,
                            Service = h.TriggerEvent.Service,
                            Type = h.TriggerEvent.Type
                        }
                    })
                    .ToList(),
                TruncatedEventCount = truncatedCount > 0 ? truncatedCount : null,
                ReferenceIncidents = echoedReferenceIncidents
            };
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            // Our own timeout CTS fired, not the caller's token — treat as an unavailable-mode failure.
            logger.LogWarning("[AnthropicIncidentAIService] AI analysis timed out for incident {IncidentId}", timeline.IncidentId);
            return new AIResult { Mode = AIMode.Unavailable, Reason = "Request to the AI provider timed out.", ReferenceIncidents = echoedReferenceIncidents };
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "[AnthropicIncidentAIService] AI analysis unavailable for incident {IncidentId}", timeline.IncidentId);
            return new AIResult { Mode = AIMode.Unavailable, Reason = DescribeFailure(ex), ReferenceIncidents = echoedReferenceIncidents };
        }
    }

    private static (List<TimelineEventEntry> Events, int TruncatedCount) ApplyEventCap(
        List<TimelineEventEntry> events, int maxEventsForAnalysis)
    {
        if (events.Count <= maxEventsForAnalysis)
            return (events, 0);

        var prioritized = events
            .OrderByDescending(e => e.Anomaly == true)
            .ThenBy(e => e.Timestamp)
            .Take(maxEventsForAnalysis)
            .OrderBy(e => e.Timestamp)
            .ToList();

        return (prioritized, events.Count - prioritized.Count);
    }

    private static string BuildUserPrompt(
        SanitizedTimeline timeline, List<TimelineEventEntry> events, int maxDetailChars,
        IReadOnlyList<ReferenceIncident> referenceIncidents)
    {
        var eventLines = events.Select(e =>
            $"- eventId={e.Id} [{e.Timestamp:O}] source={e.Source} service={e.Service} type={e.Type} anomaly={e.Anomaly} message=\"{e.Message}\"" +
            (e.Detail is not null ? $" detail=\"{TruncateDetail(e.Detail, maxDetailChars)}\"" : ""));

        var basePrompt = $"""
            Incident window: {timeline.WindowStart:O} to {timeline.WindowEnd:O}
            Services involved: {string.Join(", ", timeline.Services)}

            Timeline events (chronological):
            {string.Join('\n', eventLines)}
            """;

        if (referenceIncidents.Count == 0)
            return basePrompt;

        var referenceLines = referenceIncidents.Select(r => $"- {r.IncidentId}: {r.Summary}");
        return basePrompt +
            "\n\nSimilar past incidents (for reference only, do not treat as ground truth):\n" +
            string.Join('\n', referenceLines);
    }

    private static string TruncateDetail(string detail, int maxChars) =>
        detail.Length > maxChars ? detail[..maxChars] + "…[truncated]" : detail;

    // Curated, caller-safe messages only — full exception detail (including any request ID or
    // nested response body) stays in the logger.LogWarning call site, never in this return value.
    private static string DescribeFailure(Exception ex) => ex switch
    {
        AnthropicRateLimitException => "AI provider rate limit exceeded.",
        AnthropicUnauthorizedException => "AI provider authentication failed.",
        AnthropicApiException apiEx => $"AI provider request failed (HTTP {(int)apiEx.StatusCode}).",
        JsonException => "AI provider returned an unexpectedly-shaped response.",
        _ => "AI provider request failed unexpectedly."
    };

    private sealed class ConfidentModeResponse
    {
        public string Summary { get; set; } = string.Empty;
        public List<RootCauseHypothesisResponse> RootCauseHypotheses { get; set; } = [];
    }

    private sealed class RootCauseHypothesisResponse
    {
        public int Rank { get; set; }
        public string Confidence { get; set; } = string.Empty;
        public string Description { get; set; } = string.Empty;
        public TriggerEventRefResponse TriggerEvent { get; set; } = new();
    }

    private sealed class TriggerEventRefResponse
    {
        public string? EventId { get; set; }
        public DateTime Timestamp { get; set; }
        public string Service { get; set; } = string.Empty;
        public string Type { get; set; } = string.Empty;
    }
}
