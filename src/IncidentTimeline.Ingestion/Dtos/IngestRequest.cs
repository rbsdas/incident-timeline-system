using System.ComponentModel.DataAnnotations;

namespace IncidentTimeline.Ingestion.Dtos;

public class IngestRequest
{
    [Required]
    public List<IngestEventDto> Events { get; set; } = [];
}
