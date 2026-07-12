using IncidentTimeline.Sanitization.Models;
using IncidentTimeline.Sanitization.Services;
using Microsoft.Extensions.Logging;

namespace IncidentTimeline.Sanitization.Tests;

public class SanitizationServiceTests
{
    private readonly CapturingLogger _logger = new();
    private readonly SanitizationService _sut;

    public SanitizationServiceTests()
    {
        _sut = new SanitizationService(_logger);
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

    // ── Pass-through behaviour for clean events ─────────────────────────────────

    [Fact]
    public void Sanitize_CleanEvents_ReturnsEventsUnchanged()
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

    [Fact]
    public void Sanitize_NullDetail_DoesNotLog()
    {
        var input = Timeline(Event("payment-api", "Normal message", detail: null));

        _sut.Sanitize(input);

        Assert.Empty(_logger.Messages);
    }

    // ── Redaction ────────────────────────────────────────────────────────────

    [Fact]
    public void Sanitize_EmailInMessage_IsRedacted()
    {
        var input = Timeline(
            Event("payment-api", "Error for user john.doe@example.com"));

        var result = _sut.Sanitize(input);

        Assert.Equal("Error for user [REDACTED_EMAIL]", result.Events[0].Message);
    }

    [Fact]
    public void Sanitize_PhoneInMessage_IsRedacted()
    {
        var input = Timeline(
            Event("payment-api", "Callback failed for 555-867-5309"));

        var result = _sut.Sanitize(input);

        Assert.Equal("Callback failed for [REDACTED_PHONE]", result.Events[0].Message);
    }

    [Fact]
    public void Sanitize_IpInMessage_IsRedacted()
    {
        var input = Timeline(
            Event("payment-api", "Connection refused from 192.168.1.42"));

        var result = _sut.Sanitize(input);

        Assert.Equal("Connection refused from [REDACTED_IP]", result.Events[0].Message);
    }

    [Fact]
    public void Sanitize_KeyValueSecretInMessage_IsRedacted()
    {
        var input = Timeline(
            Event("payment-api", "Auth failed with token=abc12345xyz"));

        var result = _sut.Sanitize(input);

        Assert.Equal("Auth failed with [REDACTED_SECRET]", result.Events[0].Message);
    }

    [Fact]
    public void Sanitize_BearerTokenInMessage_IsRedacted()
    {
        var input = Timeline(
            Event("payment-api", "Authorization: Bearer eyJhbGciOiJIUzI1NiIsInR5cCI6IkpXVCJ9"));

        var result = _sut.Sanitize(input);

        Assert.Equal("Authorization: [REDACTED_SECRET]", result.Events[0].Message);
    }

    // ── Standard-base64 completeness (+, /, = beyond the base64url alphabet) ───

    [Fact]
    public void Sanitize_Base64SecretWithPlusInFirstEightChars_IsFullyRedacted()
    {
        var input = Timeline(
            Event("payment-api", "Retry with password=Ab3+longSecretValueHere later"));

        var result = _sut.Sanitize(input);

        Assert.Equal("Retry with [REDACTED_SECRET] later", result.Events[0].Message);
    }

    [Fact]
    public void Sanitize_Base64SecretWithPlusAfterEightValidChars_IsFullyRedacted()
    {
        var input = Timeline(
            Event("payment-api", "Login failed password=MyS3cr3tValue+restOfTokenHere retry"));

        var result = _sut.Sanitize(input);

        Assert.Equal("Login failed [REDACTED_SECRET] retry", result.Events[0].Message);
    }

    [Fact]
    public void Sanitize_SecretWithBase64Padding_IsFullyRedacted()
    {
        var input = Timeline(
            Event("payment-api", "Auth response token=SGVsbG9Xb3JsZA== received"));

        var result = _sut.Sanitize(input);

        Assert.Equal("Auth response [REDACTED_SECRET] received", result.Events[0].Message);
    }

    [Fact]
    public void Sanitize_BearerTokenWithBase64Padding_IsFullyRedacted()
    {
        var input = Timeline(
            Event("payment-api", "Authorization: Bearer QWxhZGRpbjpvcGVuIHNlc2FtZQ=="));

        var result = _sut.Sanitize(input);

        Assert.Equal("Authorization: [REDACTED_SECRET]", result.Events[0].Message);
    }

    // Deliberate tradeoff: excluding values starting with '/' avoids treating URL/file
    // paths after a trigger word as secrets, at the cost of missing a base64 value that
    // coincidentally starts with '/'. See SecretPattern()'s (?!/) guard and dev_notes.md
    // Parked Item 10.
    [Fact]
    public void Sanitize_TokenFollowedByUrlPath_IsNotRedacted()
    {
        var input = Timeline(
            Event("order-processor", "Redirect token=/api/v2/refresh issued"));

        var result = _sut.Sanitize(input);

        Assert.Equal("Redirect token=/api/v2/refresh issued", result.Events[0].Message);
    }

    [Fact]
    public void Sanitize_SecretWithColonSeparator_IsRedacted()
    {
        var input = Timeline(
            Event("payment-api", "Rejected credential Token:ABC123XYZ456"));

        var result = _sut.Sanitize(input);

        Assert.Equal("Rejected credential [REDACTED_SECRET]", result.Events[0].Message);
    }

    [Fact]
    public void Sanitize_SecretWithIrregularWhitespace_IsRedacted()
    {
        var input = Timeline(
            Event("payment-api", "TOKEN =   abc123xyz remains valid"));

        var result = _sut.Sanitize(input);

        Assert.Equal("[REDACTED_SECRET] remains valid", result.Events[0].Message);
    }

    [Fact]
    public void Sanitize_AwsAccessKeyId_IsRedacted()
    {
        var input = Timeline(
            Event("payment-api", "Leaked credential AKIAIOSFODNN7EXAMPLE in stack trace"));

        var result = _sut.Sanitize(input);

        Assert.Equal("Leaked credential [REDACTED_SECRET] in stack trace", result.Events[0].Message);
    }

    [Fact]
    public void Sanitize_StripeTestSecretKey_IsRedacted()
    {
        var input = Timeline(
            Event("payment-api", "Payment failed using sk_test_4242424242424242"));

        var result = _sut.Sanitize(input);

        Assert.Equal("Payment failed using [REDACTED_SECRET]", result.Events[0].Message);
    }

    [Fact]
    public void Sanitize_GitHubPersonalAccessToken_IsRedacted()
    {
        var input = Timeline(
            Event("order-processor", "Webhook call used ghp_1234567890abcdefghij1234"));

        var result = _sut.Sanitize(input);

        Assert.Equal("Webhook call used [REDACTED_SECRET]", result.Events[0].Message);
    }

    [Fact]
    public void Sanitize_SecretValueBelowLengthThreshold_IsNotRedacted()
    {
        var input = Timeline(
            Event("payment-api", "Retry token=1234567 scheduled"));

        var result = _sut.Sanitize(input);

        Assert.Equal("Retry token=1234567 scheduled", result.Events[0].Message);
    }

    [Fact]
    public void Sanitize_SecretValueAtLengthThreshold_IsRedacted()
    {
        var input = Timeline(
            Event("payment-api", "Retry token=12345678 scheduled"));

        var result = _sut.Sanitize(input);

        Assert.Equal("Retry [REDACTED_SECRET] scheduled", result.Events[0].Message);
    }

    [Fact]
    public void Sanitize_EmailInDetail_IsRedacted()
    {
        var input = Timeline(
            Event("payment-api", "Payment error", detail: "Stack trace for admin@corp.internal"));

        var result = _sut.Sanitize(input);

        Assert.Equal("Stack trace for [REDACTED_EMAIL]", result.Events[0].Detail);
    }

    [Fact]
    public void Sanitize_MultiplePiiTypesInOneField_AllRedacted()
    {
        var input = Timeline(
            Event("payment-api", "Error for john@example.com from 10.0.0.1"));

        var result = _sut.Sanitize(input);

        Assert.Equal("Error for [REDACTED_EMAIL] from [REDACTED_IP]", result.Events[0].Message);
    }

    [Fact]
    public void Sanitize_RedactedEvent_PreservesNonPiiFields()
    {
        var input = Timeline(
            Event("payment-api", "Error for john@example.com"));
        var original = input.Events[0];

        var result = _sut.Sanitize(input);
        var redacted = result.Events[0];

        Assert.Equal(original.Id, redacted.Id);
        Assert.Equal(original.Timestamp, redacted.Timestamp);
        Assert.Equal(original.Source, redacted.Source);
        Assert.Equal(original.Service, redacted.Service);
        Assert.Equal(original.Type, redacted.Type);
        Assert.Equal(original.Anomaly, redacted.Anomaly);
    }

    [Fact]
    public void Sanitize_MessageClean_DetailHasPii_OnlyDetailRedacted()
    {
        var input = Timeline(
            Event("payment-api", "Payment error", detail: "Contact admin@corp.internal for details"));

        var result = _sut.Sanitize(input);

        Assert.Equal("Payment error", result.Events[0].Message);
        Assert.Equal("Contact [REDACTED_EMAIL] for details", result.Events[0].Detail);
    }

    // ── Known limitation: bare token=/secret=-style words over-redact ──────────
    // The secret/token pattern requires a word boundary before the trigger word,
    // so compound identifiers like cache_key=/sort_key=/correlation_token= are
    // safe (the underscore blocks the boundary). But a *bare* token=/secret=/
    // password=/passwd=/pwd=, preceded only by whitespace or line start, still
    // matches regardless of context — including legitimate non-credential values
    // like pagination/continuation tokens. This is a documented, unfixed
    // limitation (see dev_notes.md), not a regression — these tests pin down
    // current behaviour so a future change to it is a deliberate decision.

    [Fact]
    public void Sanitize_BareTokenInBenignPaginationContext_IsStillRedacted()
    {
        var input = Timeline(
            Event("order-processor", "Continuation token=abc123xyz for next page"));

        var result = _sut.Sanitize(input);

        Assert.Equal("Continuation [REDACTED_SECRET] for next page", result.Events[0].Message);
    }

    [Fact]
    public void Sanitize_BareTokenInIdempotencyContext_IsStillRedacted()
    {
        var input = Timeline(
            Event("payment-api", "Idempotency token=xyz789abc12 accepted"));

        var result = _sut.Sanitize(input);

        Assert.Equal("Idempotency [REDACTED_SECRET] accepted", result.Events[0].Message);
    }

    [Fact]
    public void Sanitize_CompoundIdentifierWithKeySuffix_IsNotRedacted()
    {
        var input = Timeline(
            Event("order-processor", "Cache lookup for cache_key=order_12345678 missed"));

        var result = _sut.Sanitize(input);

        Assert.Equal("Cache lookup for cache_key=order_12345678 missed", result.Events[0].Message);
    }

    // ── PII detection logging ─────────────────────────────────────────────────

    [Fact]
    public void Sanitize_EmailInMessage_LogsStripped()
    {
        var input = Timeline(
            Event("payment-api", "Error for user john.doe@example.com"));

        _sut.Sanitize(input);

        Assert.Contains(_logger.Messages, m => m.Contains("email") && m.Contains("message"));
    }

    [Fact]
    public void Sanitize_PhoneInMessage_LogsStripped()
    {
        var input = Timeline(
            Event("payment-api", "Callback failed for 555-867-5309"));

        _sut.Sanitize(input);

        Assert.Contains(_logger.Messages, m => m.Contains("phone") && m.Contains("message"));
    }

    [Fact]
    public void Sanitize_IpInMessage_LogsStripped()
    {
        var input = Timeline(
            Event("payment-api", "Connection refused from 192.168.1.42"));

        _sut.Sanitize(input);

        Assert.Contains(_logger.Messages, m => m.Contains("IP") && m.Contains("message"));
    }

    [Fact]
    public void Sanitize_SecretInMessage_LogsStripped()
    {
        var input = Timeline(
            Event("payment-api", "Auth failed with token=abc12345xyz"));

        _sut.Sanitize(input);

        Assert.Contains(_logger.Messages, m => m.Contains("secret") && m.Contains("message"));
    }

    [Fact]
    public void Sanitize_EmailInDetail_LogsStrippedForDetailField()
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

    private sealed class CapturingLogger : ILogger<SanitizationService>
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
