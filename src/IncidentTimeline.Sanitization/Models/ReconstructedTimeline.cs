namespace IncidentTimeline.Sanitization.Models;

public class ReconstructedTimeline
{
    public string IncidentId { get; init; } = "";
    public DateTime WindowStart { get; init; }
    public DateTime WindowEnd { get; init; }
    public List<string> Services { get; init; } = [];
    public List<TimelineEventEntry> Events { get; init; } = [];
}
