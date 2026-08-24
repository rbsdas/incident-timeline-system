namespace IncidentTimeline.Connectors.Seq;

public class SeqConnectorSettings
{
    public string BaseUrl { get; set; } = string.Empty;
    public string ApiKey { get; set; } = string.Empty;
    public string ServicePropertyName { get; set; } = "Service";
    public int TimeoutSeconds { get; set; } = 10;
    public int MaxMessageChars { get; set; } = 500;

    // Seq defaults `count` to 30 when the caller omits it — passing an explicit, generously
    // large value avoids silently truncating a real window's results. The "single call returns
    // everything" v1 simplification (dev_notes.md item T.2) just needs a value large enough not
    // to bite in practice, but it's still deployment-tunable rather than baked into source.
    public int EventCountPerCall { get; set; } = 5000;
}
