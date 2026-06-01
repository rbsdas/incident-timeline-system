using IncidentTimeline.Sanitization.Models;

namespace IncidentTimeline.Sanitization.Services;

public interface ISanitizationService
{
    SanitizedTimeline Sanitize(ReconstructedTimeline timeline);
}
