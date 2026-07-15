namespace IncidentTimeline.Reconstruction.Dtos;

public class PatchIncidentRequest
{
    public string? Severity { get; set; }
    public string? Notes { get; set; }
    public string? DiscoveredBy { get; set; }
}
