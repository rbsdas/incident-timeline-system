using IncidentTimeline.Ingestion.Dtos;
using IncidentTimeline.Ingestion.Exceptions;
using IncidentTimeline.Ingestion.Services;
using Microsoft.AspNetCore.Mvc;

namespace IncidentTimeline.Api.Controllers;

[ApiController]
[Route("events")]
public class EventsController(IIngestionService ingestionService) : ControllerBase
{
    [HttpPost("ingest")]
    public async Task<IActionResult> Ingest([FromBody] IngestRequest request, CancellationToken cancellationToken)
    {
        if (request.Events.Count == 0)
            return BadRequest(new { error = "events array must not be empty" });

        try
        {
            var result = await ingestionService.IngestAsync(request.Events, cancellationToken);
            return Ok(result);
        }
        catch (InvalidTimestampException ex)
        {
            return BadRequest(new { error = ex.Message });
        }
        catch (InvalidSourceException ex)
        {
            return UnprocessableEntity(new { error = ex.Message });
        }
        catch (MaxItemsExceededException ex)
        {
            return StatusCode(StatusCodes.Status413PayloadTooLarge, new { error = ex.Message });
        }
    }
}
