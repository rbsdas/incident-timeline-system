namespace IncidentTimeline.Reconstruction.Dtos;

public class IncidentEventsResult
{
    public List<EventTimelineItem> Events { get; set; } = [];
    public int Total { get; set; }
}