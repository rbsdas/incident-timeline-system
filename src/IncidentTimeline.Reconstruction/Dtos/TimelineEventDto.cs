namespace IncidentTimeline.Reconstruction.Dtos;

public class TimelineEventDto
{
    public DateTime Timestamp { get; set; }
    public string Source { get; set; } = string.Empty;
    public string Service { get; set; } = string.Empty;
    public string Type { get; set; } = string.Empty;
    public string Message { get; set; } = string.Empty;
    public bool? Anomaly { get; set; }
}
