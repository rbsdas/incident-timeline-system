namespace IncidentTimeline.Core.Configuration;

public class MongoDbSettings
{
    public string ConnectionString { get; set; } = string.Empty;
    public string DatabaseName { get; set; } = string.Empty;
    public string EventsCollection { get; set; } = "events";
    public string IncidentsCollection { get; set; } = "incidents";
}
