using System.Text.RegularExpressions;
using IncidentTimeline.Sanitization.Models;
using Microsoft.Extensions.Logging;

namespace IncidentTimeline.Sanitization.Services;

public sealed partial class SanitizationService : ISanitizationService
{
    [GeneratedRegex(@"[a-zA-Z0-9._%+-]+@[a-zA-Z0-9.-]+\.[a-zA-Z]{2,}")]
    private static partial Regex EmailPattern();

    [GeneratedRegex(@"\b\d{3}[-.]?\d{3}[-.]?\d{4}\b")]
    private static partial Regex PhonePattern();

    [GeneratedRegex(@"\b(?:\d{1,3}\.){3}\d{1,3}\b")]
    private static partial Regex IpPattern();

    // Value charset includes +, /, = to fully capture standard-base64-encoded secrets
    // (not just base64url). The Bearer branch has no trailing \b: since \b requires a
    // \w/\W transition and +/=// are non-word chars, keeping it would make the engine
    // backtrack past legitimate trailing base64 padding (e.g. "==") looking for a
    // boundary, truncating the match — the same bug this fix closes, just relocated.
    // The generic assignment branch adds a (?!/) guard immediately after the separator:
    // without it, "token=/api/v2/refresh" (a URL path, not a secret) would also match,
    // since '/' is now a valid value character. A value starting with '/' is far more
    // likely to be a path than a base64 secret, so it's deliberately excluded — the
    // tradeoff is a base64 value that coincidentally starts with '/' won't be caught.
    [GeneratedRegex(
        @"\bBearer\s+[A-Za-z0-9\-_\.+/=]{10,}|\b(?:api[_-]?key|access[_-]?token|auth[_-]?token|secret|password|passwd|pwd|token)\s*[:=]\s*['""]?(?!/)[A-Za-z0-9\-_\.+/=]{8,}['""]?|\bAKIA[0-9A-Z]{16}\b|\bsk_(?:live|test)_[A-Za-z0-9]{10,}\b|\bgh[pousr]_[A-Za-z0-9]{20,}\b",
        RegexOptions.IgnoreCase)]
    private static partial Regex SecretPattern();

    private const string EmailPlaceholder = "[REDACTED_EMAIL]";
    private const string PhonePlaceholder = "[REDACTED_PHONE]";
    private const string IpPlaceholder = "[REDACTED_IP]";
    private const string SecretPlaceholder = "[REDACTED_SECRET]";

    private readonly ILogger<SanitizationService> _logger;

    public SanitizationService(ILogger<SanitizationService> logger)
    {
        _logger = logger;
    }

    public SanitizedTimeline Sanitize(ReconstructedTimeline timeline)
    {
        return new SanitizedTimeline
        {
            IncidentId = timeline.IncidentId,
            WindowStart = timeline.WindowStart,
            WindowEnd = timeline.WindowEnd,
            Services = timeline.Services,
            Events = [.. timeline.Events.Select(ScrubEvent)]
        };
    }

    private TimelineEventEntry ScrubEvent(TimelineEventEntry ev)
    {
        var scrubbedMessage = ScrubField(ev, "message", ev.Message);
        var scrubbedDetail = ev.Detail is null ? null : ScrubField(ev, "detail", ev.Detail);

        if (scrubbedMessage == ev.Message && scrubbedDetail == ev.Detail)
            return ev;

        return new TimelineEventEntry
        {
            Id = ev.Id,
            Timestamp = ev.Timestamp,
            Source = ev.Source,
            Service = ev.Service,
            Type = ev.Type,
            Message = scrubbedMessage,
            Detail = scrubbedDetail,
            Anomaly = ev.Anomaly
        };
    }

    private string ScrubField(TimelineEventEntry ev, string fieldName, string value)
    {
        var scrubbed = value;

        if (EmailPattern().IsMatch(scrubbed))
        {
            scrubbed = EmailPattern().Replace(scrubbed, EmailPlaceholder);
            LogStripped("email", fieldName, ev);
        }

        if (PhonePattern().IsMatch(scrubbed))
        {
            scrubbed = PhonePattern().Replace(scrubbed, PhonePlaceholder);
            LogStripped("phone number", fieldName, ev);
        }

        if (IpPattern().IsMatch(scrubbed))
        {
            scrubbed = IpPattern().Replace(scrubbed, IpPlaceholder);
            LogStripped("IP address", fieldName, ev);
        }

        if (SecretPattern().IsMatch(scrubbed))
        {
            scrubbed = SecretPattern().Replace(scrubbed, SecretPlaceholder);
            LogStripped("secret/token", fieldName, ev);
        }

        return scrubbed;
    }

    private void LogStripped(string piiType, string fieldName, TimelineEventEntry ev) =>
        _logger.LogInformation(
            "[Sanitization] Stripped {PiiType} from {Field} in event {Id} ({Service} @ {Timestamp:O})",
            piiType, fieldName, ev.Id, ev.Service, ev.Timestamp);
}
