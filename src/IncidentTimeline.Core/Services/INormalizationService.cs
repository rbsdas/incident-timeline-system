using IncidentTimeline.Core.Models;

namespace IncidentTimeline.Core.Services;

public interface INormalizationService
{
    IncidentEvent Normalize(IncidentEvent evt);
    IReadOnlyList<IncidentEvent> NormalizeAll(IReadOnlyList<IncidentEvent> events);
}
