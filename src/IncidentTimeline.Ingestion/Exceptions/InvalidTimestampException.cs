namespace IncidentTimeline.Ingestion.Exceptions;

public class InvalidTimestampException(string value)
    : Exception($"Unparseable timestamp: '{value}'. Expected ISO 8601.");
