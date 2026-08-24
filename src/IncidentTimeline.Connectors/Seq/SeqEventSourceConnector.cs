using System.Globalization;
using System.Text.Json;
using IncidentTimeline.Connectors.Exceptions;
using IncidentTimeline.Connectors.Models;
using IncidentTimeline.Connectors.Services;
using Microsoft.Extensions.Options;

namespace IncidentTimeline.Connectors.Seq;

/// <summary>
/// Second IEventSourceConnector implementation. Pulls from a Seq instance's Events API over
/// HTTP/JSON — no shared mapping abstraction with the Mongo connector's BsonDocument-coupled
/// IConnectorEventMapper (dev_notes.md Parked Item 6 defers a real mapping-profile layer as its
/// own future item), so Seq owns its mapping logic directly here.
/// </summary>
public class SeqEventSourceConnector(
    ISeqApiClient apiClient,
    IOptions<SeqConnectorSettings> options) : IEventSourceConnector
{
    private readonly SeqConnectorSettings _settings = options.Value;

    public async Task<IReadOnlyList<PulledEvent>> PullEventsAsync(
        TimeWindow window,
        string[]? services,
        string? sourceOverride = null,
        CancellationToken cancellationToken = default)
    {
        string json;
        try
        {
            json = await apiClient.QueryEventsAsync(window.Start, window.End, cancellationToken);
        }
        catch (TaskCanceledException ex) when (ex.InnerException is TimeoutException)
        {
            throw new ConnectorTimeoutException(
                $"Pulling events from Seq timed out after {_settings.TimeoutSeconds}s.", ex);
        }
        catch (HttpRequestException ex)
        {
            // Covers unreachable/DNS/connection-refused and any non-success status Seq
            // returns, including a 401/403 auth failure — from the API caller's perspective
            // both are equally unactionable, and SeqApiClient already logged the real status
            // server-side. See mvp-3rdparty-readiness-design.md §1's Error Handling note.
            throw new ConnectorUnavailableException("Could not reach the configured Seq instance.", ex);
        }
        catch (InvalidOperationException ex)
        {
            // HttpClient throws this (not HttpRequestException) when the request URI isn't
            // absolute and no BaseAddress is set — the shape a blank/malformed
            // SeqConnector:BaseUrl takes. Not startup-validated (Seq is opt-in per request,
            // same as MongoConnector), so this is only discovered on first real use.
            throw new ConnectorUnavailableException(
                "Could not reach the configured Seq instance — check SeqConnector:BaseUrl.", ex);
        }

        List<SeqEventDto>? parsed;
        try
        {
            parsed = JsonSerializer.Deserialize<List<SeqEventDto>>(json);
        }
        catch (JsonException ex)
        {
            throw new PulledDocumentFormatException($"Seq returned an unexpected response shape: {ex.Message}");
        }

        var mapped = (parsed ?? []).Select(MapEvent).ToList();
        return FilterByServices(mapped, services);
    }

    private PulledEvent MapEvent(SeqEventDto dto)
    {
        if (string.IsNullOrWhiteSpace(dto.Timestamp))
            throw new PulledDocumentFormatException("Seq event is missing a 'Timestamp' field.");

        // Presence isn't enough — validate parseability here too, matching
        // IdentityEventMapper's validation depth for the Mongo connector, rather than
        // deferring entirely to IngestionService.Map's downstream InvalidTimestampException.
        if (!DateTime.TryParse(dto.Timestamp, null, DateTimeStyles.RoundtripKind, out _))
            throw new PulledDocumentFormatException($"Seq event has an unparseable 'Timestamp' field: '{dto.Timestamp}'.");

        return new PulledEvent
        {
            Timestamp = dto.Timestamp,
            Source = "logs",
            Service = ExtractService(dto.Properties),
            Type = MapLevel(dto.Level),
            Message = TruncateMessage(dto.RenderedMessage ?? string.Empty),
            Anomaly = null
        };
    }

    private string TruncateMessage(string message) =>
        message.Length > _settings.MaxMessageChars
            ? message[.._settings.MaxMessageChars] + "…[truncated]"
            : message;

    private string ExtractService(List<SeqPropertyDto>? properties)
    {
        var match = properties?.FirstOrDefault(p =>
            string.Equals(p.Name, _settings.ServicePropertyName, StringComparison.OrdinalIgnoreCase));
        return match is null ? string.Empty : ExtractPropertyValue(match.Value);
    }

    private static string ExtractPropertyValue(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.String => value.GetString() ?? string.Empty,
        JsonValueKind.Null or JsonValueKind.Undefined => string.Empty,
        _ => value.GetRawText()
    };

    private static string MapLevel(string? level) => level?.ToLowerInvariant() switch
    {
        "warning" => "warn",
        "error" or "fatal" => "error",
        // Verbose/Debug/Information, and null (Seq's own "informational" default per
        // EventEntity.Level's doc comment) all collapse to "info".
        _ => "info"
    };

    private static IReadOnlyList<PulledEvent> FilterByServices(List<PulledEvent> events, string[]? services)
    {
        if (services is not { Length: > 0 })
            return events;

        var wanted = services.Select(s => s.ToLowerInvariant()).ToHashSet();
        return events.Where(e => wanted.Contains(e.Service.ToLowerInvariant())).ToList();
    }
}

/// <summary>Deserialization shape for one event in Seq's /api/events JSON array response.</summary>
internal sealed class SeqEventDto
{
    public string? Timestamp { get; set; }
    public string? Level { get; set; }
    public string? RenderedMessage { get; set; }
    public List<SeqPropertyDto>? Properties { get; set; }
}

/// <summary>
/// A single Seq event property. Matches datalust/seq-api's EventPropertyPart shape — Seq
/// returns Properties as an array of {Name, Value} objects, not a JSON object/dictionary.
/// </summary>
internal sealed class SeqPropertyDto
{
    public string? Name { get; set; }
    public JsonElement Value { get; set; }
}
