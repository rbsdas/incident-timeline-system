namespace IncidentTimeline.Connectors.Exceptions;

/// <summary>Maps to HTTP 504 — the connector's own configured timeout elapsed mid-pull.</summary>
public sealed class ConnectorTimeoutException(string message, Exception? inner = null)
    : ConnectorException(message, inner);
