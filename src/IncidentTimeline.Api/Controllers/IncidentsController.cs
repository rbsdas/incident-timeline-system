using IncidentTimeline.Connectors.Exceptions;
using IncidentTimeline.Ingestion.Exceptions;
using IncidentTimeline.Reconstruction.Dtos;
using IncidentTimeline.Reconstruction.Services;
using Microsoft.AspNetCore.Mvc;

namespace IncidentTimeline.Api.Controllers;

[ApiController]
[Route("incidents")]
public class IncidentsController(
    IReconstructionService reconstructionService,
    IPullReconstructionService pullReconstructionService) : ControllerBase
{
    [HttpPost("reconstruct")]
    public async Task<IActionResult> Reconstruct(
        [FromBody] ReconstructRequest request,
        CancellationToken cancellationToken)
    {
        var windowError = ValidateWindow(request.Window);
        if (windowError is not null)
            return windowError;

        var response = await reconstructionService.ReconstructAsync(request, cancellationToken);
        if (response is null)
            return NotFound(new { error = $"Incident '{request.IncidentId}' not found." });
        return Ok(response);
    }

    [HttpPost("reconstruct/pull")]
    public async Task<IActionResult> ReconstructFromConnector(
        [FromBody] PullReconstructRequest request,
        CancellationToken cancellationToken)
    {
        var windowError = ValidateWindow(request.Window);
        if (windowError is not null)
            return windowError;

        if (string.IsNullOrWhiteSpace(request.Connector?.Type))
            return BadRequest(new { error = "connector.type is required" });

        try
        {
            var response = await pullReconstructionService.ReconstructFromConnectorAsync(request, cancellationToken);
            if (response is null)
                return NotFound(new { error = $"Incident '{request.IncidentId}' not found." });
            return Ok(response);
        }
        catch (UnknownConnectorTypeException ex)
        {
            return BadRequest(new { error = ex.Message });
        }
        catch (ConnectorUnavailableException ex)
        {
            return StatusCode(StatusCodes.Status502BadGateway, new { error = ex.Message });
        }
        catch (ConnectorTimeoutException ex)
        {
            return StatusCode(StatusCodes.Status504GatewayTimeout, new { error = ex.Message });
        }
        catch (InvalidTimestampException ex)
        {
            return BadRequest(new { error = ex.Message });
        }
        catch (InvalidSourceException ex)
        {
            return UnprocessableEntity(new { error = ex.Message });
        }
        catch (PulledDocumentFormatException ex)
        {
            return BadRequest(new { error = ex.Message });
        }
        catch (MaxItemsExceededException ex)
        {
            return StatusCode(StatusCodes.Status413PayloadTooLarge, new { error = ex.Message });
        }
    }

    private IActionResult? ValidateWindow(ReconstructWindowDto? window)
    {
        if (string.IsNullOrWhiteSpace(window?.Start) || string.IsNullOrWhiteSpace(window?.End))
            return BadRequest(new { error = "window.start and window.end are required" });

        if (!DateTime.TryParse(window.Start, null, System.Globalization.DateTimeStyles.RoundtripKind, out var from) ||
            !DateTime.TryParse(window.End, null, System.Globalization.DateTimeStyles.RoundtripKind, out var to))
            return BadRequest(new { error = "window.start and window.end must be valid ISO 8601 timestamps" });

        if (from > to)
            return BadRequest(new { error = "window.start must be before or equal to window.end" });

        return null;
    }

    [HttpGet]
    public async Task<IActionResult> ListIncidents(CancellationToken cancellationToken)
    {
        var incidents = await reconstructionService.ListIncidentsAsync(cancellationToken);
        return Ok(incidents);
    }

    [HttpGet("{incidentId}")]
    public async Task<IActionResult> GetIncident(string incidentId, CancellationToken cancellationToken)
    {
        var response = await reconstructionService.GetIncidentAsync(incidentId, cancellationToken);
        if (response is null)
            return NotFound(new { error = $"Incident '{incidentId}' not found." });
        return Ok(response);
    }

    [HttpPatch("{incidentId}")]
    public async Task<IActionResult> PatchIncident(
        string incidentId,
        [FromBody] PatchIncidentRequest request,
        CancellationToken cancellationToken)
    {
        var response = await reconstructionService.PatchIncidentAsync(incidentId, request, cancellationToken);
        if (response is null)
            return NotFound(new { error = $"Incident '{incidentId}' not found." });
        return Ok(response);
    }

    [HttpDelete("{incidentId}")]
    public async Task<IActionResult> DeleteIncident(string incidentId, CancellationToken cancellationToken)
    {
        var deleted = await reconstructionService.DeleteIncidentAsync(incidentId, cancellationToken);
        if (!deleted)
            return NotFound(new { error = $"Incident '{incidentId}' not found." });
        return NoContent();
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