using IncidentTimeline.Core.Models;

namespace IncidentTimeline.Reconstruction.Dtos;

public class ReconstructResponse
{
    public string IncidentId { get; set; } = string.Empty;
    public ReconstructWindowDto Window { get; set; } = new();
    public List<string> Services { get; set; } = [];
    public int EventCount { get; set; }
    public int AnomalyCount { get; set; }
    public string? DiscoveredBy { get; set; }
    public string? Severity { get; set; }
    public string? Notes { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
    public AIResult? Ai { get; set; }
    public List<EventTimelineItem> Timeline { get; set; } = [];
}
