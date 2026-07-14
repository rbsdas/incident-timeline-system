namespace IncidentTimeline.Reconstruction.Configuration;

public class ConfidentModeGateSettings
{
    public int MinDeploymentEvents { get; set; } = 1;
    public int MinEventCount { get; set; } = 15;
    public int MinSourceDiversity { get; set; } = 2;
    public int CorrelationWindowMinutes { get; set; } = 30;
}
