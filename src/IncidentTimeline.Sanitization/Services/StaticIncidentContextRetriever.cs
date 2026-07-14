using IncidentTimeline.Core.Models;
using IncidentTimeline.Sanitization.Configuration;
using IncidentTimeline.Sanitization.Models;
using Microsoft.Extensions.Options;

namespace IncidentTimeline.Sanitization.Services;

/// <summary>
/// MVP implementation of IIncidentContextRetriever — a small hand-curated corpus matched
/// heuristically by service/type overlap with the current timeline. No vector DB, no
/// embeddings; Scaling Phase 1 swaps in a Qdrant-backed VectorIncidentContextRetriever
/// via DI registration only, this call site never changes.
/// </summary>
public class StaticIncidentContextRetriever(IOptions<StaticContextRetrieverSettings> settings) : IIncidentContextRetriever
{
    private sealed record CuratedIncident(string IncidentId, string Summary, string[] Services, string[] EventTypes);

    private static readonly CuratedIncident[] Corpus =
    [
        new("INC-1001",
            "A payment-api deployment introduced a connection pool misconfiguration, causing a queue depth spike and cascading errors in order-processor; recovered within 12 minutes of rollback.",
            ["payment-api", "order-processor"], ["deploy_start", "error", "warn"]),
        new("INC-1002",
            "Database connection pool exhaustion in order-processor caused a gradual rise in error rates over 20 minutes with no preceding deployment; resolved by restarting the connection pool.",
            ["order-processor", "inventory-service"], ["error", "warn"]),
        new("INC-1003",
            "A cache invalidation storm in payment-api caused a stampede of requests to the origin database, spiking latency across api-gateway until cache warming completed.",
            ["payment-api", "api-gateway"], ["error", "warn", "info"]),
        new("INC-1004",
            "A configuration rollout to auth-service disabled token refresh validation, causing a spike in authentication failures until the rollout was reverted.",
            ["auth-service"], ["deploy_start", "deploy_complete", "error"]),
        new("INC-1005",
            "An upstream payment processor's API outage caused notification-service and payment-api to accumulate retry backlogs until the third-party provider recovered.",
            ["notification-service", "payment-api"], ["error", "warn"]),
        new("INC-1006",
            "A deployment to order-processor introduced a memory leak in the batch consumer, causing gradually increasing latency and eventual OOM restarts over several hours.",
            ["order-processor"], ["deploy_start", "warn", "error"])
    ];

    public Task<IEnumerable<ReferenceIncident>> GetRelevantContextAsync(
        SanitizedTimeline timeline, CancellationToken cancellationToken = default)
    {
        var timelineServices = timeline.Services.Select(s => s.ToLowerInvariant()).ToHashSet();
        var timelineTypes = timeline.Events.Select(e => e.Type.ToLowerInvariant()).ToHashSet();

        var matches = Corpus
            .Select(entry => (entry, score: Score(entry, timelineServices, timelineTypes)))
            .Where(m => m.score > 0)
            .OrderByDescending(m => m.score)
            .Take(settings.Value.MaxResults)
            .Select(m => new ReferenceIncident
            {
                IncidentId = m.entry.IncidentId,
                Summary = m.entry.Summary,
                Similarity = m.score
            })
            .ToList();

        return Task.FromResult<IEnumerable<ReferenceIncident>>(matches);
    }

    private static double Score(CuratedIncident entry, HashSet<string> timelineServices, HashSet<string> timelineTypes)
    {
        var serviceOverlap = entry.Services.Count(s => timelineServices.Contains(s.ToLowerInvariant()));
        var typeOverlap = entry.EventTypes.Count(t => timelineTypes.Contains(t.ToLowerInvariant()));
        return (double)(serviceOverlap + typeOverlap) / (entry.Services.Length + entry.EventTypes.Length);
    }
}
