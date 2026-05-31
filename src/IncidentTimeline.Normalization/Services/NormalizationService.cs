using IncidentTimeline.Core.Models;
using IncidentTimeline.Core.Services;

namespace IncidentTimeline.Normalization.Services;

public class NormalizationService : INormalizationService
{
    public IReadOnlyList<IncidentEvent> NormalizeAll(IReadOnlyList<IncidentEvent> events)
        => events.Select(Normalize).ToList();

    public IncidentEvent Normalize(IncidentEvent evt)
    {
        evt.Timestamp = evt.Timestamp.ToUniversalTime();
        evt.Source = evt.Source.ToLowerInvariant();
        evt.Type = evt.Type.ToLowerInvariant();
        evt.NormalizedAt = DateTime.UtcNow;
        return evt;
    }
}
