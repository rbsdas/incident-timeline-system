namespace IncidentTimeline.Reconstruction.Dtos;

public class PullReconstructRequest
{
    public string? IncidentId { get; set; }
    public ReconstructWindowDto Window { get; set; } = new();
    public ConnectorRequestDto Connector { get; set; } = new();
    public List<string>? Services { get; set; }
    public string? DiscoveredBy { get; set; }
    public string? Severity { get; set; }
    public string? Notes { get; set; }
}
