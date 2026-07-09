namespace IncidentTimeline.Connectors.Exceptions;

/// <summary>Maps to HTTP 502 — the connector's source could not be reached.</summary>
public sealed class ConnectorUnavailableException(string message, Exception? inner = null)
    : ConnectorException(message, inner);
