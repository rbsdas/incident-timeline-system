namespace IncidentTimeline.Sanitization.Models;

public class TimelineEventEntry
{
    public string? Id { get; init; }
    public DateTime Timestamp { get; init; }
    public string Source { get; init; } = "";
    public string Service { get; init; } = "";
    public string Type { get; init; } = "";
    public string Message { get; init; } = "";
    public string? Detail { get; init; }
    public bool? Anomaly { get; init; }
}
