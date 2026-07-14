using System.Text.Json;
using System.Text.Json.Serialization;
using MongoDB.Bson;
using MongoDB.Bson.Serialization.Attributes;

namespace IncidentTimeline.Core.Models;

/// <summary>
/// JsonConverter attributes require a parameterless constructor on the converter type,
/// so a camelCase naming policy (matching api-spec.md's "confident"/"humble"/"unavailable")
/// can't be supplied inline — this subclass bakes it in.
/// </summary>
internal sealed class AIModeJsonConverter : JsonStringEnumConverter<AIMode>
{
    public AIModeJsonConverter() : base(JsonNamingPolicy.CamelCase) { }
}

[JsonConverter(typeof(AIModeJsonConverter))]
public enum AIMode
{
    Confident,
    Humble,
    Unavailable
}

public class AIResult
{
    [BsonElement("mode")]
    [BsonRepresentation(BsonType.String)]
    public AIMode Mode { get; set; }

    // Confident mode
    [BsonElement("summary")]
    [BsonIgnoreIfNull]
    public string? Summary { get; set; }

    [BsonElement("rootCauseHypotheses")]
    [BsonIgnoreIfNull]
    public List<RootCauseHypothesis>? RootCauseHypotheses { get; set; }

    [BsonElement("truncatedEventCount")]
    [BsonIgnoreIfNull]
    public int? TruncatedEventCount { get; set; }

    // Populated only within the confident-mode analysis attempt (success or the resulting
    // unavailable failure) — never on humble-mode results, since humble mode never retrieves
    // context in the first place. See ReconstructionService.AttemptConfidentAnalysisAsync.
    [BsonElement("referenceIncidents")]
    [BsonIgnoreIfNull]
    public List<ReferenceIncident>? ReferenceIncidents { get; set; }

    // Humble + unavailable mode (Reason shared by both)
    [BsonElement("reason")]
    [BsonIgnoreIfNull]
    public string? Reason { get; set; }

    [BsonElement("missingSignal")]
    [BsonIgnoreIfNull]
    public string? MissingSignal { get; set; }

    [BsonElement("mostAnomalousEvent")]
    [BsonIgnoreIfNull]
    public TriggerEventRef? MostAnomalousEvent { get; set; }
}

public class RootCauseHypothesis
{
    [BsonElement("rank")]
    public int Rank { get; set; }

    [BsonElement("confidence")]
    public string Confidence { get; set; } = string.Empty;

    [BsonElement("description")]
    public string Description { get; set; } = string.Empty;

    [BsonElement("triggerEvent")]
    public TriggerEventRef TriggerEvent { get; set; } = new();
}

public class TriggerEventRef
{
    [BsonElement("eventId")]
    [BsonIgnoreIfNull]
    public string? EventId { get; set; }

    [BsonElement("timestamp")]
    public DateTime Timestamp { get; set; }

    [BsonElement("service")]
    public string Service { get; set; } = string.Empty;

    [BsonElement("type")]
    public string Type { get; set; } = string.Empty;
}
