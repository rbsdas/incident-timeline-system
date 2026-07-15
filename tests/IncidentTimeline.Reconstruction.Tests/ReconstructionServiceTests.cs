using System.Text.Json;
using IncidentTimeline.Core.Models;
using IncidentTimeline.Reconstruction.Configuration;
using IncidentTimeline.Reconstruction.Dtos;
using IncidentTimeline.Reconstruction.Repositories;
using IncidentTimeline.Reconstruction.Services;
using IncidentTimeline.Sanitization.Models;
using IncidentTimeline.Sanitization.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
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

        _sut = BuildSut();
    }

    // Default gate settings unless a test needs to isolate one threshold or exercise
    // custom values (see "Dual-mode gate" region below).
    private ReconstructionService BuildSut(ConfidentModeGateSettings? gateSettings = null) =>
        new(
            _eventRepo.Object, _incidentRepo.Object, _sanitization.Object, _contextRetriever.Object,
            _aiService.Object, Options.Create(gateSettings ?? new ConfidentModeGateSettings()),
            NullLogger<ReconstructionService>.Instance);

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

    [Fact]
    public async Task ReconstructAsync_UpdateOmitsMetadataFields_PreservesExistingSeverityNotesDiscoveredBy()
    {
        // Regression: ReconstructAsync's update path used to overwrite DiscoveredBy/
        // Severity/Notes unconditionally from the request, wiping them to null whenever
        // an update call omitted them (e.g. a window-only widen). This is exactly the
        // scenario a PATCH-set value could get silently clobbered by.
        const string id = "existing-incident-001";
        _incidentRepo
            .Setup(r => r.GetByIncidentIdAsync(id, default))
            .ReturnsAsync(ExistingIncident(id, severity: "high", notes: "original notes", discoveredBy: "alice"));
        _eventRepo
            .Setup(r => r.GetByWindowAsync(It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<IReadOnlyList<string>?>(), default))
            .ReturnsAsync([]);

        var result = await _sut.ReconstructAsync(Request("14:00", "15:00", incidentId: id));

        Assert.Equal("high", result.Severity);
        Assert.Equal("original notes", result.Notes);
        Assert.Equal("alice", result.DiscoveredBy);
    }

    [Fact]
    public async Task ReconstructAsync_UpdateProvidesNewMetadataFields_OverwritesExisting()
    {
        const string id = "existing-incident-001";
        _incidentRepo
            .Setup(r => r.GetByIncidentIdAsync(id, default))
            .ReturnsAsync(ExistingIncident(id, severity: "low", notes: "old", discoveredBy: "bob"));
        _eventRepo
            .Setup(r => r.GetByWindowAsync(It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<IReadOnlyList<string>?>(), default))
            .ReturnsAsync([]);

        var result = await _sut.ReconstructAsync(new ReconstructRequest
        {
            IncidentId = id,
            Window = new ReconstructWindowDto { Start = "2026-03-15T14:00:00Z", End = "2026-03-15T15:00:00Z" },
            Severity = "critical",
            Notes = "new notes",
            DiscoveredBy = "carol"
        });

        Assert.Equal("critical", result.Severity);
        Assert.Equal("new notes", result.Notes);
        Assert.Equal("carol", result.DiscoveredBy);
    }

    [Fact]
    public async Task ReconstructAsync_NewIncident_MetadataFieldsAbsent_StayNull()
    {
        _eventRepo
            .Setup(r => r.GetByWindowAsync(It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<IReadOnlyList<string>?>(), default))
            .ReturnsAsync([]);

        var result = await _sut.ReconstructAsync(Request("14:00", "15:00"));

        Assert.Null(result.Severity);
        Assert.Null(result.Notes);
        Assert.Null(result.DiscoveredBy);
    }

    [Fact]
    public async Task ReconstructAsync_ResponseReflectsPersistedMergedValues_NotRawRequestValues()
    {
        // The response used to echo raw request.Severity (null, since this update omits
        // it) instead of the persisted, merged value — a second bug alongside the
        // overwrite bug above. This proves the response tracks what was actually stored.
        const string id = "existing-incident-001";
        _incidentRepo
            .Setup(r => r.GetByIncidentIdAsync(id, default))
            .ReturnsAsync(ExistingIncident(id, severity: "high"));
        _eventRepo
            .Setup(r => r.GetByWindowAsync(It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<IReadOnlyList<string>?>(), default))
            .ReturnsAsync([]);

        var result = await _sut.ReconstructAsync(Request("14:00", "15:00", incidentId: id));

        Assert.Equal("high", result.Severity);
        _incidentRepo.Verify(r => r.UpsertAsync(It.Is<Incident>(i => i.Severity == "high"), default), Times.Once);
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
            .ReturnsAsync(ConfidentEvents());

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
            .ReturnsAsync(ConfidentEvents());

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
            .ReturnsAsync(ConfidentEvents());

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
            .ReturnsAsync(ConfidentEvents());

        var result = await _sut.ReconstructAsync(Request("14:00", "15:00"));

        Assert.NotNull(result);
        _aiService.Verify(a => a.AnalyzeAsync(
            It.IsAny<SanitizedTimeline>(),
            It.Is<IEnumerable<ReferenceIncident>>(c => !c.Any()),
            default), Times.Once);
    }

    // ── Dual-mode gate ───────────────────────────────────────────────────────

    [Fact]
    public async Task ReconstructAsync_GateAllThresholdsMet_CallsAiServiceAndContextRetriever()
    {
        _eventRepo
            .Setup(r => r.GetByWindowAsync(It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<IReadOnlyList<string>?>(), default))
            .ReturnsAsync(ConfidentEvents());

        var result = await _sut.ReconstructAsync(Request("14:00", "15:00"));

        Assert.Equal(AIMode.Confident, result.Ai?.Mode);
        _aiService.Verify(a => a.AnalyzeAsync(It.IsAny<SanitizedTimeline>(), It.IsAny<IEnumerable<ReferenceIncident>>(), default), Times.Once);
        _contextRetriever.Verify(c => c.GetRelevantContextAsync(It.IsAny<SanitizedTimeline>(), default), Times.Once);
    }

    [Fact]
    public async Task ReconstructAsync_GateFailsDeploymentThreshold_ProducesHumbleAndSkipsAiAndContext()
    {
        // 15 events, 2 distinct sources, none of them "deployment" — isolates the
        // deployment-count threshold while leaving event count and source diversity
        // passing on their own.
        var events = Enumerable.Range(0, 15)
            .Select(i => Event(Utc(14, 0, i), source: i % 2 == 0 ? "logs" : "queue"))
            .ToList();
        _eventRepo
            .Setup(r => r.GetByWindowAsync(It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<IReadOnlyList<string>?>(), default))
            .ReturnsAsync(events);

        var result = await _sut.ReconstructAsync(Request("14:00", "15:00"));

        Assert.Equal(AIMode.Humble, result.Ai?.Mode);
        // Sole failure is already-capitalized ("No deployment...") — the MissingSignal[0]
        // capitalization transform is a no-op on this phrase specifically. See the
        // event-count/source-diversity/correlation-window tests below for the branch
        // where the transform actually flips a lowercase first letter.
        Assert.Equal(
            "Signal quality below the confident-mode threshold: no deployment events (minimum 1).",
            result.Ai!.Reason);
        Assert.Equal("No deployment event in window.", result.Ai!.MissingSignal);
        _aiService.Verify(a => a.AnalyzeAsync(It.IsAny<SanitizedTimeline>(), It.IsAny<IEnumerable<ReferenceIncident>>(), default), Times.Never);
        _contextRetriever.Verify(c => c.GetRelevantContextAsync(It.IsAny<SanitizedTimeline>(), default), Times.Never);
    }

    [Fact]
    public async Task ReconstructAsync_GateFailsEventCountThreshold_ProducesHumble()
    {
        // 5 events (below the 15 minimum), 1 deployment + 4 logs, tight window —
        // isolates the event-count threshold.
        var events = Enumerable.Range(0, 5)
            .Select(i => Event(Utc(14, 0, i), source: i == 0 ? "deployment" : "logs"))
            .ToList();
        _eventRepo
            .Setup(r => r.GetByWindowAsync(It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<IReadOnlyList<string>?>(), default))
            .ReturnsAsync(events);

        var result = await _sut.ReconstructAsync(Request("14:00", "15:00"));

        Assert.Equal(AIMode.Humble, result.Ai?.Mode);
        Assert.Equal(
            "Signal quality below the confident-mode threshold: 5 events (minimum 15).",
            result.Ai!.Reason);
        // Sole failure's MissingSignalPhrase starts lowercase ("fewer than...") — this
        // proves the MissingSignal[0] capitalization transform actually flips the case,
        // not just leaves an already-capitalized phrase alone.
        Assert.Equal("Fewer than the required 15 events.", result.Ai!.MissingSignal);
    }

    [Fact]
    public async Task ReconstructAsync_GateFailsSourceDiversityThreshold_ProducesHumble()
    {
        // 15 events, all "deployment" — deployment count and total count both pass,
        // but only 1 distinct source — isolates the source-diversity threshold.
        var events = Enumerable.Range(0, 15)
            .Select(i => Event(Utc(14, 0, i), source: "deployment"))
            .ToList();
        _eventRepo
            .Setup(r => r.GetByWindowAsync(It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<IReadOnlyList<string>?>(), default))
            .ReturnsAsync(events);

        var result = await _sut.ReconstructAsync(Request("14:00", "15:00"));

        Assert.Equal(AIMode.Humble, result.Ai?.Mode);
        Assert.Equal(
            "Signal quality below the confident-mode threshold: only 1 source(s) (minimum 2).",
            result.Ai!.Reason);
        // Sole failure's MissingSignalPhrase starts lowercase — same capitalization-branch
        // proof as the event-count test above, for a different failing condition.
        Assert.Equal("Fewer than the required 2 sources.", result.Ai!.MissingSignal);
    }

    [Fact]
    public async Task ReconstructAsync_GateFailsCorrelationWindowThreshold_ProducesHumble()
    {
        // 15 events, 1 deployment + rest logs (thresholds otherwise satisfied), but
        // spread across 42 minutes — isolates the correlation-window threshold.
        var events = Enumerable.Range(0, 15)
            .Select(i => Event(Utc(14, 0, 0).AddMinutes(i * 3), source: i == 0 ? "deployment" : "logs"))
            .ToList();
        _eventRepo
            .Setup(r => r.GetByWindowAsync(It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<IReadOnlyList<string>?>(), default))
            .ReturnsAsync(events);

        var result = await _sut.ReconstructAsync(Request("14:00", "15:00"));

        Assert.Equal(AIMode.Humble, result.Ai?.Mode);
        Assert.Equal(
            "Signal quality below the confident-mode threshold: event span of 42 minutes (maximum 30).",
            result.Ai!.Reason);
        // Sole failure's MissingSignalPhrase starts lowercase — same capitalization-branch
        // proof as the event-count test above, for a different failing condition.
        Assert.Equal("Event span exceeds the 30-minute correlation window.", result.Ai!.MissingSignal);
    }

    [Fact]
    public async Task ReconstructAsync_GateAllThresholdsFail_MissingSignalListsAllFailedConditions()
    {
        // 2 events, both "logs", 40 minutes apart — fails all four thresholds at once.
        var events = new List<IncidentEvent>
        {
            Event(Utc(14, 0, 0), source: "logs"),
            Event(Utc(14, 40, 0), source: "logs")
        };
        _eventRepo
            .Setup(r => r.GetByWindowAsync(It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<IReadOnlyList<string>?>(), default))
            .ReturnsAsync(events);

        var result = await _sut.ReconstructAsync(Request("14:00", "15:00"));

        Assert.Equal(AIMode.Humble, result.Ai?.Mode);
        var missingSignal = result.Ai!.MissingSignal!;
        Assert.Contains("deployment event", missingSignal);
        Assert.Contains("required 15 events", missingSignal);
        Assert.Contains("required 2 sources", missingSignal);
        Assert.Contains("30-minute correlation window", missingSignal);
        var reason = result.Ai!.Reason!;
        Assert.Contains("no deployment events (minimum 1)", reason);
        Assert.Contains("2 events (minimum 15)", reason);
        Assert.Contains("only 1 source(s) (minimum 2)", reason);
        Assert.Contains("event span of 40 minutes (maximum 30)", reason);
    }

    [Fact]
    public async Task ReconstructAsync_HumbleMode_MostAnomalousEvent_PrefersEarliestAnomalyFlaggedEvent()
    {
        var events = new List<IncidentEvent>
        {
            Event(Utc(14, 0, 0), type: "error"),
            Event(Utc(14, 5, 0), anomaly: true),
            Event(Utc(14, 10, 0), anomaly: true)
        };
        _eventRepo
            .Setup(r => r.GetByWindowAsync(It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<IReadOnlyList<string>?>(), default))
            .ReturnsAsync(events);

        var result = await _sut.ReconstructAsync(Request("14:00", "15:00"));

        Assert.Equal(AIMode.Humble, result.Ai?.Mode);
        Assert.Equal(Utc(14, 5, 0), result.Ai!.MostAnomalousEvent!.Timestamp);
    }

    [Fact]
    public async Task ReconstructAsync_HumbleMode_MostAnomalousEvent_FallsBackToEarliestErrorType_WhenNoAnomalyFlagged()
    {
        var events = new List<IncidentEvent>
        {
            Event(Utc(14, 0, 0), type: "info"),
            Event(Utc(14, 5, 0), type: "error"),
            Event(Utc(14, 10, 0), type: "error")
        };
        _eventRepo
            .Setup(r => r.GetByWindowAsync(It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<IReadOnlyList<string>?>(), default))
            .ReturnsAsync(events);

        var result = await _sut.ReconstructAsync(Request("14:00", "15:00"));

        Assert.Equal(AIMode.Humble, result.Ai?.Mode);
        Assert.Equal(Utc(14, 5, 0), result.Ai!.MostAnomalousEvent!.Timestamp);
    }

    [Fact]
    public async Task ReconstructAsync_HumbleMode_MostAnomalousEvent_NullWhenNeitherAnomalyNorErrorPresent()
    {
        var events = new List<IncidentEvent> { Event(Utc(14, 0, 0), type: "info") };
        _eventRepo
            .Setup(r => r.GetByWindowAsync(It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<IReadOnlyList<string>?>(), default))
            .ReturnsAsync(events);

        var result = await _sut.ReconstructAsync(Request("14:00", "15:00"));

        Assert.Equal(AIMode.Humble, result.Ai?.Mode);
        Assert.Null(result.Ai!.MostAnomalousEvent);
    }

    [Fact]
    public async Task ReconstructAsync_HumbleMode_ReferenceIncidentsStaysNull()
    {
        // The default _contextRetriever setup would return [] anyway; this confirms via
        // the result shape (not just a Times.Never verify) that humble mode never
        // retrieves or echoes context.
        _eventRepo
            .Setup(r => r.GetByWindowAsync(It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<IReadOnlyList<string>?>(), default))
            .ReturnsAsync([Event(Utc(14, 0, 0))]);

        var result = await _sut.ReconstructAsync(Request("14:00", "15:00"));

        Assert.Equal(AIMode.Humble, result.Ai?.Mode);
        Assert.Null(result.Ai!.ReferenceIncidents);
    }

    [Fact]
    public async Task ReconstructAsync_HumbleMode_ConfidentOnlyFieldsStayNull()
    {
        _eventRepo
            .Setup(r => r.GetByWindowAsync(It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<IReadOnlyList<string>?>(), default))
            .ReturnsAsync([Event(Utc(14, 0, 0))]);

        var result = await _sut.ReconstructAsync(Request("14:00", "15:00"));

        Assert.Equal(AIMode.Humble, result.Ai?.Mode);
        Assert.Null(result.Ai!.Summary);
        Assert.Null(result.Ai!.RootCauseHypotheses);
        Assert.Null(result.Ai!.TruncatedEventCount);
    }

    [Fact]
    public async Task ReconstructAsync_HumbleMode_StillPersistsIncidentAndReturnsResponse()
    {
        _eventRepo
            .Setup(r => r.GetByWindowAsync(It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<IReadOnlyList<string>?>(), default))
            .ReturnsAsync([Event(Utc(14, 0, 0))]);

        var result = await _sut.ReconstructAsync(Request("14:00", "15:00"));

        Assert.NotNull(result);
        Assert.Equal(AIMode.Humble, result.Ai?.Mode);
        _incidentRepo.Verify(r => r.UpsertAsync(
            It.Is<Incident>(i => i.Ai!.Mode == AIMode.Humble), default), Times.Once);
    }

    [Fact]
    public async Task ReconstructAsync_GateEvaluatesConfiguredThresholds_NotHardcodedDefaults()
    {
        // 3 plain "logs" events would fail the default MinEventCount=15/MinDeploymentEvents=1/
        // MinSourceDiversity=2 thresholds, but passes here because the gate is configured
        // with lower custom thresholds — proves settings actually come from IOptions<T>.
        var sut = BuildSut(new ConfidentModeGateSettings
        {
            MinDeploymentEvents = 0,
            MinEventCount = 3,
            MinSourceDiversity = 1,
            CorrelationWindowMinutes = 999
        });
        _eventRepo
            .Setup(r => r.GetByWindowAsync(It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<IReadOnlyList<string>?>(), default))
            .ReturnsAsync([Event(Utc(14, 0, 0)), Event(Utc(14, 0, 1)), Event(Utc(14, 0, 2))]);

        var result = await sut.ReconstructAsync(Request("14:00", "15:00"));

        Assert.Equal(AIMode.Confident, result.Ai?.Mode);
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
        Assert.Equal(2, result.EventCount);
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
        Assert.Equal(1, result.EventCount);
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
        Assert.Equal(2, result.EventCount);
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
        Assert.Equal(3, result.EventCount);
    }

    [Fact]
    public async Task GetEventsForIncidentAsync_FilterMatchesNoEvents_ReturnsEmptyResultNotError()
    {
        _incidentRepo
            .Setup(r => r.GetByIncidentIdAsync("inc-001", default))
            .ReturnsAsync(ExistingIncident("inc-001"));

        _eventRepo
            .Setup(r => r.GetByWindowAsync(It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<IReadOnlyList<string>?>(), default))
            .ReturnsAsync([Event(Utc(14, 3, 0), type: "info"), Event(Utc(14, 4, 0), type: "info")]);

        var result = await _sut.GetEventsForIncidentAsync("inc-001", "error", null);

        Assert.NotNull(result);
        Assert.Equal(0, result.EventCount);
        Assert.Empty(result.Events);
    }

    [Fact]
    public async Task GetEventsForIncidentAsync_PopulatesIncidentIdAndFiltersFromArguments()
    {
        // Guards the envelope fields added for the /events contract (api-spec.md,
        // design_document.md) — coverage for these previously existed only at the
        // controller level against a mocked service, which can't catch a regression
        // in how GetEventsForIncidentAsync itself builds IncidentId/Filters.
        _incidentRepo
            .Setup(r => r.GetByIncidentIdAsync("inc-001", default))
            .ReturnsAsync(ExistingIncident("inc-001"));

        _eventRepo
            .Setup(r => r.GetByWindowAsync(It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<IReadOnlyList<string>?>(), default))
            .ReturnsAsync([Event(Utc(14, 3, 0), type: "error", anomaly: true)]);

        var result = await _sut.GetEventsForIncidentAsync("inc-001", "error", true);

        Assert.NotNull(result);
        Assert.Equal("inc-001", result.IncidentId);
        Assert.Equal("error", result.Filters.Type);
        Assert.True(result.Filters.Anomaly);
    }

    [Fact]
    public async Task GetEventsForIncidentAsync_ResponseDoesNotExposeDetailField()
    {
        // IncidentEvent.Detail is a domain-only field (raw stack traces / extended
        // payloads — see CLAUDE.md's message-field rule) that must never reach the
        // wire. EventDetailDto has no Detail property, so this pins that exclusion
        // down with a real assertion rather than leaving it as an implicit property
        // of "the DTO doesn't declare the field" — a future copy-paste addition of
        // Detail onto EventDetailDto would be caught here.
        const string sentinel = "DETAIL_FIELD_MUST_NOT_BE_EXPOSED";

        _incidentRepo
            .Setup(r => r.GetByIncidentIdAsync("inc-001", default))
            .ReturnsAsync(ExistingIncident("inc-001"));

        _eventRepo
            .Setup(r => r.GetByWindowAsync(It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<IReadOnlyList<string>?>(), default))
            .ReturnsAsync([Event(Utc(14, 3, 0), detail: sentinel)]);

        var result = await _sut.GetEventsForIncidentAsync("inc-001", null, null);

        Assert.NotNull(result);
        Assert.DoesNotContain(sentinel, JsonSerializer.Serialize(result));
    }

    [Fact]
    public async Task ReconstructAsync_TimelineDoesNotExposeDetailField()
    {
        const string sentinel = "DETAIL_FIELD_MUST_NOT_BE_EXPOSED";

        _eventRepo
            .Setup(r => r.GetByWindowAsync(It.IsAny<DateTime>(), It.IsAny<DateTime>(), null, default))
            .ReturnsAsync([Event(Utc(14, 3, 0), detail: sentinel)]);

        var response = await _sut.ReconstructAsync(Request("14:00", "15:00"));

        Assert.NotNull(response);
        Assert.DoesNotContain(sentinel, JsonSerializer.Serialize(response.Timeline));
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

    // ── ListIncidentsAsync ───────────────────────────────────────────────────

    [Fact]
    public async Task ListIncidentsAsync_NoIncidents_ReturnsEmptyList()
    {
        _incidentRepo.Setup(r => r.GetAllAsync(default)).ReturnsAsync([]);

        var result = await _sut.ListIncidentsAsync();

        Assert.Empty(result);
    }

    [Fact]
    public async Task ListIncidentsAsync_MapsIncidentFieldsToSummaryDto()
    {
        var incident = ExistingIncident(
            "inc-001",
            windowFrom: Utc(14, 0, 0),
            windowTo: Utc(15, 0, 0),
            services: ["payment-api"],
            severity: "high",
            discoveredBy: "alice",
            eventCount: 18,
            anomalyCount: 9);
        _incidentRepo.Setup(r => r.GetAllAsync(default)).ReturnsAsync([incident]);

        var result = await _sut.ListIncidentsAsync();

        var summary = Assert.Single(result);
        Assert.Equal("inc-001", summary.IncidentId);
        Assert.Equal("2026-03-15T14:00:00.0000000Z", summary.Window.Start);
        Assert.Equal("2026-03-15T15:00:00.0000000Z", summary.Window.End);
        Assert.Equal(["payment-api"], summary.Services);
        Assert.Equal(18, summary.EventCount);
        Assert.Equal(9, summary.AnomalyCount);
        Assert.Equal("high", summary.Severity);
        Assert.Equal("alice", summary.DiscoveredBy);
        Assert.Equal(incident.CreatedAt, summary.CreatedAt);
        Assert.Equal(incident.UpdatedAt, summary.UpdatedAt);
    }

    [Fact]
    public async Task ListIncidentsAsync_UsesStoredEventCountAndAnomalyCount_NeverReQueriesEvents()
    {
        var incident = ExistingIncident("inc-001", eventCount: 5, anomalyCount: 2);
        _incidentRepo.Setup(r => r.GetAllAsync(default)).ReturnsAsync([incident]);

        var result = await _sut.ListIncidentsAsync();

        Assert.Equal(5, result[0].EventCount);
        Assert.Equal(2, result[0].AnomalyCount);
        _eventRepo.Verify(r => r.GetByWindowAsync(
            It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<IReadOnlyList<string>?>(), default), Times.Never);
    }

    [Fact]
    public async Task ListIncidentsAsync_AiPresent_MapsModeOnly()
    {
        var incident = ExistingIncident("inc-001", ai: new AIResult { Mode = AIMode.Confident, Summary = "x" });
        _incidentRepo.Setup(r => r.GetAllAsync(default)).ReturnsAsync([incident]);

        var result = await _sut.ListIncidentsAsync();

        Assert.Equal(AIMode.Confident, result[0].AiMode);
    }

    [Fact]
    public async Task ListIncidentsAsync_AiNull_AiModeIsNull()
    {
        var incident = ExistingIncident("inc-001");
        _incidentRepo.Setup(r => r.GetAllAsync(default)).ReturnsAsync([incident]);

        var result = await _sut.ListIncidentsAsync();

        Assert.Null(result[0].AiMode);
    }

    [Fact]
    public async Task ListIncidentsAsync_PreservesRepositoryOrder()
    {
        var incidents = new List<Incident>
        {
            ExistingIncident("inc-003"),
            ExistingIncident("inc-001"),
            ExistingIncident("inc-002")
        };
        _incidentRepo.Setup(r => r.GetAllAsync(default)).ReturnsAsync(incidents);

        var result = await _sut.ListIncidentsAsync();

        Assert.Equal(["inc-003", "inc-001", "inc-002"], result.Select(r => r.IncidentId));
    }

    // ── PatchIncidentAsync ───────────────────────────────────────────────────

    [Fact]
    public async Task PatchIncidentAsync_UnknownIncidentId_ReturnsNull()
    {
        _incidentRepo
            .Setup(r => r.GetByIncidentIdAsync("unknown-id", default))
            .ReturnsAsync((Incident?)null);

        var result = await _sut.PatchIncidentAsync("unknown-id", new PatchIncidentRequest());

        Assert.Null(result);
    }

    [Fact]
    public async Task PatchIncidentAsync_MergesOnlyProvidedFields_PreservesOthers()
    {
        const string id = "inc-001";
        _incidentRepo
            .Setup(r => r.GetByIncidentIdAsync(id, default))
            .ReturnsAsync(ExistingIncident(id, severity: "low", notes: "original", discoveredBy: "alice"));
        _eventRepo
            .Setup(r => r.GetByWindowAsync(It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<IReadOnlyList<string>?>(), default))
            .ReturnsAsync([]);

        var result = await _sut.PatchIncidentAsync(id, new PatchIncidentRequest { Severity = "high" });

        Assert.NotNull(result);
        Assert.Equal("high", result.Severity);
        Assert.Equal("original", result.Notes);
        Assert.Equal("alice", result.DiscoveredBy);
    }

    [Fact]
    public async Task PatchIncidentAsync_AllFieldsProvided_OverwritesAll()
    {
        const string id = "inc-001";
        _incidentRepo
            .Setup(r => r.GetByIncidentIdAsync(id, default))
            .ReturnsAsync(ExistingIncident(id, severity: "low", notes: "old", discoveredBy: "bob"));
        _eventRepo
            .Setup(r => r.GetByWindowAsync(It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<IReadOnlyList<string>?>(), default))
            .ReturnsAsync([]);

        var result = await _sut.PatchIncidentAsync(id, new PatchIncidentRequest
        {
            Severity = "critical",
            Notes = "new notes",
            DiscoveredBy = "carol"
        });

        Assert.NotNull(result);
        Assert.Equal("critical", result.Severity);
        Assert.Equal("new notes", result.Notes);
        Assert.Equal("carol", result.DiscoveredBy);
    }

    [Fact]
    public async Task PatchIncidentAsync_AllFieldsAbsent_NoOpStillSucceedsAndBumpsUpdatedAt()
    {
        const string id = "inc-001";
        var originalUpdatedAt = new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var incident = ExistingIncident(id, severity: "high");
        incident.UpdatedAt = originalUpdatedAt;
        _incidentRepo.Setup(r => r.GetByIncidentIdAsync(id, default)).ReturnsAsync(incident);
        _eventRepo
            .Setup(r => r.GetByWindowAsync(It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<IReadOnlyList<string>?>(), default))
            .ReturnsAsync([]);

        var result = await _sut.PatchIncidentAsync(id, new PatchIncidentRequest());

        Assert.NotNull(result);
        Assert.Equal("high", result.Severity);
        Assert.True(result.UpdatedAt > originalUpdatedAt);
    }

    [Fact]
    public async Task PatchIncidentAsync_PreservesWindowServicesCreatedAtEventCountsAndAi()
    {
        const string id = "inc-001";
        var ai = new AIResult { Mode = AIMode.Confident, Summary = "existing analysis" };
        var incident = ExistingIncident(
            id,
            windowFrom: Utc(14, 0, 0),
            windowTo: Utc(15, 0, 0),
            services: ["payment-api"],
            eventCount: 18,
            anomalyCount: 9,
            ai: ai);
        _incidentRepo.Setup(r => r.GetByIncidentIdAsync(id, default)).ReturnsAsync(incident);
        _eventRepo
            .Setup(r => r.GetByWindowAsync(Utc(14, 0, 0), Utc(15, 0, 0), It.IsAny<IReadOnlyList<string>?>(), default))
            .ReturnsAsync(Enumerable.Range(0, 18).Select(i => Event(Utc(14, 0, i))).ToList());

        var result = await _sut.PatchIncidentAsync(id, new PatchIncidentRequest { Severity = "high" });

        Assert.NotNull(result);
        Assert.Equal("2026-03-15T14:00:00.0000000Z", result.Window.Start);
        Assert.Equal("2026-03-15T15:00:00.0000000Z", result.Window.End);
        Assert.Equal(["payment-api"], result.Services);
        Assert.Equal(incident.CreatedAt, result.CreatedAt);
        Assert.Same(ai, result.Ai);
    }

    [Fact]
    public async Task PatchIncidentAsync_PersistsViaUpsert()
    {
        const string id = "inc-001";
        _incidentRepo.Setup(r => r.GetByIncidentIdAsync(id, default)).ReturnsAsync(ExistingIncident(id));
        _eventRepo
            .Setup(r => r.GetByWindowAsync(It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<IReadOnlyList<string>?>(), default))
            .ReturnsAsync([]);

        await _sut.PatchIncidentAsync(id, new PatchIncidentRequest { Severity = "high" });

        _incidentRepo.Verify(r => r.UpsertAsync(It.Is<Incident>(i => i.Severity == "high"), default), Times.Once);
    }

    [Fact]
    public async Task PatchIncidentAsync_ResponseTimelineReAssembledFromCurrentWindow()
    {
        const string id = "inc-001";
        _incidentRepo
            .Setup(r => r.GetByIncidentIdAsync(id, default))
            .ReturnsAsync(ExistingIncident(id, windowFrom: Utc(14, 0, 0), windowTo: Utc(15, 0, 0)));
        _eventRepo
            .Setup(r => r.GetByWindowAsync(Utc(14, 0, 0), Utc(15, 0, 0), It.IsAny<IReadOnlyList<string>?>(), default))
            .ReturnsAsync([Event(Utc(14, 3, 0)), Event(Utc(14, 5, 0))]);

        var result = await _sut.PatchIncidentAsync(id, new PatchIncidentRequest { Severity = "high" });

        Assert.NotNull(result);
        Assert.Equal(2, result.Timeline.Count);
        Assert.Equal(2, result.EventCount);
    }

    [Fact]
    public async Task PatchIncidentAsync_DoesNotReinvokeAIService()
    {
        const string id = "inc-001";
        _incidentRepo.Setup(r => r.GetByIncidentIdAsync(id, default)).ReturnsAsync(ExistingIncident(id));
        _eventRepo
            .Setup(r => r.GetByWindowAsync(It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<IReadOnlyList<string>?>(), default))
            .ReturnsAsync([]);

        await _sut.PatchIncidentAsync(id, new PatchIncidentRequest { Severity = "high" });

        _aiService.Verify(a => a.AnalyzeAsync(It.IsAny<SanitizedTimeline>(), It.IsAny<IEnumerable<ReferenceIncident>>(), default), Times.Never);
        _contextRetriever.Verify(c => c.GetRelevantContextAsync(It.IsAny<SanitizedTimeline>(), default), Times.Never);
    }

    // ── DeleteIncidentAsync ──────────────────────────────────────────────────

    [Fact]
    public async Task DeleteIncidentAsync_UnknownIncidentId_ReturnsFalse()
    {
        _incidentRepo.Setup(r => r.DeleteAsync("unknown-id", default)).ReturnsAsync(false);

        var result = await _sut.DeleteIncidentAsync("unknown-id");

        Assert.False(result);
    }

    [Fact]
    public async Task DeleteIncidentAsync_KnownIncidentId_ReturnsTrue()
    {
        _incidentRepo.Setup(r => r.DeleteAsync("inc-001", default)).ReturnsAsync(true);

        var result = await _sut.DeleteIncidentAsync("inc-001");

        Assert.True(result);
    }

    [Fact]
    public async Task DeleteIncidentAsync_DelegatesToRepository()
    {
        _incidentRepo.Setup(r => r.DeleteAsync("inc-001", default)).ReturnsAsync(true).Verifiable();

        await _sut.DeleteIncidentAsync("inc-001");

        _incidentRepo.Verify(r => r.DeleteAsync("inc-001", default), Times.Once);
    }

    [Fact]
    public async Task DeleteIncidentAsync_NeverTouchesEventsCollection()
    {
        _incidentRepo.Setup(r => r.DeleteAsync("inc-001", default)).ReturnsAsync(true);

        await _sut.DeleteIncidentAsync("inc-001");

        _eventRepo.Verify(r => r.GetByWindowAsync(
            It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<IReadOnlyList<string>?>(), default), Times.Never);
    }

    // ── Helpers ───────────────────────────────────────────────────────────────

    private static DateTime Utc(int hour, int minute, int second) =>
        new(2026, 3, 15, hour, minute, second, DateTimeKind.Utc);

    private static IncidentEvent Event(
        DateTime timestamp,
        string service = "payment-api",
        string type = "info",
        bool? anomaly = null,
        string source = "logs",
        string? detail = null) => new()
    {
        Timestamp = timestamp,
        Source = source,
        Service = service,
        Type = type,
        Message = "test event",
        Detail = detail,
        IngestedAt = DateTime.UtcNow,
        Anomaly = anomaly
    };

    // A batch that trivially clears all four default confident-mode thresholds: 1
    // deployment event + the rest logs (>=2 sources), >=15 events total, all within
    // seconds of each other (well under the 30-minute correlation window).
    private static List<IncidentEvent> ConfidentEvents(int count = 15) =>
        Enumerable.Range(0, count)
            .Select(i => Event(Utc(14, 0, i), source: i == 0 ? "deployment" : "logs"))
            .ToList();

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
        List<string>? services = null,
        string? severity = null,
        string? notes = null,
        string? discoveredBy = null,
        int eventCount = 0,
        int anomalyCount = 0,
        AIResult? ai = null) => new()
    {
        Id = "6789abcdef1234567890abcd",
        IncidentId = incidentId,
        Window = new IncidentWindow
        {
            From = windowFrom ?? new DateTime(2026, 3, 15, 14, 0, 0, DateTimeKind.Utc),
            To = windowTo ?? new DateTime(2026, 3, 15, 15, 0, 0, DateTimeKind.Utc)
        },
        Services = services ?? [],
        EventCount = eventCount,
        AnomalyCount = anomalyCount,
        Severity = severity,
        Notes = notes,
        DiscoveredBy = discoveredBy,
        CreatedAt = createdAt ?? new DateTime(2026, 3, 15, 13, 0, 0, DateTimeKind.Utc),
        UpdatedAt = new DateTime(2026, 3, 15, 13, 0, 0, DateTimeKind.Utc),
        Ai = ai
    };
}
