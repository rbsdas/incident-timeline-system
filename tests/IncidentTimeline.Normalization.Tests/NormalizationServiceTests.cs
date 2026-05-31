using IncidentTimeline.Core.Models;
using IncidentTimeline.Normalization.Services;

namespace IncidentTimeline.Normalization.Tests;

public class NormalizationServiceTests
{
    private readonly NormalizationService _sut = new();

    [Fact]
    public void Normalize_ConvertsLocalTimestampToUtc()
    {
        var evt = Event(timestamp: new DateTime(2024, 3, 15, 16, 3, 0, DateTimeKind.Local));

        _sut.Normalize(evt);

        Assert.Equal(DateTimeKind.Utc, evt.Timestamp.Kind);
    }

    [Fact]
    public void Normalize_AlreadyUtcTimestamp_RemainsUnchanged()
    {
        var utc = new DateTime(2024, 3, 15, 14, 3, 0, DateTimeKind.Utc);
        var evt = Event(timestamp: utc);

        _sut.Normalize(evt);

        Assert.Equal(utc, evt.Timestamp);
        Assert.Equal(DateTimeKind.Utc, evt.Timestamp.Kind);
    }

    [Fact]
    public void Normalize_LowercasesSource()
    {
        var evt = Event(source: "Logs");

        _sut.Normalize(evt);

        Assert.Equal("logs", evt.Source);
    }

    [Fact]
    public void Normalize_LowercasesType()
    {
        var evt = Event(type: "ERROR");

        _sut.Normalize(evt);

        Assert.Equal("error", evt.Type);
    }

    [Fact]
    public void Normalize_SetsNormalizedAtToUtc()
    {
        var before = DateTime.UtcNow;
        var evt = Event();

        _sut.Normalize(evt);

        Assert.NotNull(evt.NormalizedAt);
        Assert.Equal(DateTimeKind.Utc, evt.NormalizedAt!.Value.Kind);
        Assert.True(evt.NormalizedAt.Value >= before);
    }

    [Fact]
    public void Normalize_PreservesServiceAndMessage()
    {
        var evt = Event(service: "payment-api", message: "Health check passed.");

        _sut.Normalize(evt);

        Assert.Equal("payment-api", evt.Service);
        Assert.Equal("Health check passed.", evt.Message);
    }

    [Fact]
    public void Normalize_PreservesAnomalyTrue()
    {
        var evt = Event();
        evt.Anomaly = true;

        _sut.Normalize(evt);

        Assert.True(evt.Anomaly);
    }

    [Fact]
    public void Normalize_PreservesAnomalyNull()
    {
        var evt = Event();
        evt.Anomaly = null;

        _sut.Normalize(evt);

        Assert.Null(evt.Anomaly);
    }

    [Fact]
    public void NormalizeAll_ProcessesEveryEventInBatch()
    {
        var events = new List<IncidentEvent>
        {
            Event(source: "Logs", type: "INFO"),
            Event(source: "Deployment", type: "DEPLOY_START"),
            Event(source: "LOGS", type: "Warn"),
        };

        var result = _sut.NormalizeAll(events);

        Assert.All(result, e =>
        {
            Assert.Equal(e.Source, e.Source.ToLowerInvariant());
            Assert.Equal(e.Type, e.Type.ToLowerInvariant());
            Assert.NotNull(e.NormalizedAt);
        });
    }

    private static IncidentEvent Event(
        DateTime? timestamp = null,
        string source = "logs",
        string type = "info",
        string service = "payment-api",
        string message = "test event") => new()
    {
        Timestamp = timestamp ?? new DateTime(2024, 3, 15, 14, 3, 0, DateTimeKind.Utc),
        Source = source,
        Type = type,
        Service = service,
        Message = message,
        IngestedAt = DateTime.UtcNow
    };
}
