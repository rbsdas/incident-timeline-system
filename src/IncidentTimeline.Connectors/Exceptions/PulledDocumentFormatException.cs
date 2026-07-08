namespace IncidentTimeline.Connectors.Exceptions;

/// <summary>
/// Maps to HTTP 400 — a pulled document failed field-level validation during mapping
/// (e.g. a missing or unrecognized <c>timestamp</c> field). Deliberately a sibling of
/// <see cref="ConnectorException"/>, not a subclass — this is a data-validation failure,
/// not connector I/O, and folding it into the hierarchy would risk a future catch-all
/// handler returning 502 for what should be a 400 (same reasoning as
/// <see cref="UnknownConnectorTypeException"/>).
/// </summary>
public sealed class PulledDocumentFormatException(string message) : Exception(message);
