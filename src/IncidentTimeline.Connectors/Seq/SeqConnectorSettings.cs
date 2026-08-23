namespace IncidentTimeline.Connectors.Seq;

public class SeqConnectorSettings
{
    public string BaseUrl { get; set; } = string.Empty;
    public string ApiKey { get; set; } = string.Empty;
    public string ServicePropertyName { get; set; } = "Service";
    public int TimeoutSeconds { get; set; } = 10;
    public int MaxMessageChars { get; set; } = 500;
}
