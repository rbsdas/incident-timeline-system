using IncidentTimeline.Connectors.Exceptions;
using IncidentTimeline.Connectors.Models;
using IncidentTimeline.Connectors.Services;
using IncidentTimeline.Ingestion.Dtos;
using IncidentTimeline.Ingestion.Exceptions;
using IncidentTimeline.Ingestion.Services;
using IncidentTimeline.Reconstruction.Dtos;
using IncidentTimeline.Reconstruction.Services;
using Moq;

namespace IncidentTimeline.Reconstruction.Tests;

public class PullReconstructionServiceTests
{
    private readonly Mock<IReconstructionService> _reconstructionService = new();
    private readonly Mock<IIngestionService> _ingestionService = new();
    private readonly Mock<IEventSourceConnectorResolver> _connectorResolver = new();
    private readonly Mock<IEventSourceConnector> _connector = new();
    private readonly PullReconstructionService _sut;

    public PullReconstructionServiceTests()
    {
        _connectorResolver.Setup(r => r.Resolve("mongodb")).Returns(_connector.Object);
        _connector
            .Setup(c => c.PullEventsAsync(It.IsAny<TimeWindow>(), It.IsAny<string[]?>(), It.IsAny<string?>(), default))
            .ReturnsAsync([]);
        _reconstructionService
            .Setup(s => s.ReconstructAsync(It.IsAny<ReconstructRequest>(), default))
            .ReturnsAsync(SampleResponse("inc-001"));

        _sut = new PullReconstructionService(
            _reconstructionService.Object, _ingestionService.Object, _connectorResolver.Object);
    }

    [Fact]
    public async Task ReconstructFromConnectorAsync_ResolvesConnectorAndPullsWithRequestedWindow()
    {
        await _sut.ReconstructFromConnectorAsync(PullRequest("14:00", "15:00", collection: "app-logs"));

        _connector.Verify(c => c.PullEventsAsync(
            new TimeWindow(Utc(14, 0, 0), Utc(15, 0, 0)), null, "app-logs", default), Times.Once);
    }

    [Fact]
    public async Task ReconstructFromConnectorAsync_MapsPulledEventsAndIngestsBeforeReconstructing()
    {
        var pulled = new List<PulledEvent>
        {
            new() { Timestamp = "2026-03-15T14:03:00Z", Source = "logs", Service = "payment-api", Type = "info", Message = "pulled", Anomaly = true }
        };
        _connector
            .Setup(c => c.PullEventsAsync(It.IsAny<TimeWindow>(), It.IsAny<string[]?>(), It.IsAny<string?>(), default))
            .ReturnsAsync(pulled);

        await _sut.ReconstructFromConnectorAsync(PullRequest("14:00", "15:00"));

        _ingestionService.Verify(i => i.IngestAsync(
            It.Is<IReadOnlyList<IngestEventDto>>(events =>
                events.Count == 1 &&
                events[0].Timestamp == "2026-03-15T14:03:00Z" &&
                events[0].Source == "logs" &&
                events[0].Service == "payment-api" &&
                events[0].Type == "info" &&
                events[0].Message == "pulled" &&
                events[0].Anomaly == true),
            default), Times.Once);
    }

    [Fact]
    public async Task ReconstructFromConnectorAsync_IngestsBeforeReconstructing()
    {
        var order = new List<string>();
        _ingestionService
            .Setup(i => i.IngestAsync(It.IsAny<IReadOnlyList<IngestEventDto>>(), default))
            .Callback(() => order.Add("ingest"))
            .ReturnsAsync(new IngestionResult());
        _reconstructionService
            .Setup(s => s.ReconstructAsync(It.IsAny<ReconstructRequest>(), default))
            .Callback(() => order.Add("reconstruct"))
            .ReturnsAsync(SampleResponse("inc-001"));

        await _sut.ReconstructFromConnectorAsync(PullRequest("14:00", "15:00"));

        Assert.Equal(["ingest", "reconstruct"], order);
    }

    [Fact]
    public async Task ReconstructFromConnectorAsync_UnknownConnectorType_ThrowsUnknownConnectorTypeException()
    {
        _connectorResolver.Setup(r => r.Resolve(It.IsAny<string>())).Returns((IEventSourceConnector?)null);

        await Assert.ThrowsAsync<UnknownConnectorTypeException>(
            () => _sut.ReconstructFromConnectorAsync(PullRequest("14:00", "15:00", connectorType: "file")));
    }

    [Fact]
    public async Task ReconstructFromConnectorAsync_ConnectorUnavailable_PropagatesUnchanged()
    {
        _connector
            .Setup(c => c.PullEventsAsync(It.IsAny<TimeWindow>(), It.IsAny<string[]?>(), It.IsAny<string?>(), default))
            .ThrowsAsync(new ConnectorUnavailableException("unreachable"));

        await Assert.ThrowsAsync<ConnectorUnavailableException>(
            () => _sut.ReconstructFromConnectorAsync(PullRequest("14:00", "15:00")));
    }

    [Fact]
    public async Task ReconstructFromConnectorAsync_ConnectorTimeout_PropagatesUnchanged()
    {
        _connector
            .Setup(c => c.PullEventsAsync(It.IsAny<TimeWindow>(), It.IsAny<string[]?>(), It.IsAny<string?>(), default))
            .ThrowsAsync(new ConnectorTimeoutException("timed out"));

        await Assert.ThrowsAsync<ConnectorTimeoutException>(
            () => _sut.ReconstructFromConnectorAsync(PullRequest("14:00", "15:00")));
    }

    [Fact]
    public async Task ReconstructFromConnectorAsync_InvalidTimestampFromIngestion_PropagatesUnchanged()
    {
        _ingestionService
            .Setup(i => i.IngestAsync(It.IsAny<IReadOnlyList<IngestEventDto>>(), default))
            .ThrowsAsync(new InvalidTimestampException("not-a-timestamp"));

        await Assert.ThrowsAsync<InvalidTimestampException>(
            () => _sut.ReconstructFromConnectorAsync(PullRequest("14:00", "15:00")));
    }

    [Fact]
    public async Task ReconstructFromConnectorAsync_InvalidSourceFromIngestion_PropagatesUnchanged()
    {
        _ingestionService
            .Setup(i => i.IngestAsync(It.IsAny<IReadOnlyList<IngestEventDto>>(), default))
            .ThrowsAsync(new InvalidSourceException("bogus-source"));

        await Assert.ThrowsAsync<InvalidSourceException>(
            () => _sut.ReconstructFromConnectorAsync(PullRequest("14:00", "15:00")));
    }

    [Fact]
    public async Task ReconstructFromConnectorAsync_DelegatesToReconstructionServiceWithPopulatedRequest_AndReturnsItsResponseVerbatim()
    {
        var expected = SampleResponse("inc-001", discoveredBy: "on-call", severity: "high", notes: "payment disruption");
        _reconstructionService
            .Setup(s => s.ReconstructAsync(It.IsAny<ReconstructRequest>(), default))
            .ReturnsAsync(expected);

        var services = new List<string> { "payment-api" };
        var result = await _sut.ReconstructFromConnectorAsync(new PullReconstructRequest
        {
            IncidentId = "inc-001",
            Window = new ReconstructWindowDto { Start = "2026-03-15T14:00:00Z", End = "2026-03-15T15:00:00Z" },
            Connector = new ConnectorRequestDto { Type = "mongodb", Collection = "app-logs" },
            Services = services,
            DiscoveredBy = "on-call",
            Severity = "high",
            Notes = "payment disruption"
        });

        Assert.Same(expected, result);
        _reconstructionService.Verify(s => s.ReconstructAsync(It.Is<ReconstructRequest>(r =>
            r.IncidentId == "inc-001" &&
            r.Window.Start == "2026-03-15T14:00:00Z" &&
            r.Window.End == "2026-03-15T15:00:00Z" &&
            r.Services!.SequenceEqual(services) &&
            r.DiscoveredBy == "on-call" &&
            r.Severity == "high" &&
            r.Notes == "payment disruption"), default), Times.Once);
    }

    // ── Helpers ───────────────────────────────────────────────────────────────

    private static DateTime Utc(int hour, int minute, int second) =>
        new(2026, 3, 15, hour, minute, second, DateTimeKind.Utc);

    private static PullReconstructRequest PullRequest(
        string fromTime,
        string toTime,
        string connectorType = "mongodb",
        string? collection = null,
        string? incidentId = null) => new()
    {
        IncidentId = incidentId,
        Window = new ReconstructWindowDto
        {
            Start = $"2026-03-15T{fromTime}:00Z",
            End = $"2026-03-15T{toTime}:00Z"
        },
        Connector = new ConnectorRequestDto { Type = connectorType, Collection = collection }
    };

    private static ReconstructResponse SampleResponse(
        string incidentId,
        string? discoveredBy = null,
        string? severity = null,
        string? notes = null) => new()
    {
        IncidentId = incidentId,
        Window = new ReconstructWindowDto { Start = "2026-03-15T14:00:00Z", End = "2026-03-15T15:00:00Z" },
        Services = [],
        EventCount = 0,
        AnomalyCount = 0,
        DiscoveredBy = discoveredBy,
        Severity = severity,
        Notes = notes,
        CreatedAt = new DateTime(2026, 3, 15, 13, 0, 0, DateTimeKind.Utc),
        UpdatedAt = new DateTime(2026, 3, 15, 14, 0, 0, DateTimeKind.Utc),
        Timeline = []
    };
}
