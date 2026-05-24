using MongoDB.Bson;
using MongoDB.Bson.Serialization.Attributes;

namespace IncidentTimeline.Core.Models;

public class IncidentEvent
{
    [BsonId]
    [BsonRepresentation(BsonType.ObjectId)]
    public string? Id { get; set; }

    [BsonElement("timestamp")]
    public DateTime Timestamp { get; set; }

    [BsonElement("source")]
    public string Source { get; set; } = string.Empty;

    [BsonElement("service")]
    public string Service { get; set; } = string.Empty;

    [BsonElement("type")]
    public string Type { get; set; } = string.Empty;

    [BsonElement("message")]
    public string Message { get; set; } = string.Empty;

    [BsonElement("detail")]
    [BsonIgnoreIfNull]
    public string? Detail { get; set; }

    [BsonElement("anomaly")]
    [BsonIgnoreIfNull]
    public bool? Anomaly { get; set; }

    [BsonElement("ingestedAt")]
    public DateTime IngestedAt { get; set; }

    [BsonElement("normalizedAt")]
    [BsonIgnoreIfNull]
    public DateTime? NormalizedAt { get; set; }
}
