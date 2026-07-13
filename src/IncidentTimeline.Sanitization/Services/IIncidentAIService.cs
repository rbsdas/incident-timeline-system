using IncidentTimeline.Core.Models;
using IncidentTimeline.Sanitization.Models;

namespace IncidentTimeline.Sanitization.Services;

public interface IIncidentAIService
{
    Task<AIResult> AnalyzeAsync(SanitizedTimeline timeline, CancellationToken cancellationToken = default);
}
