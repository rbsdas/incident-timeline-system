using IncidentTimeline.Sanitization.Models;
using IncidentTimeline.Sanitization.Services;
using Microsoft.Extensions.Logging;

namespace IncidentTimeline.Sanitization.Tests;

public class SanitizationServiceStubTests
{
    private readonly CapturingLogger _logger = new();
    private readonly SanitizationServiceStub _sut;

    public SanitizationServiceStubTests()
    {
        _sut = new SanitizationServiceStub(_logger);
    }

    // ── Type boundary ─────────────────────────────────────────────────────────

    [Fact]
    public void SanitizedTimeline_IsDistinctTypeFromReconstructedTimeline()
    {
        Assert.NotEqual(typeof(SanitizedTimeline), typeof(ReconstructedTimeline));
    }

    [Fact]
    public void ISanitizationService_Signature_TakesReconstructedAndReturnsSanitized()
    {
        var method = typeof(ISanitizationService).GetMethod(nameof(ISanitizationService.Sanitize));
        Assert.NotNull(method);
        Assert.Equal(typeof(ReconstructedTimeline), method.GetParameters()[0].ParameterType);
        Assert.Equal(typeof(SanitizedTimeline), method.ReturnType);
    }

    // ── Pass-through behaviour ────────────────────────────────────────────────

    [Fact]
    public void Sanitize_ReturnsEventsUnchanged()
    {
        var input = Timeline(
            Event("payment-api", "Service started normally"));

        var result = _sut.Sanitize(input);

        Assert.Equal(input.IncidentId, result.IncidentId);
        Assert.Equal(input.WindowStart, result.WindowStart);
        Assert.Equal(input.WindowEnd, result.WindowEnd);
        Assert.Equal(input.Services, result.Services);
        Assert.Equal(input.Events, result.Events);
    }

    [Fact]
    public void Sanitize_EmptyTimeline_ReturnsEmptyTimeline()
    {
        var input = new ReconstructedTimeline
        {
            IncidentId = "inc-empty",
            WindowStart = Utc(14, 0),
            WindowEnd = Utc(15, 0)
        };

        var result = _sut.Sanitize(input);

        Assert.Equal("inc-empty", result.IncidentId);
        Assert.Empty(result.Events);
    }

    [Fact]
    public void Sanitize_CleanEvents_NoLogsEmitted()
    {
        var input = Timeline(
            Event("payment-api", "Payment processed"),
            Event("order-processor", "Order queued"));

        _sut.Sanitize(input);

        Assert.Empty(_logger.Messages);
    }

    // ── PII detection logging ─────────────────────────────────────────────────

    [Fact]
    public void Sanitize_EmailInMessage_LogsWouldStrip()
    {
        var input = Timeline(
            Event("payment-api", "Error for user john.doe@example.com"));

        _sut.Sanitize(input);

        Assert.Contains(_logger.Messages, m => m.Contains("email") && m.Contains("message"));
    }

    [Fact]
    public void Sanitize_PhoneInMessage_LogsWouldStrip()
    {
        var input = Timeline(
            Event("payment-api", "Callback failed for 555-867-5309"));

        _sut.Sanitize(input);

        Assert.Contains(_logger.Messages, m => m.Contains("phone") && m.Contains("message"));
    }

    [Fact]
    public void Sanitize_IpInMessage_LogsWouldStrip()
    {
        var input = Timeline(
            Event("payment-api", "Connection refused from 192.168.1.42"));

        _sut.Sanitize(input);

        Assert.Contains(_logger.Messages, m => m.Contains("IP") && m.Contains("message"));
    }

    [Fact]
    public void Sanitize_EmailInDetail_LogsWouldStrip()
    {
        var input = Timeline(
            Event("payment-api", "Payment error", detail: "Stack trace for admin@corp.internal"));

        _sut.Sanitize(input);

        Assert.Contains(_logger.Messages, m => m.Contains("email") && m.Contains("detail"));
    }

    [Fact]
    public void Sanitize_MultiplePiiTypes_LogsEachSeparately()
    {
        var input = Timeline(
            Event("payment-api", "Error for john@example.com from 10.0.0.1"));

        _sut.Sanitize(input);

        Assert.Contains(_logger.Messages, m => m.Contains("email"));
        Assert.Contains(_logger.Messages, m => m.Contains("IP"));
    }

    [Fact]
    public void Sanitize_NullDetail_DoesNotLog()
    {
        var input = Timeline(Event("payment-api", "Normal message", detail: null));

        _sut.Sanitize(input);

        Assert.Empty(_logger.Messages);
    }

    // ── Helpers ───────────────────────────────────────────────────────────────

    private static DateTime Utc(int hour, int minute) =>
        new(2026, 3, 15, hour, minute, 0, DateTimeKind.Utc);

    private static TimelineEventEntry Event(
        string service,
        string message,
        string? detail = null) => new()
    {
        Id = Guid.NewGuid().ToString("N"),
        Timestamp = new DateTime(2026, 3, 15, 14, 3, 0, DateTimeKind.Utc),
        Source = "logs",
        Service = service,
        Type = "info",
        Message = message,
        Detail = detail
    };

    private static ReconstructedTimeline Timeline(params TimelineEventEntry[] events) => new()
    {
        IncidentId = "inc-001",
        WindowStart = new DateTime(2026, 3, 15, 14, 0, 0, DateTimeKind.Utc),
        WindowEnd = new DateTime(2026, 3, 15, 15, 0, 0, DateTimeKind.Utc),
        Services = ["payment-api"],
        Events = [.. events]
    };

    private sealed class CapturingLogger : ILogger<SanitizationServiceStub>
    {
        public List<string> Messages { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => NullScope.Instance;
        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            Messages.Add(formatter(state, exception));
        }

        private sealed class NullScope : IDisposable
        {
            public static readonly NullScope Instance = new();
            public void Dispose() { }
        }
    }
}
