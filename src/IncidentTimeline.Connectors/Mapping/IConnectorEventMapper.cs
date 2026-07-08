using IncidentTimeline.Connectors.Models;
using MongoDB.Bson;

namespace IncidentTimeline.Connectors.Mapping;

/// <summary>
/// Maps a raw source document into the shape the shared ingestion pipeline consumes.
/// Mongo's MVP connector assumes field-shape parity with <see cref="PulledEvent"/>;
/// future connectors with genuinely different source shapes (e.g. the file connector)
/// plug in their own implementation here.
/// </summary>
public interface IConnectorEventMapper
{
    PulledEvent Map(BsonDocument document);
}
