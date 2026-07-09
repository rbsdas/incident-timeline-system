namespace IncidentTimeline.Connectors.Services;

public interface IEventSourceConnectorResolver
{
    /// <summary>Returns null when no connector is registered for the given type.</summary>
    IEventSourceConnector? Resolve(string connectorType);
}
