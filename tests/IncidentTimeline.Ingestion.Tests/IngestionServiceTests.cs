using IncidentTimeline.Core.Models;
using IncidentTimeline.Ingestion.Dtos;
using IncidentTimeline.Ingestion.Exceptions;
using IncidentTimeline.Ingestion.Repositories;
using IncidentTimeline.Ingestion.Services;
using Moq;

namespace IncidentTimeline.Ingestion.Tests;

public class IngestionServiceTests
{
    private readonly Mock<IEventRepository> _repoMock = new();
    private readonly IngestionService _sut;

    public IngestionServiceTests()
    {
        _sut = new IngestionService(_repoMock.Object);
    }

    [Fact]
    public async Task IngestAsync_ValidEvent_ReturnsIngestedCount()
    {
        _repoMock.Setup(r => r.BulkInsertAsync(It.IsAny<IReadOnlyList<IncidentEvent>>(), default))
                 .ReturnsAsync((1, 0));

        var result = await _sut.IngestAsync([ValidDto()]);

        Assert.Equal(1, result.Ingested);
        Assert.Equal(0, result.DuplicatesDropped);
    }

    [Fact]
    public async Task IngestAsync_AnomalyAbsent_IsAccepted()
    {
        _repoMock.Setup(r => r.BulkInsertAsync(It.IsAny<IReadOnlyList<IncidentEvent>>(), default))
                 .ReturnsAsync((1, 0));

        var dto = ValidDto();
        dto.Anomaly = null;

        var result = await _sut.IngestAsync([dto]);

        Assert.Equal(1, result.Ingested);
        // Verify the mapped event had null anomaly (not defaulted to false)
        _repoMock.Verify(r => r.BulkInsertAsync(
            It.Is<IReadOnlyList<IncidentEvent>>(list => list[0].Anomaly == null),
            default));
    }

    [Fact]
    public async Task IngestAsync_UnparsableTimestamp_ThrowsInvalidTimestampException()
    {
        var dto = ValidDto();
        dto.Timestamp = "not-a-date";

        await Assert.ThrowsAsync<InvalidTimestampException>(() => _sut.IngestAsync([dto]));
    }

    [Fact]
    public async Task IngestAsync_InvalidSource_ThrowsInvalidSourceException()
    {
        var dto = ValidDto();
        dto.Source = "kafka";

        await Assert.ThrowsAsync<InvalidSourceException>(() => _sut.IngestAsync([dto]));
    }

    [Fact]
    public async Task IngestAsync_DuplicateEvent_CountedInDuplicatesDropped()
    {
        _repoMock.Setup(r => r.BulkInsertAsync(It.IsAny<IReadOnlyList<IncidentEvent>>(), default))
                 .ReturnsAsync((0, 1));

        var result = await _sut.IngestAsync([ValidDto()]);

        Assert.Equal(0, result.Ingested);
        Assert.Equal(1, result.DuplicatesDropped);
    }

    [Fact]
    public async Task IngestAsync_AllSeedEventsDuplicated_Returns32DuplicatesDropped()
    {
        // Simulates the second ingest of the 32-event seed dataset
        _repoMock.Setup(r => r.BulkInsertAsync(It.IsAny<IReadOnlyList<IncidentEvent>>(), default))
                 .ReturnsAsync((0, 32));

        var events = Enumerable.Range(0, 32).Select(_ => ValidDto()).ToList();
        var result = await _sut.IngestAsync(events);

        Assert.Equal(0, result.Ingested);
        Assert.Equal(32, result.DuplicatesDropped);
    }

    [Fact]
    public async Task IngestAsync_TimestampNormalizedToUtc()
    {
        _repoMock.Setup(r => r.BulkInsertAsync(It.IsAny<IReadOnlyList<IncidentEvent>>(), default))
                 .ReturnsAsync((1, 0));

        var dto = ValidDto();
        dto.Timestamp = "2024-03-15T16:03:00+02:00"; // UTC+2 offset

        await _sut.IngestAsync([dto]);

        _repoMock.Verify(r => r.BulkInsertAsync(
            It.Is<IReadOnlyList<IncidentEvent>>(list =>
                list[0].Timestamp == new DateTime(2024, 3, 15, 14, 3, 0, DateTimeKind.Utc)),
            default));
    }

    [Fact]
    public async Task IngestAsync_MixedBatch_ReturnsCorrectCounts()
    {
        _repoMock.Setup(r => r.BulkInsertAsync(It.IsAny<IReadOnlyList<IncidentEvent>>(), default))
                 .ReturnsAsync((3, 2));

        var events = Enumerable.Range(0, 5).Select(_ => ValidDto()).ToList();
        var result = await _sut.IngestAsync(events);

        Assert.Equal(3, result.Ingested);
        Assert.Equal(2, result.DuplicatesDropped);
    }

    private static IngestEventDto ValidDto() => new()
    {
        Timestamp = "2024-03-15T14:03:00Z",
        Source = "logs",
        Service = "payment-api",
        Type = "info",
        Message = "Health check passed.",
        Anomaly = false
    };
}
