using IncidentTimeline.Api.Controllers;
using IncidentTimeline.Ingestion.Dtos;
using IncidentTimeline.Ingestion.Exceptions;
using IncidentTimeline.Ingestion.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Moq;

namespace IncidentTimeline.Api.Tests;

public class EventsControllerTests
{
    private readonly Mock<IIngestionService> _ingestionService = new();
    private readonly EventsController _sut;

    public EventsControllerTests()
    {
        _sut = new EventsController(_ingestionService.Object);
    }

    [Fact]
    public async Task Ingest_EmptyEventsArray_Returns400()
    {
        var request = new IngestRequest { Events = [] };

        var result = await _sut.Ingest(request, default);

        Assert.IsType<BadRequestObjectResult>(result);
    }

    [Fact]
    public async Task Ingest_ValidBatch_Returns200()
    {
        _ingestionService
            .Setup(s => s.IngestAsync(It.IsAny<IReadOnlyList<IngestEventDto>>(), default))
            .ReturnsAsync(new IngestionResult { Ingested = 1, DuplicatesDropped = 0 });

        var result = await _sut.Ingest(ValidRequest(), default);

        var ok = Assert.IsType<OkObjectResult>(result);
        var body = Assert.IsType<IngestionResult>(ok.Value);
        Assert.Equal(1, body.Ingested);
    }

    [Fact]
    public async Task Ingest_InvalidTimestamp_Returns400()
    {
        _ingestionService
            .Setup(s => s.IngestAsync(It.IsAny<IReadOnlyList<IngestEventDto>>(), default))
            .ThrowsAsync(new InvalidTimestampException("not-a-date"));

        var result = await _sut.Ingest(ValidRequest(), default);

        Assert.IsType<BadRequestObjectResult>(result);
    }

    [Fact]
    public async Task Ingest_InvalidSource_Returns422()
    {
        _ingestionService
            .Setup(s => s.IngestAsync(It.IsAny<IReadOnlyList<IngestEventDto>>(), default))
            .ThrowsAsync(new InvalidSourceException("kafka"));

        var result = await _sut.Ingest(ValidRequest(), default);

        var objectResult = Assert.IsType<UnprocessableEntityObjectResult>(result);
        Assert.Equal(StatusCodes.Status422UnprocessableEntity, objectResult.StatusCode);
    }

    [Fact]
    public async Task Ingest_BatchOverMaxItems_Returns413()
    {
        _ingestionService
            .Setup(s => s.IngestAsync(It.IsAny<IReadOnlyList<IngestEventDto>>(), default))
            .ThrowsAsync(new MaxItemsExceededException(1001, 1000));

        var result = await _sut.Ingest(ValidRequest(), default);

        var objectResult = Assert.IsType<ObjectResult>(result);
        Assert.Equal(StatusCodes.Status413PayloadTooLarge, objectResult.StatusCode);
    }

    private static IngestRequest ValidRequest() => new()
    {
        Events =
        [
            new IngestEventDto
            {
                Timestamp = "2026-03-15T14:03:00Z",
                Source = "logs",
                Service = "payment-api",
                Type = "info",
                Message = "Health check passed.",
                Anomaly = false
            }
        ]
    };
}
