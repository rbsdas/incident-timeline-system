namespace IncidentTimeline.Sanitization.Configuration;

public class AnthropicSettings
{
    public string ApiKey { get; set; } = string.Empty;
    public string Model { get; set; } = "claude-sonnet-5";
    public int TimeoutSeconds { get; set; } = 30;
    public int MaxOutputTokens { get; set; } = 4096;
    public int MaxEventsForAnalysis { get; set; } = 500;
    public int MaxDetailCharsForAnalysis { get; set; } = 500;
}
