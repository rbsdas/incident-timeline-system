using IncidentTimeline.Core.Models;
using IncidentTimeline.Reconstruction.Dtos;
using IncidentTimeline.Reconstruction.Repositories;
using IncidentTimeline.Reconstruction.Services;
using IncidentTimeline.Sanitization.Models;
using IncidentTimeline.Sanitization.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace IncidentTimeline.Reconstruction.Tests;

public class ReconstructionServiceTests
{
    private readonly Mock<IEventQueryRepository> _eventRepo = new();
    private readonly Mock<IIncidentRepository> _incidentRepo = new();
    private readonly Mock<ISanitizationService> _sanitization = new();
    private readonly Mock<IIncidentContextRetriever> _contextRetriever = new();
    private readonly Mock<IIncidentAIService> _aiService = new();
    private readonly ReconstructionService _sut;

    public ReconstructionServiceTests()
    {
        _incidentRepo
            .Setup(r => r.UpsertAsync(It.IsAny<Incident>(), default))
            .Returns(Task.CompletedTask);

        _sanitization
            .Setup(s => s.Sanitize(It.IsAny<ReconstructedTimeline>()))
            .Returns((ReconstructedTimeline t) => new SanitizedTimeline
            {
                IncidentId = t.IncidentId,
                WindowStart = t.WindowStart,
                WindowEnd = t.WindowEnd,
                Services = t.Services,
                Events = t.Events
            });

        _contextRetriever
            .Setup(c => c.GetRelevantContextAsync(It.IsAny<SanitizedTimeline>(), default))
            .ReturnsAsync([]);

        _aiService
            .Setup(a => a.AnalyzeAsync(It.IsAny<SanitizedTimeline>(), It.IsAny<IEnumerable<ReferenceIncident>>(), default))
            .ReturnsAsync(new AIResult { Mode = AIMode.Confident, Summary = "test summary" });

        _sut = new ReconstructionService(
            _eventRepo.Object, _incidentRepo.Object, _sanitization.Object, _contextRetriever.Object,
            _aiService.Object, NullLogger<ReconstructionService>.Instance);
    }

    // ── ReconstructAsync ─────────────────────────────────────────────────────

    [Fact]
    public async Task ReconstructAsync_ReturnsEventsInChronologicalOrder()
    {
        var t1 = Utc(14, 3, 0);
        var t2 = Utc(14, 5, 0);
        var t3 = Utc(14, 7, 0);

        _eventRepo
            .Setup(r => r.GetByWindowAsync(It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<IReadOnlyList<string>?>(), default))
            .ReturnsAsync([Event(t1), Event(t2), Event(t3)]);

        var result = await _sut.ReconstructAsync(Request("14:00", "15:00"));

        Assert.Equal(t1, result.Timeline[0].Timestamp);
        Assert.Equal(t2, result.Timeline[1].Timestamp);
        Assert.Equal(t3, result.Timeline[2].Timestamp);
    }

    [Fact]
    public async Task ReconstructAsync_PassesInclusiveWindowBoundariesToRepository()
    {
        var from = new DateTime(2026, 3, 15, 14, 0, 0, DateTimeKind.Utc);
        var to = new DateTime(2026, 3, 15, 15, 0, 0, DateTimeKind.Utc);
        _eventRepo
            .Setup(r => r.GetByWindowAsync(from, to, null, default))
            .ReturnsAsync([])
            .Verifiable();

        await _sut.ReconstructAsync(new ReconstructRequest
        {
            Window = new ReconstructWindowDto
            {
                Start = "2026-03-15T14:00:00Z",
                End = "2026-03-15T15:00:00Z"
            }
        });

        _eventRepo.Verify(r => r.GetByWindowAsync(from, to, null, default), Times.Once);
    }

    [Fact]
    public async Task ReconstructAsync_MultiServiceEvents_InterleavedCorrectly()
    {
        var t1 = Utc(14, 3, 0);
        var t2 = Utc(14, 4, 0);
        var t3 = Utc(14, 5, 0);

        // Repository returns already-sorted mix of two services
        _eventRepo
            .Setup(r => r.GetByWindowAsync(It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<IReadOnlyList<string>?>(), default))
            .ReturnsAsync([
                Event(t1, service: "payment-api"),
                Event(t2, service: "order-processor"),
                Event(t3, service: "payment-api")
            ]);

        var result = await _sut.ReconstructAsync(Request("14:00", "15:00"));

        Assert.Equal(3, result.Timeline.Count);
        Assert.Equal("payment-api",    result.Timeline[0].Service);
        Assert.Equal("order-processor", result.Timeline[1].Service);
        Assert.Equal("payment-api",    result.Timeline[2].Service);
    }

    [Fact]
    public async Task ReconstructAsync_NoIncidentId_GeneratesNewIncidentId()
    {
        _eventRepo
            .Setup(r => r.GetByWindowAsync(It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<IReadOnlyList<string>?>(), default))
            .ReturnsAsync([]);

        var result = await _sut.ReconstructAsync(Request("14:00", "15:00"));

        Assert.False(string.IsNullOrWhiteSpace(result.IncidentId));
    }

    [Fact]
    public async Task ReconstructAsync_NoIncidentId_TwoCallsProduceDifferentIds()
    {
        _eventRepo
            .Setup(r => r.GetByWindowAsync(It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<IReadOnlyList<string>?>(), default))
            .ReturnsAsync([]);

        var r1 = await _sut.ReconstructAsync(Request("14:00", "15:00"));
        var r2 = await _sut.ReconstructAsync(Request("14:00", "15:00"));

        Assert.NotEqual(r1.IncidentId, r2.IncidentId);
    }

    [Fact]
    public async Task ReconstructAsync_IncidentIdProvided_ReturnsSameId()
    {
        const string id = "existing-incident-001";
        _incidentRepo
            .Setup(r => r.GetByIncidentIdAsync(id, default))
            .ReturnsAsync(ExistingIncident(id));
        _eventRepo
            .Setup(r => r.GetByWindowAsync(It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<IReadOnlyList<string>?>(), default))
            .ReturnsAsync([]);

        var result = await _sut.ReconstructAsync(Request("14:00", "15:00", incidentId: id));

        Assert.Equal(id, result.IncidentId);
    }

    [Fact]
    public async Task ReconstructAsync_NonexistentIncidentId_ReturnsNullAndDoesNotCreateRecord()
    {
        const string id = "nonexistent-incident-001";
        _incidentRepo
            .Setup(r => r.GetByIncidentIdAsync(id, default))
            .ReturnsAsync((Incident?)null);

        var result = await _sut.ReconstructAsync(Request("14:00", "15:00", incidentId: id));

        Assert.Null(result);
        _eventRepo.Verify(r => r.GetByWindowAsync(
            It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<IReadOnlyList<string>?>(), default), Times.Never);
        _incidentRepo.Verify(r => r.UpsertAsync(It.IsAny<Incident>(), default), Times.Never);
    }

    [Fact]
    public async Task ReconstructAsync_IncidentIdProvided_UpsertsWithNewWindow()
    {
        const string id = "existing-incident-001";
        var newFrom = new DateTime(2026, 3, 15, 13, 0, 0, DateTimeKind.Utc);
        var newTo = new DateTime(2026, 3, 15, 16, 0, 0, DateTimeKind.Utc);

        _incidentRepo
            .Setup(r => r.GetByIncidentIdAsync(id, default))
            .ReturnsAsync(ExistingIncident(id, windowFrom: Utc(14, 0, 0), windowTo: Utc(15, 0, 0)));
        _eventRepo
            .Setup(r => r.GetByWindowAsync(newFrom, newTo, null, default))
            .ReturnsAsync([])
            .Verifiable();
        _incidentRepo
            .Setup(r => r.UpsertAsync(It.Is<Incident>(i => i.Window.From == newFrom && i.Window.To == newTo), default))
            .Returns(Task.CompletedTask)
            .Verifiable();

        await _sut.ReconstructAsync(new ReconstructRequest
        {
            IncidentId = id,
            Window = new ReconstructWindowDto
            {
                Start = "2026-03-15T13:00:00Z",
                End = "2026-03-15T16:00:00Z"
            }
        });

        _eventRepo.Verify(r => r.GetByWindowAsync(newFrom, newTo, null, default), Times.Once);
        _incidentRepo.Verify(r => r.UpsertAsync(It.Is<Incident>(i => i.Window.From == newFrom && i.Window.To == newTo), default), Times.Once);
    }

    [Fact]
    public async Task ReconstructAsync_ExistingIncident_PreservesCreatedAt()
    {
        const string id = "existing-incident-001";
        var originalCreatedAt = new DateTime(2026, 3, 15, 10, 0, 0, DateTimeKind.Utc);

        _incidentRepo
            .Setup(r => r.GetByIncidentIdAsync(id, default))
            .ReturnsAsync(ExistingIncident(id, createdAt: originalCreatedAt));
        _eventRepo
            .Setup(r => r.GetByWindowAsync(It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<IReadOnlyList<string>?>(), default))
            .ReturnsAsync([]);

        var result = await _sut.ReconstructAsync(Request("14:00", "15:00", incidentId: id));

        Assert.Equal(originalCreatedAt, result.CreatedAt);
    }

    [Fact]
    public async Task ReconstructAsync_NewIncident_CreatedAtEqualsUpdatedAt()
    {
        _eventRepo
            .Setup(r => r.GetByWindowAsync(It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<IReadOnlyList<string>?>(), default))
            .ReturnsAsync([]);

        var before = DateTime.UtcNow;
        var result = await _sut.ReconstructAsync(Request("14:00", "15:00"));

        Assert.Equal(result.CreatedAt, result.UpdatedAt);
        Assert.True(result.CreatedAt >= before);
    }

    [Fact]
    public async Task ReconstructAsync_AnomalyCount_OnlyCountsAnomalyTrue_NotNull()
    {
        _eventRepo
            .Setup(r => r.GetByWindowAsync(It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<IReadOnlyList<string>?>(), default))
            .ReturnsAsync([
                Event(Utc(14, 3, 0), anomaly: true),
                Event(Utc(14, 4, 0), anomaly: null),
                Event(Utc(14, 5, 0), anomaly: false),
                Event(Utc(14, 6, 0), anomaly: true)
            ]);

        var result = await _sut.ReconstructAsync(Request("14:00", "15:00"));

        Assert.Equal(4, result.EventCount);
        Assert.Equal(2, result.AnomalyCount);
    }

    [Fact]
    public async Task ReconstructAsync_ServicesProvided_PassedToRepository()
    {
        var services = new List<string> { "payment-api", "order-processor" };
        _eventRepo
            .Setup(r => r.GetByWindowAsync(
                It.IsAny<DateTime>(),
                It.IsAny<DateTime>(),
                It.Is<IReadOnlyList<string>?>(s => s != null && s.SequenceEqual(services)),
                default))
            .ReturnsAsync([])
            .Verifiable();

        await _sut.ReconstructAsync(new ReconstructRequest
        {
            Window = new ReconstructWindowDto { Start = "2026-03-15T14:00:00Z", End = "2026-03-15T15:00:00Z" },
            Services = services
        });

        _eventRepo.Verify(r => r.GetByWindowAsync(
            It.IsAny<DateTime>(),
            It.IsAny<DateTime>(),
            It.Is<IReadOnlyList<string>?>(s => s != null && s.SequenceEqual(services)),
            default), Times.Once);
    }

    [Fact]
    public async Task ReconstructAsync_EmptyServices_PassesNullServiceFilterToRepository()
    {
        _eventRepo
            .Setup(r => r.GetByWindowAsync(It.IsAny<DateTime>(), It.IsAny<DateTime>(), null, default))
            .ReturnsAsync([])
            .Verifiable();

        await _sut.ReconstructAsync(new ReconstructRequest
        {
            Window = new ReconstructWindowDto { Start = "2026-03-15T14:00:00Z", End = "2026-03-15T15:00:00Z" },
            Services = []
        });

        _eventRepo.Verify(r => r.GetByWindowAsync(It.IsAny<DateTime>(), It.IsAny<DateTime>(), null, default), Times.Once);
    }

    [Fact]
    public async Task ReconstructAsync_TimelineCountMatchesEventCount()
    {
        _eventRepo
            .Setup(r => r.GetByWindowAsync(It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<IReadOnlyList<string>?>(), default))
            .ReturnsAsync([Event(Utc(14, 3, 0)), Event(Utc(14, 4, 0)), Event(Utc(14, 5, 0))]);

        var result = await _sut.ReconstructAsync(Request("14:00", "15:00"));

        Assert.Equal(result.EventCount, result.Timeline.Count);
    }

    // ── AI integration ───────────────────────────────────────────────────────

    [Fact]
    public async Task ReconstructAsync_PopulatesAiFromAIService()
    {
        var aiResult = new AIResult { Mode = AIMode.Confident, Summary = "root cause summary" };
        _aiService
            .Setup(a => a.AnalyzeAsync(It.IsAny<SanitizedTimeline>(), It.IsAny<IEnumerable<ReferenceIncident>>(), default))
            .ReturnsAsync(aiResult);
        _eventRepo
            .Setup(r => r.GetByWindowAsync(It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<IReadOnlyList<string>?>(), default))
            .ReturnsAsync([]);

        var result = await _sut.ReconstructAsync(Request("14:00", "15:00"));

        Assert.Same(aiResult, result.Ai);
        _incidentRepo.Verify(r => r.UpsertAsync(It.Is<Incident>(i => ReferenceEquals(i.Ai, aiResult)), default), Times.Once);
    }

    [Fact]
    public async Task ReconstructAsync_AIServiceReturnsUnavailable_StillPersistsIncident()
    {
        var unavailable = new AIResult { Mode = AIMode.Unavailable, Reason = "timed out" };
        _aiService
            .Setup(a => a.AnalyzeAsync(It.IsAny<SanitizedTimeline>(), It.IsAny<IEnumerable<ReferenceIncident>>(), default))
            .ReturnsAsync(unavailable);
        _eventRepo
            .Setup(r => r.GetByWindowAsync(It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<IReadOnlyList<string>?>(), default))
            .ReturnsAsync([]);

        var result = await _sut.ReconstructAsync(Request("14:00", "15:00"));

        Assert.NotNull(result);
        Assert.Equal(AIMode.Unavailable, result.Ai?.Mode);
        _incidentRepo.Verify(r => r.UpsertAsync(It.IsAny<Incident>(), default), Times.Once);
    }

    [Fact]
    public async Task ReconstructAsync_RetrievedContext_IsThreadedThroughToAIService()
    {
        // Proves the context IIncidentContextRetriever returns actually reaches AnalyzeAsync,
        // not just that the constructor wires up without crashing (It.IsAny<> setups elsewhere
        // in this file don't catch a bug that drops the retrieved context and passes [] instead).
        var retrievedContext = new List<ReferenceIncident>
        {
            new() { IncidentId = "INC-1001", Summary = "A similar past incident.", Similarity = 0.8 }
        };
        _contextRetriever
            .Setup(c => c.GetRelevantContextAsync(It.IsAny<SanitizedTimeline>(), default))
            .ReturnsAsync(retrievedContext);
        _eventRepo
            .Setup(r => r.GetByWindowAsync(It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<IReadOnlyList<string>?>(), default))
            .ReturnsAsync([]);

        await _sut.ReconstructAsync(Request("14:00", "15:00"));

        _aiService.Verify(a => a.AnalyzeAsync(
            It.IsAny<SanitizedTimeline>(),
            It.Is<IEnumerable<ReferenceIncident>>(c => c.SequenceEqual(retrievedContext)),
            default), Times.Once);
    }

    [Fact]
    public async Task ReconstructAsync_ContextRetrieverThrows_DegradesToEmptyContextAndStillSucceeds()
    {
        // IIncidentContextRetriever is documented as never-throws; this is the defensive backstop
        // in AttemptConfidentAnalysisAsync for a future implementation that violates the contract
        // (e.g. VectorIncidentContextRetriever's real network call at Scaling Phase 1) — a
        // retrieval failure must degrade to empty context, not fail the whole reconstruct.
        _contextRetriever
            .Setup(c => c.GetRelevantContextAsync(It.IsAny<SanitizedTimeline>(), default))
            .ThrowsAsync(new InvalidOperationException("simulated retriever failure"));
        _eventRepo
            .Setup(r => r.GetByWindowAsync(It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<IReadOnlyList<string>?>(), default))
            .ReturnsAsync([]);

        var result = await _sut.ReconstructAsync(Request("14:00", "15:00"));

        Assert.NotNull(result);
        _aiService.Verify(a => a.AnalyzeAsync(
            It.IsAny<SanitizedTimeline>(),
            It.Is<IEnumerable<ReferenceIncident>>(c => !c.Any()),
            default), Times.Once);
    }

    // ── GetIncidentAsync ──────────────────────────────────────────────────────

    [Fact]
    public async Task GetIncidentAsync_ReturnsStoredAiWithoutReinvokingAIService()
    {
        var storedAi = new AIResult { Mode = AIMode.Confident, Summary = "previously computed" };
        var existing = ExistingIncident("inc-001");
        existing.Ai = storedAi;
        _incidentRepo
            .Setup(r => r.GetByIncidentIdAsync("inc-001", default))
            .ReturnsAsync(existing);
        _eventRepo
            .Setup(r => r.GetByWindowAsync(It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<IReadOnlyList<string>?>(), default))
            .ReturnsAsync([]);

        var result = await _sut.GetIncidentAsync("inc-001");

        Assert.NotNull(result);
        Assert.Same(storedAi, result.Ai);
        _aiService.Verify(a => a.AnalyzeAsync(It.IsAny<SanitizedTimeline>(), It.IsAny<IEnumerable<ReferenceIncident>>(), default), Times.Never);
    }

    // ── GetEventsForIncidentAsync ─────────────────────────────────────────────

    [Fact]
    public async Task GetEventsForIncidentAsync_UnknownIncidentId_ReturnsNull()
    {
        _incidentRepo
            .Setup(r => r.GetByIncidentIdAsync("unknown-id", default))
            .ReturnsAsync((Incident?)null);

        var result = await _sut.GetEventsForIncidentAsync("unknown-id", null, null);

        Assert.Null(result);
    }

    [Fact]
    public async Task GetEventsForIncidentAsync_UsesStoredWindowFromIncident()
    {
        // Key invariant: after a window update the GET endpoint uses the NEW stored window, not the original.
        var updatedFrom = new DateTime(2026, 3, 15, 13, 0, 0, DateTimeKind.Utc);
        var updatedTo = new DateTime(2026, 3, 15, 16, 0, 0, DateTimeKind.Utc);

        _incidentRepo
            .Setup(r => r.GetByIncidentIdAsync("inc-001", default))
            .ReturnsAsync(ExistingIncident("inc-001", windowFrom: updatedFrom, windowTo: updatedTo));

        _eventRepo
            .Setup(r => r.GetByWindowAsync(updatedFrom, updatedTo, null, default))
            .ReturnsAsync([])
            .Verifiable();

        await _sut.GetEventsForIncidentAsync("inc-001", null, null);

        _eventRepo.Verify(r => r.GetByWindowAsync(updatedFrom, updatedTo, null, default), Times.Once);
    }

    [Fact]
    public async Task GetEventsForIncidentAsync_TypeFilter_ReturnsOnlyMatchingType()
    {
        _incidentRepo
            .Setup(r => r.GetByIncidentIdAsync("inc-001", default))
            .ReturnsAsync(ExistingIncident("inc-001"));

        _eventRepo
            .Setup(r => r.GetByWindowAsync(It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<IReadOnlyList<string>?>(), default))
            .ReturnsAsync([
                Event(Utc(14, 3, 0), type: "error"),
                Event(Utc(14, 4, 0), type: "info"),
                Event(Utc(14, 5, 0), type: "error")
            ]);

        var result = await _sut.GetEventsForIncidentAsync("inc-001", "error", null);

        Assert.NotNull(result);
        Assert.Equal(2, result.Total);
        Assert.All(result.Events, e => Assert.Equal("error", e.Type));
    }

    [Fact]
    public async Task GetEventsForIncidentAsync_TypeFilter_IsCaseInsensitive()
    {
        _incidentRepo
            .Setup(r => r.GetByIncidentIdAsync("inc-001", default))
            .ReturnsAsync(ExistingIncident("inc-001"));

        _eventRepo
            .Setup(r => r.GetByWindowAsync(It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<IReadOnlyList<string>?>(), default))
            .ReturnsAsync([
                Event(Utc(14, 3, 0), type: "error"),
                Event(Utc(14, 4, 0), type: "info")
            ]);

        var result = await _sut.GetEventsForIncidentAsync("inc-001", "ERROR", null);

        Assert.NotNull(result);
        Assert.Equal(1, result.Total);
    }

    [Fact]
    public async Task GetEventsForIncidentAsync_AnomalyFilter_ReturnsOnlyAnomalousEvents()
    {
        _incidentRepo
            .Setup(r => r.GetByIncidentIdAsync("inc-001", default))
            .ReturnsAsync(ExistingIncident("inc-001"));

        _eventRepo
            .Setup(r => r.GetByWindowAsync(It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<IReadOnlyList<string>?>(), default))
            .ReturnsAsync([
                Event(Utc(14, 3, 0), anomaly: true),
                Event(Utc(14, 4, 0), anomaly: null),
                Event(Utc(14, 5, 0), anomaly: false),
                Event(Utc(14, 6, 0), anomaly: true)
            ]);

        var result = await _sut.GetEventsForIncidentAsync("inc-001", null, true);

        Assert.NotNull(result);
        Assert.Equal(2, result.Total);
        Assert.All(result.Events, e => Assert.True(e.Anomaly));
    }

    [Fact]
    public async Task GetEventsForIncidentAsync_NoFilters_ReturnsAllEvents()
    {
        _incidentRepo
            .Setup(r => r.GetByIncidentIdAsync("inc-001", default))
            .ReturnsAsync(ExistingIncident("inc-001"));

        _eventRepo
            .Setup(r => r.GetByWindowAsync(It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<IReadOnlyList<string>?>(), default))
            .ReturnsAsync([Event(Utc(14, 3, 0)), Event(Utc(14, 4, 0)), Event(Utc(14, 5, 0))]);

        var result = await _sut.GetEventsForIncidentAsync("inc-001", null, null);

        Assert.NotNull(result);
        Assert.Equal(3, result.Total);
    }

    [Fact]
    public async Task GetEventsForIncidentAsync_IncidentHasServiceFilter_PassesServicesToRepository()
    {
        var services = new List<string> { "payment-api" };
        _incidentRepo
            .Setup(r => r.GetByIncidentIdAsync("inc-001", default))
            .ReturnsAsync(ExistingIncident("inc-001", services: services));

        _eventRepo
            .Setup(r => r.GetByWindowAsync(
                It.IsAny<DateTime>(),
                It.IsAny<DateTime>(),
                It.Is<IReadOnlyList<string>?>(s => s != null && s.SequenceEqual(services)),
                default))
            .ReturnsAsync([])
            .Verifiable();

        await _sut.GetEventsForIncidentAsync("inc-001", null, null);

        _eventRepo.Verify(r => r.GetByWindowAsync(
            It.IsAny<DateTime>(),
            It.IsAny<DateTime>(),
            It.Is<IReadOnlyList<string>?>(s => s != null && s.SequenceEqual(services)),
            default), Times.Once);
    }

    // ── Helpers ───────────────────────────────────────────────────────────────

    private static DateTime Utc(int hour, int minute, int second) =>
        new(2026, 3, 15, hour, minute, second, DateTimeKind.Utc);

    private static IncidentEvent Event(
        DateTime timestamp,
        string service = "payment-api",
        string type = "info",
        bool? anomaly = null) => new()
    {
        Timestamp = timestamp,
        Source = "logs",
        Service = service,
        Type = type,
        Message = "test event",
        IngestedAt = DateTime.UtcNow,
        Anomaly = anomaly
    };

    private static ReconstructRequest Request(
        string fromTime,
        string toTime,
        string? incidentId = null) => new()
    {
        IncidentId = incidentId,
        Window = new ReconstructWindowDto
        {
            Start = $"2026-03-15T{fromTime}:00Z",
            End = $"2026-03-15T{toTime}:00Z"
        }
    };

    private static Incident ExistingIncident(
        string incidentId,
        DateTime? windowFrom = null,
        DateTime? windowTo = null,
        DateTime? createdAt = null,
        List<string>? services = null) => new()
    {
        Id = "6789abcdef1234567890abcd",
        IncidentId = incidentId,
        Window = new IncidentWindow
        {
            From = windowFrom ?? new DateTime(2026, 3, 15, 14, 0, 0, DateTimeKind.Utc),
            To = windowTo ?? new DateTime(2026, 3, 15, 15, 0, 0, DateTimeKind.Utc)
        },
        Services = services ?? [],
        EventCount = 0,
        AnomalyCount = 0,
        CreatedAt = createdAt ?? new DateTime(2026, 3, 15, 13, 0, 0, DateTimeKind.Utc),
        UpdatedAt = new DateTime(2026, 3, 15, 13, 0, 0, DateTimeKind.Utc)
    };
}
