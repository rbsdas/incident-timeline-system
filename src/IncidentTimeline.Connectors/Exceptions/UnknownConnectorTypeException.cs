namespace IncidentTimeline.Connectors.Exceptions;

/// <summary>Maps to HTTP 400 — the requested connector.type has no registered implementation.</summary>
public sealed class UnknownConnectorTypeException(string connectorType)
    : Exception($"Unknown connector type '{connectorType}'.");
