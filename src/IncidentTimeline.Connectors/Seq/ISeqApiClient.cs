namespace IncidentTimeline.Connectors.Seq;

/// <summary>
/// Thin seam over Seq's Events API HTTP call, isolated so <see cref="SeqEventSourceConnector"/>
/// can be unit tested without a real network call. See CLAUDE.md's Testing Rules for the
/// convention (same template as IAnthropicMessagesClient).
/// </summary>
public interface ISeqApiClient
{
    /// <summary>
    /// Queries Seq's <c>/api/events</c> endpoint for the given UTC window and returns the raw
    /// JSON response body (a JSON array of event objects). Throws on any HTTP/network failure —
    /// the caller maps that to the ConnectorException hierarchy.
    /// </summary>
    Task<string> QueryEventsAsync(DateTime fromUtc, DateTime toUtc, CancellationToken cancellationToken);
}
