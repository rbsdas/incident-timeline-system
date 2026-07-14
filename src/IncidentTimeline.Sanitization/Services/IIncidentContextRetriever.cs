using IncidentTimeline.Core.Models;
using IncidentTimeline.Sanitization.Models;

namespace IncidentTimeline.Sanitization.Services;

/// <summary>
/// Abstracts retrieval of reference context (similar past incidents) injected into the
/// LLM prompt. Implementations must never throw — a retrieval failure (e.g. a future
/// vector-DB call timing out at Scaling Phase 1) degrades to an empty result, not a
/// failed reconstruct call. Only invoked on the confident-mode analysis attempt (see
/// ReconstructionService.AttemptConfidentAnalysisAsync) — never on the humble-mode path,
/// since there's no LLM call there for it to inform.
/// </summary>
public interface IIncidentContextRetriever
{
    Task<IEnumerable<ReferenceIncident>> GetRelevantContextAsync(
        SanitizedTimeline timeline, CancellationToken cancellationToken = default);
}
