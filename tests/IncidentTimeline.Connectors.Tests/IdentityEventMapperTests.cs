using IncidentTimeline.Connectors.Exceptions;
using IncidentTimeline.Connectors.Mapping;
using MongoDB.Bson;

namespace IncidentTimeline.Connectors.Tests;

public class IdentityEventMapperTests
{
    private readonly IdentityEventMapper _sut = new();

    [Fact]
    public void Map_BsonDateTimeTimestamp_ConvertsToIso8601Utc()
    {
        var doc = ValidDocument();
        doc["timestamp"] = new DateTime(2026, 3, 15, 14, 3, 0, DateTimeKind.Utc);

        var result = _sut.Map(doc);

        Assert.Equal("2026-03-15T14:03:00.0000000Z", result.Timestamp);
    }

    [Fact]
    public void Map_StringTimestamp_PassedThroughUnchanged()
    {
        var doc = ValidDocument();
        doc["timestamp"] = "2026-03-15T14:03:00Z";

        var result = _sut.Map(doc);

        Assert.Equal("2026-03-15T14:03:00Z", result.Timestamp);
    }

    [Fact]
    public void Map_MissingTimestamp_ThrowsPulledDocumentFormatException()
    {
        var doc = ValidDocument();
        doc.Remove("timestamp");

        Assert.Throws<PulledDocumentFormatException>(() => _sut.Map(doc));
    }

    [Fact]
    public void Map_AllFields_MapsToMatchingDtoProperties()
    {
        var doc = ValidDocument();

        var result = _sut.Map(doc);

        Assert.Equal("logs", result.Source);
        Assert.Equal("payment-api", result.Service);
        Assert.Equal("error", result.Type);
        Assert.Equal("Payment gateway timeout.", result.Message);
        Assert.True(result.Anomaly);
    }

    [Fact]
    public void Map_AnomalyAbsent_ReturnsNullNotFalse()
    {
        var doc = ValidDocument();
        doc.Remove("anomaly");

        var result = _sut.Map(doc);

        Assert.Null(result.Anomaly);
    }

    [Fact]
    public void Map_AnomalyExplicitlyNull_ReturnsNull()
    {
        var doc = ValidDocument();
        doc["anomaly"] = BsonNull.Value;

        var result = _sut.Map(doc);

        Assert.Null(result.Anomaly);
    }

    private static BsonDocument ValidDocument() => new()
    {
        { "timestamp", new DateTime(2026, 3, 15, 14, 3, 0, DateTimeKind.Utc) },
        { "source", "logs" },
        { "service", "payment-api" },
        { "type", "error" },
        { "message", "Payment gateway timeout." },
        { "anomaly", true }
    };
}
