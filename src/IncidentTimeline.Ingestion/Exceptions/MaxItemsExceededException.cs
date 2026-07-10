namespace IncidentTimeline.Ingestion.Exceptions;

public class MaxItemsExceededException(int count, int maxItems)
    : Exception($"Batch of {count} events exceeds the configured maximum of {maxItems}.")
{
    public int Count { get; } = count;
    public int MaxItems { get; } = maxItems;
}
