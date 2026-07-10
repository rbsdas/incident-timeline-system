using IncidentTimeline.Core.Models;
using IncidentTimeline.Core.Services;
using IncidentTimeline.Ingestion.Configuration;
using IncidentTimeline.Ingestion.Dtos;
using IncidentTimeline.Ingestion.Exceptions;
using IncidentTimeline.Ingestion.Repositories;
using IncidentTimeline.Ingestion.Services;
using Microsoft.Extensions.Options;
using Moq;

namespace IncidentTimeline.Ingestion.Tests;

public class IngestionServiceTests
{
    private readonly Mock<IEventRepository> _repoMock = new();
    private readonly Mock<INormalizationService> _normalizationMock = new();
    private readonly IngestionService _sut;

    public IngestionServiceTests()
    {
        _normalizationMock
            .Setup(n => n.NormalizeAll(It.IsAny<IReadOnlyList<IncidentEvent>>()))
            .Returns<IReadOnlyList<IncidentEvent>>(e => e);
        _sut = new IngestionService(
            _repoMock.Object,
            _normalizationMock.Object,
            Options.Create(new IngestionSettings()));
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
    public async Task IngestAsync_DelegatesToNormalizationService()
    {
        _repoMock.Setup(r => r.BulkInsertAsync(It.IsAny<IReadOnlyList<IncidentEvent>>(), default))
                 .ReturnsAsync((1, 0));

        await _sut.IngestAsync([ValidDto()]);

        _normalizationMock.Verify(
            n => n.NormalizeAll(It.IsAny<IReadOnlyList<IncidentEvent>>()),
            Times.Once);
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

    [Fact]
    public async Task IngestAsync_BatchOverMaxItems_ThrowsMaxItemsExceededException()
    {
        var events = Enumerable.Range(0, 1001).Select(_ => ValidDto()).ToList();

        var ex = await Assert.ThrowsAsync<MaxItemsExceededException>(() => _sut.IngestAsync(events));

        Assert.Equal(1001, ex.Count);
        Assert.Equal(1000, ex.MaxItems);
        _repoMock.Verify(
            r => r.BulkInsertAsync(It.IsAny<IReadOnlyList<IncidentEvent>>(), default),
            Times.Never);
    }

    [Fact]
    public async Task IngestAsync_BatchAtMaxItems_IsAccepted()
    {
        _repoMock.Setup(r => r.BulkInsertAsync(It.IsAny<IReadOnlyList<IncidentEvent>>(), default))
                 .ReturnsAsync((1000, 0));

        var events = Enumerable.Range(0, 1000).Select(_ => ValidDto()).ToList();
        var result = await _sut.IngestAsync(events);

        Assert.Equal(1000, result.Ingested);
    }

    [Fact]
    public async Task IngestAsync_MaxItemsConfiguredLower_SmallerBatchRejected()
    {
        var sut = new IngestionService(
            _repoMock.Object,
            _normalizationMock.Object,
            Options.Create(new IngestionSettings { MaxItems = 5 }));

        var events = Enumerable.Range(0, 6).Select(_ => ValidDto()).ToList();

        var ex = await Assert.ThrowsAsync<MaxItemsExceededException>(() => sut.IngestAsync(events));

        Assert.Equal(6, ex.Count);
        Assert.Equal(5, ex.MaxItems);
    }

    private static IngestEventDto ValidDto() => new()
    {
        Timestamp = "2026-03-15T14:03:00Z",
        Source = "logs",
        Service = "payment-api",
        Type = "info",
        Message = "Health check passed.",
        Anomaly = false
    };
}
