using IncidentTimeline.Connectors.Exceptions;
using IncidentTimeline.Connectors.Models;
using IncidentTimeline.Connectors.Seq;
using Microsoft.Extensions.Options;
using Moq;

namespace IncidentTimeline.Connectors.Tests;

public class SeqEventSourceConnectorTests
{
    private static readonly TimeWindow Window = new(
        new DateTime(2026, 3, 15, 14, 0, 0, DateTimeKind.Utc),
        new DateTime(2026, 3, 15, 14, 30, 0, DateTimeKind.Utc));

    private static SeqEventSourceConnector CreateSut(
        Mock<ISeqApiClient> apiClient, SeqConnectorSettings? settings = null) =>
        new(apiClient.Object, Options.Create(settings ?? new SeqConnectorSettings()));

    private static Mock<ISeqApiClient> ClientReturning(string json)
    {
        var client = new Mock<ISeqApiClient>();
        client
            .Setup(c => c.QueryEventsAsync(It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(json);
        return client;
    }

    private static string EventJson(
        string timestamp = "2026-03-15T14:03:00.0000000Z",
        string level = "Error",
        string message = "Payment gateway timeout.",
        string? servicePropertyName = "Service",
        string? serviceValue = "payment-api") =>
        $$"""
        [
          {
            "Timestamp": "{{timestamp}}",
            "Level": "{{level}}",
            "RenderedMessage": "{{message}}",
            "Properties": [
              { "Name": "{{servicePropertyName}}", "Value": "{{serviceValue}}" }
            ]
          }
        ]
        """;

    [Theory]
    [InlineData("Verbose", "info")]
    [InlineData("Debug", "info")]
    [InlineData("Information", "info")]
    [InlineData("Warning", "warn")]
    [InlineData("Error", "error")]
    [InlineData("Fatal", "error")]
    public async Task PullEventsAsync_LevelMapping_CollapsesToSchemaTypes(string seqLevel, string expectedType)
    {
        var client = ClientReturning(EventJson(level: seqLevel));
        var sut = CreateSut(client);

        var result = await sut.PullEventsAsync(Window, null);

        Assert.Equal(expectedType, Assert.Single(result).Type);
    }

    [Fact]
    public async Task PullEventsAsync_ServicePropertyPresent_ExtractsValue()
    {
        var client = ClientReturning(EventJson(servicePropertyName: "Service", serviceValue: "order-processor"));
        var sut = CreateSut(client, new SeqConnectorSettings { ServicePropertyName = "Service" });

        var result = await sut.PullEventsAsync(Window, null);

        Assert.Equal("order-processor", Assert.Single(result).Service);
    }

    [Fact]
    public async Task PullEventsAsync_ServicePropertyAbsent_ReturnsEmptyServiceNotError()
    {
        var client = ClientReturning(EventJson(servicePropertyName: "Application", serviceValue: "payment-api"));
        var sut = CreateSut(client, new SeqConnectorSettings { ServicePropertyName = "Service" });

        var result = await sut.PullEventsAsync(Window, null);

        Assert.Equal(string.Empty, Assert.Single(result).Service);
    }

    [Fact]
    public async Task PullEventsAsync_ServicesFilterMatches_ReturnsEvent()
    {
        var client = ClientReturning(EventJson(serviceValue: "payment-api"));
        var sut = CreateSut(client);

        var result = await sut.PullEventsAsync(Window, ["payment-api"]);

        Assert.Single(result);
    }

    [Fact]
    public async Task PullEventsAsync_ServicesFilterMixedCase_MatchesCaseInsensitively()
    {
        var client = ClientReturning(EventJson(serviceValue: "Payment-API"));
        var sut = CreateSut(client);

        var result = await sut.PullEventsAsync(Window, ["payment-api"]);

        Assert.Single(result);
    }

    [Fact]
    public async Task PullEventsAsync_ServicesFilterNoMatch_ReturnsEmpty()
    {
        var client = ClientReturning(EventJson(serviceValue: "payment-api"));
        var sut = CreateSut(client);

        var result = await sut.PullEventsAsync(Window, ["order-processor"]);

        Assert.Empty(result);
    }

    [Fact]
    public async Task PullEventsAsync_SourceAlwaysLogs()
    {
        var client = ClientReturning(EventJson());
        var sut = CreateSut(client);

        var result = await sut.PullEventsAsync(Window, null);

        Assert.Equal("logs", Assert.Single(result).Source);
    }

    [Fact]
    public async Task PullEventsAsync_AnomalyAlwaysNull()
    {
        var client = ClientReturning(EventJson());
        var sut = CreateSut(client);

        var result = await sut.PullEventsAsync(Window, null);

        Assert.Null(Assert.Single(result).Anomaly);
    }

    [Fact]
    public async Task PullEventsAsync_MessageUnderCap_PassedThroughUnchanged()
    {
        var client = ClientReturning(EventJson(message: "short message"));
        var sut = CreateSut(client, new SeqConnectorSettings { MaxMessageChars = 500 });

        var result = await sut.PullEventsAsync(Window, null);

        Assert.Equal("short message", Assert.Single(result).Message);
    }

    [Fact]
    public async Task PullEventsAsync_MessageOverCap_TruncatedWithMarker()
    {
        var longMessage = new string('x', 20);
        var client = ClientReturning(EventJson(message: longMessage));
        var sut = CreateSut(client, new SeqConnectorSettings { MaxMessageChars = 10 });

        var result = await sut.PullEventsAsync(Window, null);

        Assert.Equal(new string('x', 10) + "…[truncated]", Assert.Single(result).Message);
    }

    [Fact]
    public async Task PullEventsAsync_MissingTimestamp_ThrowsPulledDocumentFormatException()
    {
        const string json = """
            [
              {
                "Level": "Error",
                "RenderedMessage": "no timestamp here",
                "Properties": []
              }
            ]
            """;
        var client = ClientReturning(json);
        var sut = CreateSut(client);

        await Assert.ThrowsAsync<PulledDocumentFormatException>(() => sut.PullEventsAsync(Window, null));
    }

    [Fact]
    public async Task PullEventsAsync_MalformedJson_ThrowsPulledDocumentFormatException()
    {
        var client = ClientReturning("{ not valid json");
        var sut = CreateSut(client);

        await Assert.ThrowsAsync<PulledDocumentFormatException>(() => sut.PullEventsAsync(Window, null));
    }

    [Fact]
    public async Task PullEventsAsync_UnparseableTimestamp_ThrowsPulledDocumentFormatException()
    {
        var client = ClientReturning(EventJson(timestamp: "not-a-real-timestamp"));
        var sut = CreateSut(client);

        await Assert.ThrowsAsync<PulledDocumentFormatException>(() => sut.PullEventsAsync(Window, null));
    }

    [Fact]
    public async Task PullEventsAsync_InvalidBaseUrl_ThrowsConnectorUnavailableException()
    {
        var client = new Mock<ISeqApiClient>();
        client
            .Setup(c => c.QueryEventsAsync(It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException(
                "An invalid request URI was provided. Either the request URI must be an " +
                "absolute URI or BaseAddress must be set."));
        var sut = CreateSut(client);

        await Assert.ThrowsAsync<ConnectorUnavailableException>(() => sut.PullEventsAsync(Window, null));
    }

    [Fact]
    public async Task PullEventsAsync_ConnectionFailure_ThrowsConnectorUnavailableException()
    {
        var client = new Mock<ISeqApiClient>();
        client
            .Setup(c => c.QueryEventsAsync(It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new HttpRequestException("simulated connection failure"));
        var sut = CreateSut(client);

        await Assert.ThrowsAsync<ConnectorUnavailableException>(() => sut.PullEventsAsync(Window, null));
    }

    [Fact]
    public async Task PullEventsAsync_AuthenticationFailure_ThrowsConnectorUnavailableException()
    {
        var client = new Mock<ISeqApiClient>();
        client
            .Setup(c => c.QueryEventsAsync(It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new HttpRequestException(
                "simulated auth failure", null, System.Net.HttpStatusCode.Unauthorized));
        var sut = CreateSut(client);

        await Assert.ThrowsAsync<ConnectorUnavailableException>(() => sut.PullEventsAsync(Window, null));
    }

    [Fact]
    public async Task PullEventsAsync_OwnTimeoutElapsed_ThrowsConnectorTimeoutException()
    {
        var client = new Mock<ISeqApiClient>();
        client
            .Setup(c => c.QueryEventsAsync(It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new TaskCanceledException("simulated HttpClient.Timeout", new TimeoutException()));
        var sut = CreateSut(client);

        await Assert.ThrowsAsync<ConnectorTimeoutException>(() => sut.PullEventsAsync(Window, null));
    }

    [Fact]
    public async Task PullEventsAsync_CallerCancels_PropagatesTaskCanceledExceptionUnchanged()
    {
        var client = new Mock<ISeqApiClient>();
        client
            .Setup(c => c.QueryEventsAsync(It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new TaskCanceledException("simulated caller cancellation"));
        var sut = CreateSut(client);

        var ex = await Assert.ThrowsAsync<TaskCanceledException>(() => sut.PullEventsAsync(Window, null));
        Assert.Null(ex.InnerException);
    }
}
