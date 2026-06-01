using IncidentTimeline.Core.Models;

namespace IncidentTimeline.Reconstruction.Repositories;

public interface IEventQueryRepository
{
    Task<IReadOnlyList<IncidentEvent>> GetByWindowAsync(
        DateTime from,
        DateTime to,
        IReadOnlyList<string>? services,
        CancellationToken cancellationToken = default);
}