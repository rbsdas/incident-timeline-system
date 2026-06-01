using IncidentTimeline.Sanitization.Models;

namespace IncidentTimeline.Sanitization.Services;

public interface IIncidentAIService
{
    Task<object?> AnalyzeAsync(SanitizedTimeline timeline, CancellationToken cancellationToken = default);
}
