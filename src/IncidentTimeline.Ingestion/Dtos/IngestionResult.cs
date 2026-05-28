namespace IncidentTimeline.Ingestion.Dtos;

public class IngestionResult
{
    public int Ingested { get; set; }
    public int DuplicatesDropped { get; set; }
}
