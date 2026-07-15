using IncidentTimeline.Connectors.Models;
using IncidentTimeline.Connectors.Services;
using IncidentTimeline.Core.Models;
using IncidentTimeline.Ingestion.Dtos;
using IncidentTimeline.Ingestion.Services;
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

// Unlike PullReconstructionServiceTests.cs (which mocks IReconstructionService to isolate
// PullReconstructionService's own delegation behavior), this suite wires a REAL
// ReconstructionService to a REAL PullReconstructionService. Only the true I/O edges are
// mocked. That's required to actually prove the window-update invariant for a pull-sourced
// incident end to end — a mocked IReconstructionService can't demonstrate that a pull-driven
// window update is honored by a later read, since the real persistence/query logic under
// test would never run.
public class PullSourcedWindowUpdateTests
{
    private readonly Mock<IEventQueryRepository> _eventRepo = new();
    private readonly Mock<IIncidentRepository> _incidentRepo = new();
    private readonly Mock<ISanitizationService> _sanitization = new();
    private readonly Mock<IIncidentContextRetriever> _contextRetriever = new();
    private readonly Mock<IIncidentAIService> _aiService = new();
    private readonly Mock<IIngestionService> _ingestionService = new();
    private readonly Mock<IEventSourceConnectorResolver> _connectorResolver = new();
    private readonly Mock<IEventSourceConnector> _connector = new();
    private readonly ReconstructionService _reconstructionService;
    private readonly PullReconstructionService _pullService;

    public PullSourcedWindowUpdateTests()
    {
        Incident? stored = null;
        _incidentRepo
            .Setup(r => r.UpsertAsync(It.IsAny<Incident>(), default))
            .Callback<Incident, CancellationToken>((inc, _) => stored = inc)
            .Returns(Task.CompletedTask);
        _incidentRepo
            .Setup(r => r.GetByIncidentIdAsync(It.IsAny<string>(), default))
            .ReturnsAsync(() => stored);

        _eventRepo
            .Setup(r => r.GetByWindowAsync(It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<IReadOnlyList<string>?>(), default))
            .ReturnsAsync([]);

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

        _connectorResolver.Setup(r => r.Resolve("mongodb")).Returns(_connector.Object);
        _connector
            .Setup(c => c.PullEventsAsync(It.IsAny<TimeWindow>(), It.IsAny<string[]?>(), It.IsAny<string?>(), default))
            .ReturnsAsync([]);

        _ingestionService
            .Setup(i => i.IngestAsync(It.IsAny<IReadOnlyList<IngestEventDto>>(), default))
            .ReturnsAsync(new IngestionResult());

        _reconstructionService = new ReconstructionService(
            _eventRepo.Object, _incidentRepo.Object, _sanitization.Object, _contextRetriever.Object,
            _aiService.Object, Options.Create(new ConfidentModeGateSettings()),
            NullLogger<ReconstructionService>.Instance);

        _pullService = new PullReconstructionService(
            _reconstructionService, _ingestionService.Object, _connectorResolver.Object);
    }

    [Fact]
    public async Task GetEventsForIncidentAsync_AfterPullSourcedWindowUpdate_UsesNewWindowNotOriginal()
    {
        var windowA = PullRequest(incidentId: null, fromTime: "14:00", toTime: "15:00");
        var created = await _pullService.ReconstructFromConnectorAsync(windowA);
        Assert.NotNull(created);
        var incidentId = created!.IncidentId;

        var windowBFrom = Utc(13, 0, 0);
        var windowBTo = Utc(16, 0, 0);
        var windowB = PullRequest(incidentId: incidentId, fromTime: "13:00", toTime: "16:00");
        var updated = await _pullService.ReconstructFromConnectorAsync(windowB);
        Assert.NotNull(updated);
        Assert.Equal(incidentId, updated!.IncidentId);

        // Isolate the read-path assertion from the internal query the reconstruct call
        // above already made for window B — only the explicit GetEventsForIncidentAsync
        // call below is what this invariant is actually about.
        _eventRepo.Invocations.Clear();

        await _reconstructionService.GetEventsForIncidentAsync(incidentId, null, null);

        _eventRepo.Verify(r => r.GetByWindowAsync(windowBFrom, windowBTo, null, default), Times.Once);
        _eventRepo.Verify(r => r.GetByWindowAsync(
            It.Is<DateTime>(d => d != windowBFrom), It.IsAny<DateTime>(), It.IsAny<IReadOnlyList<string>?>(), default),
            Times.Never);
    }

    private static DateTime Utc(int hour, int minute, int second) =>
        new(2026, 3, 15, hour, minute, second, DateTimeKind.Utc);

    private static PullReconstructRequest PullRequest(string? incidentId, string fromTime, string toTime) => new()
    {
        IncidentId = incidentId,
        Window = new ReconstructWindowDto
        {
            Start = $"2026-03-15T{fromTime}:00Z",
            End = $"2026-03-15T{toTime}:00Z"
        },
        Connector = new ConnectorRequestDto { Type = "mongodb" }
    };
}
