using IncidentTimeline.Reconstruction.Dtos;
using IncidentTimeline.Reconstruction.Services;
using Microsoft.AspNetCore.Mvc;

namespace IncidentTimeline.Api.Controllers;

[ApiController]
[Route("incidents")]
public class IncidentsController(IReconstructionService reconstructionService) : ControllerBase
{
    [HttpPost("reconstruct")]
    public async Task<IActionResult> Reconstruct(
        [FromBody] ReconstructRequest request,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request.Window?.From) || string.IsNullOrWhiteSpace(request.Window?.To))
            return BadRequest(new { error = "window.from and window.to are required" });

        if (!DateTime.TryParse(request.Window.From, null, System.Globalization.DateTimeStyles.RoundtripKind, out var from) ||
            !DateTime.TryParse(request.Window.To, null, System.Globalization.DateTimeStyles.RoundtripKind, out var to))
            return BadRequest(new { error = "window.from and window.to must be valid ISO 8601 timestamps" });

        if (from > to)
            return BadRequest(new { error = "window.from must be before or equal to window.to" });

        var response = await reconstructionService.ReconstructAsync(request, cancellationToken);
        return Ok(response);
    }

    [HttpGet("{incidentId}")]
    public async Task<IActionResult> GetIncident(string incidentId, CancellationToken cancellationToken)
    {
        var response = await reconstructionService.GetIncidentAsync(incidentId, cancellationToken);
        if (response is null)
            return NotFound(new { error = $"Incident '{incidentId}' not found." });
        return Ok(response);
    }

    [HttpGet("{incidentId}/events")]
    public async Task<IActionResult> GetEvents(
        string incidentId,
        [FromQuery] string? type,
        [FromQuery] bool? anomaly,
        CancellationToken cancellationToken)
    {
        var result = await reconstructionService.GetEventsForIncidentAsync(incidentId, type, anomaly, cancellationToken);
        if (result is null)
            return NotFound(new { error = $"Incident '{incidentId}' not found." });
        return Ok(result);
    }
}