namespace IncidentTimeline.Reconstruction.Dtos;

public class IncidentEventsResult
{
    public string IncidentId { get; set; } = string.Empty;
    public EventFiltersDto Filters { get; set; } = new();
    public int EventCount { get; set; }
    public List<EventDetailDto> Events { get; set; } = [];
}
