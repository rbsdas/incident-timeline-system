using IncidentTimeline.Connectors.Exceptions;
using IncidentTimeline.Connectors.Models;
using MongoDB.Bson;

namespace IncidentTimeline.Connectors.Mapping;

/// <summary>Direct field mapping — assumes the source document already uses the ingestion field names.</summary>
public class IdentityEventMapper : IConnectorEventMapper
{
    public PulledEvent Map(BsonDocument document) => new()
    {
        Timestamp = ExtractTimestamp(document),
        Source = document.GetValue("source", string.Empty).AsString,
        Service = document.GetValue("service", string.Empty).AsString,
        Type = document.GetValue("type", string.Empty).AsString,
        Message = document.GetValue("message", string.Empty).AsString,
        Anomaly = ExtractAnomaly(document)
    };

    private static string ExtractTimestamp(BsonDocument document)
    {
        var value = document.GetValue("timestamp", BsonNull.Value);
        return value.BsonType switch
        {
            BsonType.DateTime => value.ToUniversalTime().ToString("O"),
            BsonType.String => value.AsString,
            _ => throw new PulledDocumentFormatException("Source document is missing a valid 'timestamp' field.")
        };
    }

    private static bool? ExtractAnomaly(BsonDocument document)
    {
        if (!document.TryGetValue("anomaly", out var value) || value.IsBsonNull)
            return null;

        return value.AsBoolean;
    }
}
