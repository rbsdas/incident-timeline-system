using System.Text.RegularExpressions;
using IncidentTimeline.Sanitization.Models;
using Microsoft.Extensions.Logging;

namespace IncidentTimeline.Sanitization.Services;

public sealed partial class SanitizationServiceStub : ISanitizationService
{
    [GeneratedRegex(@"[a-zA-Z0-9._%+-]+@[a-zA-Z0-9.-]+\.[a-zA-Z]{2,}")]
    private static partial Regex EmailPattern();

    [GeneratedRegex(@"\b\d{3}[-.]?\d{3}[-.]?\d{4}\b")]
    private static partial Regex PhonePattern();

    [GeneratedRegex(@"\b(?:\d{1,3}\.){3}\d{1,3}\b")]
    private static partial Regex IpPattern();

    private readonly ILogger<SanitizationServiceStub> _logger;

    public SanitizationServiceStub(ILogger<SanitizationServiceStub> logger)
    {
        _logger = logger;
    }

    public SanitizedTimeline Sanitize(ReconstructedTimeline timeline)
    {
        foreach (var ev in timeline.Events)
            LogPotentialPii(ev);

        return new SanitizedTimeline
        {
            IncidentId = timeline.IncidentId,
            WindowStart = timeline.WindowStart,
            WindowEnd = timeline.WindowEnd,
            Services = timeline.Services,
            Events = timeline.Events
        };
    }

    private void LogPotentialPii(TimelineEventEntry ev)
    {
        ScanField(ev, "message", ev.Message);
        if (ev.Detail is not null)
            ScanField(ev, "detail", ev.Detail);
    }

    private void ScanField(TimelineEventEntry ev, string fieldName, string value)
    {
        if (EmailPattern().IsMatch(value))
            _logger.LogInformation(
                "[SanitizationStub] Would strip email from {Field} in event {Id} ({Service} @ {Timestamp:O})",
                fieldName, ev.Id, ev.Service, ev.Timestamp);

        if (PhonePattern().IsMatch(value))
            _logger.LogInformation(
                "[SanitizationStub] Would strip phone number from {Field} in event {Id} ({Service} @ {Timestamp:O})",
                fieldName, ev.Id, ev.Service, ev.Timestamp);

        if (IpPattern().IsMatch(value))
            _logger.LogInformation(
                "[SanitizationStub] Would strip IP address from {Field} in event {Id} ({Service} @ {Timestamp:O})",
                fieldName, ev.Id, ev.Service, ev.Timestamp);
    }
}
