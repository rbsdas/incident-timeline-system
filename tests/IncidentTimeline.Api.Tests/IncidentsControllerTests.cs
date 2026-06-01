using IncidentTimeline.Api.Controllers;
using IncidentTimeline.Reconstruction.Dtos;
using IncidentTimeline.Reconstruction.Services;
using Microsoft.AspNetCore.Mvc;
using Moq;

namespace IncidentTimeline.Api.Tests;

public class IncidentsControllerTests
{
    private readonly Mock<IReconstructionService> _service = new();
    private readonly IncidentsController _sut;

    public IncidentsControllerTests()
    {
        _sut = new IncidentsController(_service.Object);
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
            From = "2026-03-15T13:00:00Z",
            To = "2026-03-15T16:00:00Z"
        };

        _service
            .Setup(s => s.GetIncidentAsync("inc-001", default))
            .ReturnsAsync(updatedResponse);

        var result = await _sut.GetIncident("inc-001", default);

        var ok = Assert.IsType<OkObjectResult>(result);
        var body = Assert.IsType<ReconstructResponse>(ok.Value);
        Assert.Equal("2026-03-15T13:00:00Z", body.Window.From);
        Assert.Equal("2026-03-15T16:00:00Z", body.Window.To);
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
            From = "2026-03-15T14:00:00Z",
            To = "2026-03-15T15:00:00Z"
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
