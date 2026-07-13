using System.Text.Json;
using IncidentTimeline.Api.Controllers;
using IncidentTimeline.Connectors.Exceptions;
using IncidentTimeline.Core.Models;
using IncidentTimeline.Ingestion.Exceptions;
using IncidentTimeline.Reconstruction.Dtos;
using IncidentTimeline.Reconstruction.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Moq;

namespace IncidentTimeline.Api.Tests;

public class IncidentsControllerTests
{
    private readonly Mock<IReconstructionService> _service = new();
    private readonly Mock<IPullReconstructionService> _pullService = new();
    private readonly IncidentsController _sut;

    public IncidentsControllerTests()
    {
        _sut = new IncidentsController(_service.Object, _pullService.Object);
    }

    // ── GET /incidents/{incidentId} ───────────────────────────────────────────

    [Fact]
    public async Task GetIncident_UnknownIncidentId_Returns404()
    {
        _service
            .Setup(s => s.GetIncidentAsync("unknown-id", default))
            .ReturnsAsync((ReconstructResponse?)null);

        var result = await _sut.GetIncident("unknown-id", default);

        Assert.IsType<NotFoundObjectResult>(result);
    }

    [Fact]
    public async Task GetIncident_KnownIncidentId_Returns200()
    {
        _service
            .Setup(s => s.GetIncidentAsync("inc-001", default))
            .ReturnsAsync(SampleResponse("inc-001"));

        var result = await _sut.GetIncident("inc-001", default);

        Assert.IsType<OkObjectResult>(result);
    }

    [Fact]
    public async Task GetIncident_ReturnsCorrectIncidentMetadata()
    {
        var expected = SampleResponse("inc-001",
            discoveredBy: "on-call",
            severity: "high",
            notes: "payment disruption");

        _service
            .Setup(s => s.GetIncidentAsync("inc-001", default))
            .ReturnsAsync(expected);

        var result = await _sut.GetIncident("inc-001", default);

        var ok = Assert.IsType<OkObjectResult>(result);
        var body = Assert.IsType<ReconstructResponse>(ok.Value);
        Assert.Equal("inc-001", body.IncidentId);
        Assert.Equal("on-call", body.DiscoveredBy);
        Assert.Equal("high", body.Severity);
        Assert.Equal("payment disruption", body.Notes);
        Assert.Equal(expected.CreatedAt, body.CreatedAt);
        Assert.Equal(expected.UpdatedAt, body.UpdatedAt);
    }

    [Fact]
    public async Task GetIncident_ResponseIncludesTimeline()
    {
        var response = SampleResponse("inc-001", eventCount: 3);
        response.Timeline =
        [
            TimelineItem(Utc(14, 3, 0)),
            TimelineItem(Utc(14, 5, 0)),
            TimelineItem(Utc(14, 7, 0))
        ];

        _service
            .Setup(s => s.GetIncidentAsync("inc-001", default))
            .ReturnsAsync(response);

        var result = await _sut.GetIncident("inc-001", default);

        var ok = Assert.IsType<OkObjectResult>(result);
        var body = Assert.IsType<ReconstructResponse>(ok.Value);
        Assert.Equal(3, body.Timeline.Count);
        Assert.Equal(Utc(14, 3, 0), body.Timeline[0].Timestamp);
        Assert.Equal(Utc(14, 5, 0), body.Timeline[1].Timestamp);
        Assert.Equal(Utc(14, 7, 0), body.Timeline[2].Timestamp);
    }

    [Fact]
    public async Task GetIncident_EventCountMatchesTimeline()
    {
        var response = SampleResponse("inc-001", eventCount: 2, anomalyCount: 1);
        response.Timeline =
        [
            TimelineItem(Utc(14, 3, 0), anomaly: true),
            TimelineItem(Utc(14, 5, 0), anomaly: false)
        ];

        _service
            .Setup(s => s.GetIncidentAsync("inc-001", default))
            .ReturnsAsync(response);

        var result = await _sut.GetIncident("inc-001", default);

        var ok = Assert.IsType<OkObjectResult>(result);
        var body = Assert.IsType<ReconstructResponse>(ok.Value);
        Assert.Equal(body.EventCount, body.Timeline.Count);
        Assert.Equal(1, body.AnomalyCount);
    }

    [Fact]
    public async Task GetIncident_TimelineAssembledFresh_ServiceCalledEachRequest()
    {
        // Verifies the controller never caches — each GET triggers a fresh service call.
        _service
            .Setup(s => s.GetIncidentAsync("inc-001", default))
            .ReturnsAsync(SampleResponse("inc-001"));

        await _sut.GetIncident("inc-001", default);
        await _sut.GetIncident("inc-001", default);

        _service.Verify(s => s.GetIncidentAsync("inc-001", default), Times.Exactly(2));
    }

    [Fact]
    public async Task GetIncident_ReflectsCurrentWindow()
    {
        // After a window update via reconstruct the stored window changes;
        // GET /incidents/{id} must return the updated window, not the original.
        var updatedResponse = SampleResponse("inc-001");
        updatedResponse.Window = new ReconstructWindowDto
        {
            Start = "2026-03-15T13:00:00Z",
            End = "2026-03-15T16:00:00Z"
        };

        _service
            .Setup(s => s.GetIncidentAsync("inc-001", default))
            .ReturnsAsync(updatedResponse);

        var result = await _sut.GetIncident("inc-001", default);

        var ok = Assert.IsType<OkObjectResult>(result);
        var body = Assert.IsType<ReconstructResponse>(ok.Value);
        Assert.Equal("2026-03-15T13:00:00Z", body.Window.Start);
        Assert.Equal("2026-03-15T16:00:00Z", body.Window.End);
    }

    [Fact]
    public async Task GetIncident_AiField_SerializesToCorrectlyShapedJson()
    {
        // Regression coverage for the camelCase-mode bug this project already hit once:
        // AIResult's own serialization is unit-tested in isolation in
        // IncidentTimeline.Sanitization.Tests, but nothing proved it still serializes
        // correctly once embedded in the real ReconstructResponse wire payload. Mirrors
        // ASP.NET Core's AddControllers() default JSON options (Program.cs sets no custom
        // JsonOptions, so the framework default — camelCase property naming — applies).
        var response = SampleResponse("inc-001");
        response.Ai = new AIResult
        {
            Mode = AIMode.Confident,
            Summary = "A deployment triggered cascading errors.",
            RootCauseHypotheses =
            [
                new RootCauseHypothesis
                {
                    Rank = 1,
                    Confidence = "high",
                    Description = "Connection pool misconfiguration.",
                    TriggerEvent = new TriggerEventRef
                    {
                        EventId = "evt-001",
                        Timestamp = Utc(14, 3, 0),
                        Service = "payment-api",
                        Type = "deploy_start"
                    }
                }
            ]
        };

        _service
            .Setup(s => s.GetIncidentAsync("inc-001", default))
            .ReturnsAsync(response);

        var result = await _sut.GetIncident("inc-001", default);

        var ok = Assert.IsType<OkObjectResult>(result);
        var body = Assert.IsType<ReconstructResponse>(ok.Value);
        var options = new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
        var json = JsonSerializer.Serialize(body, options);

        Assert.Contains("\"ai\":{\"mode\":\"confident\"", json);
        Assert.Contains("\"rootCauseHypotheses\"", json);
        Assert.Contains("\"triggerEvent\":{\"eventId\":\"evt-001\"", json);
    }

    // ── GET /incidents/{incidentId}/events ────────────────────────────────────

    [Fact]
    public async Task GetEvents_UnknownIncidentId_Returns404()
    {
        _service
            .Setup(s => s.GetEventsForIncidentAsync("unknown-id", null, null, default))
            .ReturnsAsync((IncidentEventsResult?)null);

        var result = await _sut.GetEvents("unknown-id", null, null, default);

        Assert.IsType<NotFoundObjectResult>(result);
    }

    [Fact]
    public async Task GetEvents_KnownIncidentId_Returns200()
    {
        _service
            .Setup(s => s.GetEventsForIncidentAsync("inc-001", null, null, default))
            .ReturnsAsync(new IncidentEventsResult { Events = [], Total = 0 });

        var result = await _sut.GetEvents("inc-001", null, null, default);

        Assert.IsType<OkObjectResult>(result);
    }

    [Fact]
    public async Task GetEvents_TypeFilter_PassedToService()
    {
        _service
            .Setup(s => s.GetEventsForIncidentAsync("inc-001", "error", null, default))
            .ReturnsAsync(new IncidentEventsResult { Events = [], Total = 0 })
            .Verifiable();

        await _sut.GetEvents("inc-001", "error", null, default);

        _service.Verify(s => s.GetEventsForIncidentAsync("inc-001", "error", null, default), Times.Once);
    }

    [Fact]
    public async Task GetEvents_AnomalyFilter_PassedToService()
    {
        _service
            .Setup(s => s.GetEventsForIncidentAsync("inc-001", null, true, default))
            .ReturnsAsync(new IncidentEventsResult { Events = [], Total = 0 })
            .Verifiable();

        await _sut.GetEvents("inc-001", null, true, default);

        _service.Verify(s => s.GetEventsForIncidentAsync("inc-001", null, true, default), Times.Once);
    }

    [Fact]
    public async Task GetEvents_BothFilters_PassedToService()
    {
        _service
            .Setup(s => s.GetEventsForIncidentAsync("inc-001", "error", true, default))
            .ReturnsAsync(new IncidentEventsResult { Events = [], Total = 0 })
            .Verifiable();

        await _sut.GetEvents("inc-001", "error", true, default);

        _service.Verify(s => s.GetEventsForIncidentAsync("inc-001", "error", true, default), Times.Once);
    }

    [Fact]
    public async Task GetEvents_ReturnsEventsAndTotal()
    {
        var items = new List<EventTimelineItem>
        {
            TimelineItem(Utc(14, 3, 0), anomaly: true),
            TimelineItem(Utc(14, 5, 0))
        };

        _service
            .Setup(s => s.GetEventsForIncidentAsync("inc-001", null, null, default))
            .ReturnsAsync(new IncidentEventsResult { Events = items, Total = 2 });

        var result = await _sut.GetEvents("inc-001", null, null, default);

        var ok = Assert.IsType<OkObjectResult>(result);
        var body = Assert.IsType<IncidentEventsResult>(ok.Value);
        Assert.Equal(2, body.Total);
        Assert.Equal(2, body.Events.Count);
    }

    // ── POST /incidents/reconstruct ───────────────────────────────────────────

    [Fact]
    public async Task Reconstruct_UnknownIncidentId_Returns404()
    {
        _service
            .Setup(s => s.ReconstructAsync(It.IsAny<ReconstructRequest>(), default))
            .ReturnsAsync((ReconstructResponse?)null);

        var request = new ReconstructRequest
        {
            IncidentId = "unknown-id",
            Window = new ReconstructWindowDto { Start = "2026-03-15T14:00:00Z", End = "2026-03-15T15:00:00Z" }
        };

        var result = await _sut.Reconstruct(request, default);

        Assert.IsType<NotFoundObjectResult>(result);
    }

    // ── POST /incidents/reconstruct/pull ──────────────────────────────────────

    [Fact]
    public async Task ReconstructFromConnector_MissingWindow_Returns400()
    {
        var request = PullRequest();
        request.Window = null!;

        var result = await _sut.ReconstructFromConnector(request, default);

        Assert.IsType<BadRequestObjectResult>(result);
    }

    [Fact]
    public async Task ReconstructFromConnector_InvalidWindowTimestamps_Returns400()
    {
        var request = PullRequest();
        request.Window = new ReconstructWindowDto { Start = "not-a-date", End = "also-not-a-date" };

        var result = await _sut.ReconstructFromConnector(request, default);

        Assert.IsType<BadRequestObjectResult>(result);
    }

    [Fact]
    public async Task ReconstructFromConnector_StartAfterEnd_Returns400()
    {
        var request = PullRequest();
        request.Window = new ReconstructWindowDto { Start = "2026-03-15T16:00:00Z", End = "2026-03-15T14:00:00Z" };

        var result = await _sut.ReconstructFromConnector(request, default);

        Assert.IsType<BadRequestObjectResult>(result);
    }

    [Fact]
    public async Task ReconstructFromConnector_MissingConnectorType_Returns400()
    {
        var request = PullRequest();
        request.Connector = new ConnectorRequestDto { Type = "" };

        var result = await _sut.ReconstructFromConnector(request, default);

        Assert.IsType<BadRequestObjectResult>(result);
    }

    [Fact]
    public async Task ReconstructFromConnector_ValidRequest_Returns200()
    {
        _pullService
            .Setup(s => s.ReconstructFromConnectorAsync(It.IsAny<PullReconstructRequest>(), default))
            .ReturnsAsync(SampleResponse("inc-001"));

        var result = await _sut.ReconstructFromConnector(PullRequest(), default);

        Assert.IsType<OkObjectResult>(result);
    }

    [Fact]
    public async Task ReconstructFromConnector_UnknownIncidentId_Returns404()
    {
        _pullService
            .Setup(s => s.ReconstructFromConnectorAsync(It.IsAny<PullReconstructRequest>(), default))
            .ReturnsAsync((ReconstructResponse?)null);

        var result = await _sut.ReconstructFromConnector(PullRequest(incidentId: "unknown-id"), default);

        Assert.IsType<NotFoundObjectResult>(result);
    }

    [Fact]
    public async Task ReconstructFromConnector_UnknownConnectorType_Returns400()
    {
        _pullService
            .Setup(s => s.ReconstructFromConnectorAsync(It.IsAny<PullReconstructRequest>(), default))
            .ThrowsAsync(new UnknownConnectorTypeException("file"));

        var result = await _sut.ReconstructFromConnector(PullRequest(connectorType: "file"), default);

        Assert.IsType<BadRequestObjectResult>(result);
    }

    [Fact]
    public async Task ReconstructFromConnector_ConnectorUnavailable_Returns502()
    {
        _pullService
            .Setup(s => s.ReconstructFromConnectorAsync(It.IsAny<PullReconstructRequest>(), default))
            .ThrowsAsync(new ConnectorUnavailableException("unreachable"));

        var result = await _sut.ReconstructFromConnector(PullRequest(), default);

        var objectResult = Assert.IsType<ObjectResult>(result);
        Assert.Equal(StatusCodes.Status502BadGateway, objectResult.StatusCode);
    }

    [Fact]
    public async Task ReconstructFromConnector_ConnectorTimeout_Returns504()
    {
        _pullService
            .Setup(s => s.ReconstructFromConnectorAsync(It.IsAny<PullReconstructRequest>(), default))
            .ThrowsAsync(new ConnectorTimeoutException("timed out"));

        var result = await _sut.ReconstructFromConnector(PullRequest(), default);

        var objectResult = Assert.IsType<ObjectResult>(result);
        Assert.Equal(StatusCodes.Status504GatewayTimeout, objectResult.StatusCode);
    }

    [Fact]
    public async Task ReconstructFromConnector_MaxItemsExceeded_Returns413()
    {
        _pullService
            .Setup(s => s.ReconstructFromConnectorAsync(It.IsAny<PullReconstructRequest>(), default))
            .ThrowsAsync(new MaxItemsExceededException(1001, 1000));

        var result = await _sut.ReconstructFromConnector(PullRequest(), default);

        var objectResult = Assert.IsType<ObjectResult>(result);
        Assert.Equal(StatusCodes.Status413PayloadTooLarge, objectResult.StatusCode);
    }

    [Fact]
    public async Task ReconstructFromConnector_MalformedPulledTimestamp_Returns400()
    {
        _pullService
            .Setup(s => s.ReconstructFromConnectorAsync(It.IsAny<PullReconstructRequest>(), default))
            .ThrowsAsync(new InvalidTimestampException("not-a-timestamp"));

        var result = await _sut.ReconstructFromConnector(PullRequest(), default);

        Assert.IsType<BadRequestObjectResult>(result);
    }

    [Fact]
    public async Task ReconstructFromConnector_MalformedPulledSource_Returns422()
    {
        _pullService
            .Setup(s => s.ReconstructFromConnectorAsync(It.IsAny<PullReconstructRequest>(), default))
            .ThrowsAsync(new InvalidSourceException("bogus-source"));

        var result = await _sut.ReconstructFromConnector(PullRequest(), default);

        var objectResult = Assert.IsType<UnprocessableEntityObjectResult>(result);
        Assert.Equal(StatusCodes.Status422UnprocessableEntity, objectResult.StatusCode);
    }

    [Fact]
    public async Task ReconstructFromConnector_MalformedPulledDocumentTimestamp_Returns400()
    {
        // Raised by IConnectorEventMapper when a pulled document's timestamp field is
        // missing or an unrecognized BSON type — distinct from InvalidTimestampException,
        // which is raised later by ingestion once the mapper has already produced a string.
        _pullService
            .Setup(s => s.ReconstructFromConnectorAsync(It.IsAny<PullReconstructRequest>(), default))
            .ThrowsAsync(new PulledDocumentFormatException("Source document is missing a valid 'timestamp' field."));

        var result = await _sut.ReconstructFromConnector(PullRequest(), default);

        Assert.IsType<BadRequestObjectResult>(result);
    }

    // ── Helpers ───────────────────────────────────────────────────────────────

    private static DateTime Utc(int hour, int minute, int second) =>
        new(2026, 3, 15, hour, minute, second, DateTimeKind.Utc);

    private static ReconstructResponse SampleResponse(
        string incidentId,
        string? discoveredBy = null,
        string? severity = null,
        string? notes = null,
        int eventCount = 0,
        int anomalyCount = 0) => new()
    {
        IncidentId = incidentId,
        Window = new ReconstructWindowDto
        {
            Start = "2026-03-15T14:00:00Z",
            End = "2026-03-15T15:00:00Z"
        },
        Services = [],
        EventCount = eventCount,
        AnomalyCount = anomalyCount,
        DiscoveredBy = discoveredBy,
        Severity = severity,
        Notes = notes,
        CreatedAt = new DateTime(2026, 3, 15, 13, 0, 0, DateTimeKind.Utc),
        UpdatedAt = new DateTime(2026, 3, 15, 14, 0, 0, DateTimeKind.Utc),
        Timeline = []
    };

    private static PullReconstructRequest PullRequest(
        string connectorType = "mongodb",
        string? collection = null,
        string? incidentId = null) => new()
    {
        IncidentId = incidentId,
        Window = new ReconstructWindowDto
        {
            Start = "2026-03-15T14:00:00Z",
            End = "2026-03-15T15:00:00Z"
        },
        Connector = new ConnectorRequestDto { Type = connectorType, Collection = collection }
    };

    private static EventTimelineItem TimelineItem(DateTime timestamp, bool? anomaly = null) => new()
    {
        Timestamp = timestamp,
        Source = "logs",
        Service = "payment-api",
        Type = "info",
        Message = "test event",
        Anomaly = anomaly
    };
}
