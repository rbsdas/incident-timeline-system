using System.IO;
using IncidentTimeline.Api;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;

namespace IncidentTimeline.Api.Tests;

public class GlobalExceptionHandlerTests
{
    [Fact]
    public async Task TryHandleAsync_UnmappedExceptionType_Returns500WithGenericErrorBody()
    {
        var sut = new GlobalExceptionHandler(NullLogger<GlobalExceptionHandler>.Instance);
        var context = new DefaultHttpContext
        {
            Response = { Body = new MemoryStream() }
        };

        var handled = await sut.TryHandleAsync(context, new InvalidOperationException("boom"), default);

        Assert.True(handled);
        Assert.Equal(StatusCodes.Status500InternalServerError, context.Response.StatusCode);
        Assert.StartsWith("application/json", context.Response.ContentType);

        context.Response.Body.Seek(0, SeekOrigin.Begin);
        var body = await new StreamReader(context.Response.Body).ReadToEndAsync();

        Assert.Contains("\"error\"", body);
        Assert.DoesNotContain("InvalidOperationException", body);
        Assert.DoesNotContain("boom", body);
    }
}
