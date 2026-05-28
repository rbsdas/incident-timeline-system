namespace IncidentTimeline.Ingestion.Exceptions;

public class InvalidSourceException(string value)
    : Exception($"Unknown source: '{value}'. Accepted values: logs, deployment.");
