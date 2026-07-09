using IncidentTimeline.Connectors.Models;

namespace IncidentTimeline.Connectors.Services;

public interface IEventSourceConnector
{
    /// <summary>
    /// Pulls events for the given window from the configured source.
    /// </summary>
    /// <param name="sourceOverride">
    /// Optional per-request override of the source location — a collection name for MongoDB,
    /// a path/pattern for future file-based connectors. Defaults to the connector's configured
    /// default when omitted.
    /// </param>
    Task<IReadOnlyList<PulledEvent>> PullEventsAsync(
        TimeWindow window,
        string[]? services,
        string? sourceOverride = null,
        CancellationToken cancellationToken = default);
}
