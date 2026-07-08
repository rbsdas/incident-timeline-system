namespace IncidentTimeline.Connectors.Exceptions;

public abstract class ConnectorException(string message, Exception? inner = null)
    : Exception(message, inner);
