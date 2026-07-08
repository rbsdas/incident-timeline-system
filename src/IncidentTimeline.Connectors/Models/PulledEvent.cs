namespace IncidentTimeline.Connectors.Models;

public class PulledEvent
{
    public string Timestamp { get; set; } = string.Empty;
    public string Source { get; set; } = string.Empty;
    public string Service { get; set; } = string.Empty;
    public string Type { get; set; } = string.Empty;
    public string Message { get; set; } = string.Empty;
    public bool? Anomaly { get; set; }
}
