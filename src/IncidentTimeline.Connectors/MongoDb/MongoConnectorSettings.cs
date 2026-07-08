namespace IncidentTimeline.Connectors.MongoDb;

public class MongoConnectorSettings
{
    public string ConnectionString { get; set; } = string.Empty;
    public string DatabaseName { get; set; } = string.Empty;
    public string DefaultCollection { get; set; } = string.Empty;
    public int TimeoutSeconds { get; set; } = 10;
}
