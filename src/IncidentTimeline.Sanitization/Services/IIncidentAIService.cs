using IncidentTimeline.Core.Models;
using IncidentTimeline.Sanitization.Models;

namespace IncidentTimeline.Sanitization.Services;

public interface IIncidentAIService
{
    /// <summary>
    /// Never throws — failures are mapped to AIMode.Unavailable. That guarantee extends to the
    /// <paramref name="context"/> argument itself: a null <paramref name="context"/> is treated
    /// identically to an empty one, never as an ArgumentNullException.
    /// </summary>
    Task<AIResult> AnalyzeAsync(
        SanitizedTimeline timeline,
        IEnumerable<ReferenceIncident>? context,
        CancellationToken cancellationToken = default);
}
