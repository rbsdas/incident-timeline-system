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

    // ── GET /incidents ─────────────────────────────────────────────────────────

    [Fact]
    public async Task ListIncidents_ReturnsOk_WithServiceResult()
    {
        var summaries = new List<IncidentSummaryDto> { SampleSummary("inc-001") };
        _service
            .Setup(s => s.ListIncidentsAsync(default))
            .ReturnsAsync(summaries);

        var result = await _sut.ListIncidents(default);

        var ok = Assert.IsType<OkObjectResult>(result);
        Assert.Same(summaries, ok.Value);
    }

    [Fact]
    public async Task ListIncidents_NoIncidents_ReturnsEmptyArrayNot404()
    {
        _service
            .Setup(s => s.ListIncidentsAsync(default))
            .ReturnsAsync([]);

        var result = await _sut.ListIncidents(default);

        var ok = Assert.IsType<OkObjectResult>(result);
        var body = Assert.IsAssignableFrom<IReadOnlyList<IncidentSummaryDto>>(ok.Value);
        Assert.Empty(body);
    }

    [Fact]
    public async Task ListIncidents_JsonShape_SerializesAiModeOnly_OmitsNotesAndFullAiFields()
    {
        // Regression coverage pinning the lean-summary shape against drifting back
        // toward the full ReconstructResponse/AIResult shape used by GET /incidents/{id}.
        var summaries = new List<IncidentSummaryDto>
        {
            SampleSummary("inc-001", severity: "high", discoveredBy: "on-call", aiMode: AIMode.Confident)
        };
        _service
            .Setup(s => s.ListIncidentsAsync(default))
            .ReturnsAsync(summaries);

        var result = await _sut.ListIncidents(default);

        var ok = Assert.IsType<OkObjectResult>(result);
        var options = new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
        var json = JsonSerializer.Serialize(ok.Value, options);

        Assert.Contains("\"aiMode\":\"confident\"", json);
        Assert.DoesNotContain("\"notes\"", json);
        Assert.DoesNotContain("\"summary\"", json);
        Assert.DoesNotContain("\"rootCauseHypotheses\"", json);
        Assert.DoesNotContain("\"timeline\"", json);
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

    [Fact]
    public async Task GetIncident_Timeline_DoesNotIncludeIdOrIngestionFields()
    {
        // Guards the lean timeline[] shape against drifting back toward the richer
        // /events full-detail shape (EventDetailDto) — they share a mapper source
        // (IncidentEvent) but must stay distinct DTOs on the wire.
        var response = SampleResponse("inc-001");
        response.Timeline = [TimelineItem(Utc(14, 3, 0), anomaly: true)];

        _service
            .Setup(s => s.GetIncidentAsync("inc-001", default))
            .ReturnsAsync(response);

        var result = await _sut.GetIncident("inc-001", default);

        var ok = Assert.IsType<OkObjectResult>(result);
        var body = Assert.IsType<ReconstructResponse>(ok.Value);
        var options = new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
        var json = JsonSerializer.Serialize(body, options);

        Assert.DoesNotContain("\"id\":", json);
        Assert.DoesNotContain("\"ingestedAt\"", json);
        Assert.DoesNotContain("\"normalizedAt\"", json);
    }

    // ── PATCH /incidents/{incidentId} ─────────────────────────────────────────

    [Fact]
    public async Task PatchIncident_UnknownIncidentId_Returns404()
    {
        _service
            .Setup(s => s.PatchIncidentAsync("unknown-id", It.IsAny<PatchIncidentRequest>(), default))
            .ReturnsAsync((ReconstructResponse?)null);

        var result = await _sut.PatchIncident("unknown-id", new PatchIncidentRequest(), default);

        Assert.IsType<NotFoundObjectResult>(result);
    }

    [Fact]
    public async Task PatchIncident_KnownIncidentId_Returns200()
    {
        _service
            .Setup(s => s.PatchIncidentAsync("inc-001", It.IsAny<PatchIncidentRequest>(), default))
            .ReturnsAsync(SampleResponse("inc-001"));

        var result = await _sut.PatchIncident("inc-001", new PatchIncidentRequest { Severity = "high" }, default);

        Assert.IsType<OkObjectResult>(result);
    }

    [Fact]
    public async Task PatchIncident_PassesIncidentIdAndRequestToService()
    {
        var request = new PatchIncidentRequest { Notes = "on-call paged" };
        _service
            .Setup(s => s.PatchIncidentAsync("inc-001", request, default))
            .ReturnsAsync(SampleResponse("inc-001"))
            .Verifiable();

        await _sut.PatchIncident("inc-001", request, default);

        _service.Verify(s => s.PatchIncidentAsync("inc-001", request, default), Times.Once);
    }

    [Fact]
    public async Task PatchIncident_ResponseReflectsServiceResult()
    {
        var expected = SampleResponse("inc-001", severity: "high", notes: "payment disruption");
        _service
            .Setup(s => s.PatchIncidentAsync("inc-001", It.IsAny<PatchIncidentRequest>(), default))
            .ReturnsAsync(expected);

        var result = await _sut.PatchIncident("inc-001", new PatchIncidentRequest { Severity = "high" }, default);

        var ok = Assert.IsType<OkObjectResult>(result);
        var body = Assert.IsType<ReconstructResponse>(ok.Value);
        Assert.Equal("high", body.Severity);
        Assert.Equal("payment disruption", body.Notes);
    }

    [Fact]
    public async Task PatchIncident_AllFieldsAbsent_StillReturns200()
    {
        _service
            .Setup(s => s.PatchIncidentAsync("inc-001", It.IsAny<PatchIncidentRequest>(), default))
            .ReturnsAsync(SampleResponse("inc-001"));

        var result = await _sut.PatchIncident("inc-001", new PatchIncidentRequest(), default);

        Assert.IsType<OkObjectResult>(result);
    }

    // ── DELETE /incidents/{incidentId} ────────────────────────────────────────

    [Fact]
    public async Task DeleteIncident_UnknownIncidentId_Returns404()
    {
        _service
            .Setup(s => s.DeleteIncidentAsync("unknown-id", default))
            .ReturnsAsync(false);

        var result = await _sut.DeleteIncident("unknown-id", default);

        Assert.IsType<NotFoundObjectResult>(result);
    }

    [Fact]
    public async Task DeleteIncident_KnownIncidentId_Returns204()
    {
        _service
            .Setup(s => s.DeleteIncidentAsync("inc-001", default))
            .ReturnsAsync(true);

        var result = await _sut.DeleteIncident("inc-001", default);

        Assert.IsType<NoContentResult>(result);
    }

    [Fact]
    public async Task DeleteIncident_PassesIncidentIdToService()
    {
        _service
            .Setup(s => s.DeleteIncidentAsync("inc-001", default))
            .ReturnsAsync(true)
            .Verifiable();

        await _sut.DeleteIncident("inc-001", default);

        _service.Verify(s => s.DeleteIncidentAsync("inc-001", default), Times.Once);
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
            .ReturnsAsync(new IncidentEventsResult { Events = [], EventCount = 0 });

        var result = await _sut.GetEvents("inc-001", null, null, default);

        Assert.IsType<OkObjectResult>(result);
    }

    [Fact]
    public async Task GetEvents_TypeFilter_PassedToService()
    {
        _service
            .Setup(s => s.GetEventsForIncidentAsync("inc-001", "error", null, default))
            .ReturnsAsync(new IncidentEventsResult { Events = [], EventCount = 0 })
            .Verifiable();

        await _sut.GetEvents("inc-001", "error", null, default);

        _service.Verify(s => s.GetEventsForIncidentAsync("inc-001", "error", null, default), Times.Once);
    }

    [Fact]
    public async Task GetEvents_AnomalyFilter_PassedToService()
    {
        _service
            .Setup(s => s.GetEventsForIncidentAsync("inc-001", null, true, default))
            .ReturnsAsync(new IncidentEventsResult { Events = [], EventCount = 0 })
            .Verifiable();

        await _sut.GetEvents("inc-001", null, true, default);

        _service.Verify(s => s.GetEventsForIncidentAsync("inc-001", null, true, default), Times.Once);
    }

    [Fact]
    public async Task GetEvents_BothFilters_PassedToService()
    {
        _service
            .Setup(s => s.GetEventsForIncidentAsync("inc-001", "error", true, default))
            .ReturnsAsync(new IncidentEventsResult { Events = [], EventCount = 0 })
            .Verifiable();

        await _sut.GetEvents("inc-001", "error", true, default);

        _service.Verify(s => s.GetEventsForIncidentAsync("inc-001", "error", true, default), Times.Once);
    }

    [Fact]
    public async Task GetEvents_ReturnsEventsAndEventCount()
    {
        var items = new List<EventDetailDto>
        {
            EventDetail("evt-001", Utc(14, 3, 0), anomaly: true),
            EventDetail("evt-002", Utc(14, 5, 0))
        };

        _service
            .Setup(s => s.GetEventsForIncidentAsync("inc-001", null, null, default))
            .ReturnsAsync(new IncidentEventsResult
            {
                IncidentId = "inc-001",
                Filters = new EventFiltersDto(),
                Events = items,
                EventCount = 2
            });

        var result = await _sut.GetEvents("inc-001", null, null, default);

        var ok = Assert.IsType<OkObjectResult>(result);
        var body = Assert.IsType<IncidentEventsResult>(ok.Value);
        Assert.Equal("inc-001", body.IncidentId);
        Assert.Equal(2, body.EventCount);
        Assert.Equal(2, body.Events.Count);
    }

    [Fact]
    public async Task GetEvents_NoFilters_MatchesZeroEvents_ReturnsEmptyResult()
    {
        _service
            .Setup(s => s.GetEventsForIncidentAsync("inc-001", "error", true, default))
            .ReturnsAsync(new IncidentEventsResult
            {
                IncidentId = "inc-001",
                Filters = new EventFiltersDto { Type = "error", Anomaly = true },
                Events = [],
                EventCount = 0
            });

        var result = await _sut.GetEvents("inc-001", "error", true, default);

        var ok = Assert.IsType<OkObjectResult>(result);
        var body = Assert.IsType<IncidentEventsResult>(ok.Value);
        Assert.Equal(0, body.EventCount);
        Assert.Empty(body.Events);
    }

    [Fact]
    public async Task GetEvents_ResponseSerializesEnvelopeAndFullEventDetail()
    {
        // Regression coverage for the documented /events contract (api-spec.md,
        // design_document.md): incidentId/filters/eventCount envelope, and each
        // event carrying id/ingestedAt/normalizedAt (unlike the leaner timeline[] shape).
        var response = new IncidentEventsResult
        {
            IncidentId = "inc-001",
            Filters = new EventFiltersDto { Type = "error", Anomaly = true },
            EventCount = 1,
            Events = [EventDetail("evt-001", Utc(14, 3, 22), anomaly: true)]
        };

        _service
            .Setup(s => s.GetEventsForIncidentAsync("inc-001", "error", true, default))
            .ReturnsAsync(response);

        var result = await _sut.GetEvents("inc-001", "error", true, default);

        var ok = Assert.IsType<OkObjectResult>(result);
        var body = Assert.IsType<IncidentEventsResult>(ok.Value);
        var options = new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
        var json = JsonSerializer.Serialize(body, options);

        Assert.Contains("\"incidentId\":\"inc-001\"", json);
        Assert.Contains("\"filters\":{\"type\":\"error\",\"anomaly\":true}", json);
        Assert.Contains("\"eventCount\":1", json);
        Assert.Contains("\"id\":\"evt-001\"", json);
        Assert.Contains("\"ingestedAt\"", json);
        Assert.Contains("\"normalizedAt\"", json);
    }

    [Fact]
    public async Task GetEvents_FiltersOmitAbsentKeys_WhenNoQueryFilterSupplied()
    {
        var response = new IncidentEventsResult
        {
            IncidentId = "inc-001",
            Filters = new EventFiltersDto(),
            EventCount = 0,
            Events = []
        };

        _service
            .Setup(s => s.GetEventsForIncidentAsync("inc-001", null, null, default))
            .ReturnsAsync(response);

        var result = await _sut.GetEvents("inc-001", null, null, default);

        var ok = Assert.IsType<OkObjectResult>(result);
        var body = Assert.IsType<IncidentEventsResult>(ok.Value);
        var options = new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
        var json = JsonSerializer.Serialize(body, options);

        Assert.Contains("\"filters\":{}", json);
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

    [Fact]
    public async Task Reconstruct_Timeline_DoesNotIncludeIdOrIngestionFields()
    {
        var response = SampleResponse("inc-001");
        response.Timeline = [TimelineItem(Utc(14, 3, 0), anomaly: true)];

        _service
            .Setup(s => s.ReconstructAsync(It.IsAny<ReconstructRequest>(), default))
            .ReturnsAsync(response);

        var request = new ReconstructRequest
        {
            Window = new ReconstructWindowDto { Start = "2026-03-15T14:00:00Z", End = "2026-03-15T15:00:00Z" }
        };

        var result = await _sut.Reconstruct(request, default);

        var ok = Assert.IsType<OkObjectResult>(result);
        var body = Assert.IsType<ReconstructResponse>(ok.Value);
        var options = new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
        var json = JsonSerializer.Serialize(body, options);

        Assert.DoesNotContain("\"id\":", json);
        Assert.DoesNotContain("\"ingestedAt\"", json);
        Assert.DoesNotContain("\"normalizedAt\"", json);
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

    private static IncidentSummaryDto SampleSummary(
        string incidentId,
        string? severity = null,
        string? discoveredBy = null,
        AIMode? aiMode = null) => new()
    {
        IncidentId = incidentId,
        Window = new ReconstructWindowDto
        {
            Start = "2026-03-15T14:00:00Z",
            End = "2026-03-15T15:00:00Z"
        },
        Services = [],
        EventCount = 0,
        AnomalyCount = 0,
        Severity = severity,
        DiscoveredBy = discoveredBy,
        CreatedAt = new DateTime(2026, 3, 15, 13, 0, 0, DateTimeKind.Utc),
        UpdatedAt = new DateTime(2026, 3, 15, 14, 0, 0, DateTimeKind.Utc),
        AiMode = aiMode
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

    private static TimelineEventDto TimelineItem(DateTime timestamp, bool? anomaly = null) => new()
    {
        Timestamp = timestamp,
        Source = "logs",
        Service = "payment-api",
        Type = "info",
        Message = "test event",
        Anomaly = anomaly
    };

    private static EventDetailDto EventDetail(string id, DateTime timestamp, bool? anomaly = null) => new()
    {
        Id = id,
        Timestamp = timestamp,
        Source = "logs",
        Service = "payment-api",
        Type = "info",
        Message = "test event",
        Anomaly = anomaly,
        IngestedAt = timestamp,
        NormalizedAt = timestamp
    };
}
