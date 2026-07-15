using System.Text.Json.Serialization;

namespace IncidentTimeline.Reconstruction.Dtos;

public class EventFiltersDto
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Type { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? Anomaly { get; set; }
}
