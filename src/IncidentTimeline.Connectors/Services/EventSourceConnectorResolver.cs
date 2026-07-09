using Microsoft.Extensions.DependencyInjection;

namespace IncidentTimeline.Connectors.Services;

public class EventSourceConnectorResolver(IServiceProvider serviceProvider) : IEventSourceConnectorResolver
{
    public IEventSourceConnector? Resolve(string connectorType) =>
        serviceProvider.GetKeyedService<IEventSourceConnector>(connectorType.Trim().ToLowerInvariant());
}
