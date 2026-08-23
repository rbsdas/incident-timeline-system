using System.Globalization;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace IncidentTimeline.Connectors.Seq;

/// <summary>
/// Thin adapter over Seq's Events API — verified against datalust/seq-api's
/// EventsResourceGroup/EventEntity source (GET /api/events with fromDateUtc/toDateUtc/count/
/// render query params, X-Seq-ApiKey auth header, Properties returned as a
/// [{"Name":..,"Value":..}] array rather than an object) rather than assumed from memory, per
/// the design doc's "verify before implementing" note. Deliberately not unit tested (no
/// branching logic beyond the failure-status log); verify with a manual smoke test against a
/// real Seq instance before merge.
/// </summary>
public sealed class SeqApiClient(
    HttpClient httpClient,
    IOptions<SeqConnectorSettings> options,
    ILogger<SeqApiClient> logger) : ISeqApiClient
{
    // Seq defaults `count` to 30 when the caller omits it — passing an explicit, generously
    // large value avoids silently truncating a real window's results. Not IOptions-configurable:
    // the "single call returns everything" v1 simplification (dev_notes.md item T.2) just needs
    // a value large enough not to bite in practice, not per-deployment tuning.
    private const int EventCountPerCall = 5000;

    private readonly SeqConnectorSettings _settings = options.Value;

    public async Task<string> QueryEventsAsync(DateTime fromUtc, DateTime toUtc, CancellationToken cancellationToken)
    {
        var baseUrl = _settings.BaseUrl.TrimEnd('/');

        // toDateUtc is exclusive on Seq's side (per the verified SDK doc comment), but this
        // system's window.end is documented as inclusive (api-spec.md) — nudge by the smallest
        // possible increment so an event exactly at the window boundary isn't silently dropped.
        var toExclusive = toUtc.AddTicks(1);

        var url = $"{baseUrl}/api/events" +
            $"?fromDateUtc={Uri.EscapeDataString(fromUtc.ToString("O", CultureInfo.InvariantCulture))}" +
            $"&toDateUtc={Uri.EscapeDataString(toExclusive.ToString("O", CultureInfo.InvariantCulture))}" +
            $"&render=true&count={EventCountPerCall}";

        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Add("X-Seq-ApiKey", _settings.ApiKey);

        using var response = await httpClient.SendAsync(request, cancellationToken);

        if (!response.IsSuccessStatusCode)
        {
            var body = await response.Content.ReadAsStringAsync(cancellationToken);
            logger.LogWarning(
                "Seq Events API returned {StatusCode}: {Body}", (int)response.StatusCode, body);
        }

        response.EnsureSuccessStatusCode();

        return await response.Content.ReadAsStringAsync(cancellationToken);
    }
}
