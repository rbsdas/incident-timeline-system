using System.Text.Encodings.Web;
using System.Text.Json;
using IncidentTimeline.Api.Authentication;
using IncidentTimeline.Api.Configuration;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Moq;

namespace IncidentTimeline.Api.Tests.Authentication;

public class ApiKeyAuthenticationHandlerTests
{
    private const string ConfiguredKey = "correct-key-value";

    private static async Task<ApiKeyAuthenticationHandler> CreateHandlerAsync(HttpContext httpContext)
    {
        var schemeOptionsMonitor = new Mock<IOptionsMonitor<ApiKeyAuthenticationSchemeOptions>>();
        schemeOptionsMonitor
            .Setup(m => m.Get(It.IsAny<string>()))
            .Returns(new ApiKeyAuthenticationSchemeOptions());

        var handler = new ApiKeyAuthenticationHandler(
            schemeOptionsMonitor.Object,
            LoggerFactory.Create(_ => { }),
            UrlEncoder.Default,
            Options.Create(new ApiKeySettings { Key = ConfiguredKey }));

        var scheme = new AuthenticationScheme(
            ApiKeyAuthenticationDefaults.AuthenticationScheme,
            null,
            typeof(ApiKeyAuthenticationHandler));

        await handler.InitializeAsync(scheme, httpContext);
        return handler;
    }

    [Fact]
    public async Task AuthenticateAsync_NoHeader_Fails()
    {
        var httpContext = new DefaultHttpContext();

        var handler = await CreateHandlerAsync(httpContext);
        var result = await handler.AuthenticateAsync();

        Assert.False(result.Succeeded);
    }

    [Fact]
    public async Task AuthenticateAsync_WrongKey_Fails()
    {
        var httpContext = new DefaultHttpContext();
        httpContext.Request.Headers[ApiKeyAuthenticationDefaults.HeaderName] = "wrong-key-value";

        var handler = await CreateHandlerAsync(httpContext);
        var result = await handler.AuthenticateAsync();

        Assert.False(result.Succeeded);
    }

    [Fact]
    public async Task AuthenticateAsync_CorrectKey_Succeeds()
    {
        var httpContext = new DefaultHttpContext();
        httpContext.Request.Headers[ApiKeyAuthenticationDefaults.HeaderName] = ConfiguredKey;

        var handler = await CreateHandlerAsync(httpContext);
        var result = await handler.AuthenticateAsync();

        Assert.True(result.Succeeded);
    }

    [Fact]
    public async Task ChallengeAsync_WritesUnauthorizedWithErrorBody()
    {
        var httpContext = new DefaultHttpContext();
        var responseBody = new MemoryStream();
        httpContext.Response.Body = responseBody;

        var handler = await CreateHandlerAsync(httpContext);
        await handler.ChallengeAsync(null);

        Assert.Equal(StatusCodes.Status401Unauthorized, httpContext.Response.StatusCode);

        responseBody.Seek(0, SeekOrigin.Begin);
        using var document = await JsonDocument.ParseAsync(responseBody);
        Assert.Equal(
            "Missing or invalid API key.",
            document.RootElement.GetProperty("error").GetString());
    }
}
