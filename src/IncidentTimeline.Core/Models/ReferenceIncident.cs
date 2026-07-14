using MongoDB.Bson.Serialization.Attributes;

namespace IncidentTimeline.Core.Models;

public class ReferenceIncident
{
    [BsonElement("incidentId")]
    public string IncidentId { get; set; } = string.Empty;

    [BsonElement("summary")]
    public string Summary { get; set; } = string.Empty;

    [BsonElement("similarity")]
    [BsonIgnoreIfNull]
    public double? Similarity { get; set; }
}
