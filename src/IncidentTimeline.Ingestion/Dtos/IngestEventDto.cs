using System.ComponentModel.DataAnnotations;

namespace IncidentTimeline.Ingestion.Dtos;

public class IngestEventDto
{
    [Required]
    public string Timestamp { get; set; } = string.Empty;

    [Required]
    public string Source { get; set; } = string.Empty;

    [Required]
    public string Service { get; set; } = string.Empty;

    [Required]
    public string Type { get; set; } = string.Empty;

    [Required]
    public string Message { get; set; } = string.Empty;

    // Optional — seed/test use only. Never required.
    public bool? Anomaly { get; set; }
}
