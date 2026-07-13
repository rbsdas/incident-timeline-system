using MongoDB.Bson;
using MongoDB.Bson.Serialization.Attributes;

namespace IncidentTimeline.Core.Models;

public class Incident
{
    [BsonId]
    [BsonRepresentation(BsonType.ObjectId)]
    public string? Id { get; set; }

    [BsonElement("incidentId")]
    public string IncidentId { get; set; } = string.Empty;

    [BsonElement("window")]
    public IncidentWindow Window { get; set; } = new();

    [BsonElement("services")]
    public List<string> Services { get; set; } = [];

    [BsonElement("eventCount")]
    public int EventCount { get; set; }

    [BsonElement("anomalyCount")]
    public int AnomalyCount { get; set; }

    [BsonElement("discoveredBy")]
    [BsonIgnoreIfNull]
    public string? DiscoveredBy { get; set; }

    [BsonElement("severity")]
    [BsonIgnoreIfNull]
    public string? Severity { get; set; }

    [BsonElement("notes")]
    [BsonIgnoreIfNull]
    public string? Notes { get; set; }

    [BsonElement("createdAt")]
    public DateTime CreatedAt { get; set; }

    [BsonElement("updatedAt")]
    public DateTime UpdatedAt { get; set; }

    // null = AI layer never invoked; { mode: "unavailable" } = invoked but failed
    [BsonElement("ai")]
    [BsonIgnoreIfNull]
    public AIResult? Ai { get; set; }
}

public class IncidentWindow
{
    [BsonElement("from")]
    public DateTime From { get; set; }

    [BsonElement("to")]
    public DateTime To { get; set; }
}
