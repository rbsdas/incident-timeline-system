using System.Net;
using System.Text.Json;
using Anthropic.Exceptions;
using IncidentTimeline.Core.Models;
using IncidentTimeline.Sanitization.Configuration;
using IncidentTimeline.Sanitization.Models;
using IncidentTimeline.Sanitization.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;

namespace IncidentTimeline.Sanitization.Tests;

public class AnthropicIncidentAIServiceTests
{
    private const string ValidConfidentJson = """
        {
          "summary": "A deployment triggered cascading errors.",
          "rootCauseHypotheses": [
            {
              "rank": 1,
              "confidence": "high",
              "description": "Deployment introduced a connection pool misconfiguration.",
              "triggerEvent": {
                "eventId": "evt-001",
                "timestamp": "2024-03-15T14:03:00Z",
                "service": "payment-api",
                "type": "deploy_start"
              }
            }
          ]
        }
        """;

    private static AnthropicIncidentAIService CreateSut(
        Mock<IAnthropicMessagesClient> client, AnthropicSettings? settings = null)
    {
        return new AnthropicIncidentAIService(
            client.Object,
            Options.Create(settings ?? new AnthropicSettings()),
            NullLogger<AnthropicIncidentAIService>.Instance);
    }

    private static SanitizedTimeline Timeline(params TimelineEventEntry[] events) => new()
    {
        IncidentId = "inc-1",
        WindowStart = new DateTime(2024, 3, 15, 14, 0, 0, DateTimeKind.Utc),
        WindowEnd = new DateTime(2024, 3, 15, 15, 0, 0, DateTimeKind.Utc),
        Services = ["payment-api"],
        Events = [.. events]
    };

    private static TimelineEventEntry Event(DateTime timestamp, bool? anomaly = null, string? id = null, string? detail = null) => new()
    {
        Id = id ?? Guid.NewGuid().ToString(),
        Timestamp = timestamp,
        Source = "logs",
        Service = "payment-api",
        Type = "error",
        Message = "something happened",
        Detail = detail,
        Anomaly = anomaly
    };

    [Fact]
    public async Task AnalyzeAsync_SuccessfulStructuredResponse_ReturnsConfidentModeAIResult()
    {
        var client = new Mock<IAnthropicMessagesClient>();
        client
            .Setup(c => c.CreateStructuredJsonAsync(
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(),
                It.IsAny<string>(), It.IsAny<int>(), It.IsAny<TimeSpan>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(ValidConfidentJson);

        var sut = CreateSut(client);
        var timeline = Timeline(Event(new DateTime(2024, 3, 15, 14, 3, 0, DateTimeKind.Utc), id: "evt-001"));

        var result = await sut.AnalyzeAsync(timeline, []);

        Assert.Equal(AIMode.Confident, result.Mode);
        Assert.Equal("A deployment triggered cascading errors.", result.Summary);
        Assert.Null(result.TruncatedEventCount);
        Assert.NotNull(result.RootCauseHypotheses);
        var hypothesis = Assert.Single(result.RootCauseHypotheses);
        Assert.Equal(1, hypothesis.Rank);
        Assert.Equal("high", hypothesis.Confidence);
        Assert.Equal("evt-001", hypothesis.TriggerEvent.EventId);
        Assert.Equal("payment-api", hypothesis.TriggerEvent.Service);
    }

    [Fact]
    public async Task AnalyzeAsync_MalformedJsonResponse_ReturnsUnavailableMode()
    {
        var client = new Mock<IAnthropicMessagesClient>();
        client
            .Setup(c => c.CreateStructuredJsonAsync(
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(),
                It.IsAny<string>(), It.IsAny<int>(), It.IsAny<TimeSpan>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync("{ not valid json");

        var sut = CreateSut(client);
        var timeline = Timeline(Event(new DateTime(2024, 3, 15, 14, 3, 0, DateTimeKind.Utc)));

        var result = await sut.AnalyzeAsync(timeline, []);

        Assert.Equal(AIMode.Unavailable, result.Mode);
        Assert.Equal("AI provider returned an unexpectedly-shaped response.", result.Reason);
    }

    [Fact]
    public async Task AnalyzeAsync_ClientThrows_ReturnsUnavailableMode()
    {
        var client = new Mock<IAnthropicMessagesClient>();
        client
            .Setup(c => c.CreateStructuredJsonAsync(
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(),
                It.IsAny<string>(), It.IsAny<int>(), It.IsAny<TimeSpan>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new HttpRequestException("simulated API failure"));

        var sut = CreateSut(client);
        var timeline = Timeline(Event(new DateTime(2024, 3, 15, 14, 3, 0, DateTimeKind.Utc)));

        var result = await sut.AnalyzeAsync(timeline, []);

        Assert.Equal(AIMode.Unavailable, result.Mode);
        Assert.Equal("AI provider request failed unexpectedly.", result.Reason);
    }

    [Fact]
    public async Task AnalyzeAsync_CallerCancellation_PropagatesInsteadOfMappingToUnavailable()
    {
        // Distinguishes caller-initiated cancellation (e.g. the ASP.NET request's own token
        // firing on client disconnect) from the internal timeout CTS firing — only the latter
        // is mapped to AIMode.Unavailable (see the `when (!cancellationToken.IsCancellationRequested)`
        // guard in AnalyzeAsync). A caller-cancelled request must propagate OperationCanceledException.
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var client = new Mock<IAnthropicMessagesClient>();
        client
            .Setup(c => c.CreateStructuredJsonAsync(
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(),
                It.IsAny<string>(), It.IsAny<int>(), It.IsAny<TimeSpan>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new OperationCanceledException(cts.Token));

        var sut = CreateSut(client);
        var timeline = Timeline(Event(new DateTime(2024, 3, 15, 14, 3, 0, DateTimeKind.Utc)));

        await Assert.ThrowsAsync<OperationCanceledException>(() => sut.AnalyzeAsync(timeline, [], cts.Token));
    }

    [Theory]
    [InlineData(typeof(AnthropicRateLimitException), "AI provider rate limit exceeded.")]
    [InlineData(typeof(AnthropicUnauthorizedException), "AI provider authentication failed.")]
    public async Task AnalyzeAsync_AnthropicApiExceptions_ReturnCuratedReason(Type exceptionType, string expectedReason)
    {
        var client = new Mock<IAnthropicMessagesClient>();
        var innerException = new HttpRequestException("simulated", null, HttpStatusCode.TooManyRequests);
        client
            .Setup(c => c.CreateStructuredJsonAsync(
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(),
                It.IsAny<string>(), It.IsAny<int>(), It.IsAny<TimeSpan>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync((Exception)Activator.CreateInstance(exceptionType, innerException)!);

        var sut = CreateSut(client);
        var timeline = Timeline(Event(new DateTime(2024, 3, 15, 14, 3, 0, DateTimeKind.Utc)));

        var result = await sut.AnalyzeAsync(timeline, []);

        Assert.Equal(AIMode.Unavailable, result.Mode);
        Assert.Equal(expectedReason, result.Reason);
    }

    [Fact]
    public async Task AnalyzeAsync_ResponseReferencesUnknownEventId_ReturnsUnavailableMode()
    {
        var client = new Mock<IAnthropicMessagesClient>();
        client
            .Setup(c => c.CreateStructuredJsonAsync(
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(),
                It.IsAny<string>(), It.IsAny<int>(), It.IsAny<TimeSpan>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(ValidConfidentJson);

        var sut = CreateSut(client);
        // ValidConfidentJson cites "evt-001" — the timeline event below has a different id.
        var timeline = Timeline(Event(new DateTime(2024, 3, 15, 14, 3, 0, DateTimeKind.Utc), id: "evt-999"));

        var result = await sut.AnalyzeAsync(timeline, []);

        Assert.Equal(AIMode.Unavailable, result.Mode);
        Assert.Equal("AI response referenced an event not present in the source timeline.", result.Reason);
    }

    [Fact]
    public async Task AnalyzeAsync_EmptyRootCauseHypotheses_ReturnsConfidentModeWithEmptyList()
    {
        const string json = """
            {
              "summary": "Insufficient distinguishing signal to rank a specific cause.",
              "rootCauseHypotheses": []
            }
            """;
        var client = new Mock<IAnthropicMessagesClient>();
        client
            .Setup(c => c.CreateStructuredJsonAsync(
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(),
                It.IsAny<string>(), It.IsAny<int>(), It.IsAny<TimeSpan>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(json);

        var sut = CreateSut(client);
        var timeline = Timeline(Event(new DateTime(2024, 3, 15, 14, 3, 0, DateTimeKind.Utc)));

        var result = await sut.AnalyzeAsync(timeline, []);

        Assert.Equal(AIMode.Confident, result.Mode);
        Assert.NotNull(result.RootCauseHypotheses);
        Assert.Empty(result.RootCauseHypotheses);
    }

    [Fact]
    public async Task AnalyzeAsync_TimelineExceedingCap_TruncatesAndReportsCount()
    {
        var client = new Mock<IAnthropicMessagesClient>();
        client
            .Setup(c => c.CreateStructuredJsonAsync(
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(),
                It.IsAny<string>(), It.IsAny<int>(), It.IsAny<TimeSpan>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(ValidConfidentJson);

        var settings = new AnthropicSettings { MaxEventsForAnalysis = 2 };
        var sut = CreateSut(client, settings);
        var baseTime = new DateTime(2024, 3, 15, 14, 0, 0, DateTimeKind.Utc);
        var timeline = Timeline(
            Event(baseTime, id: "evt-001"),
            Event(baseTime.AddMinutes(1)),
            Event(baseTime.AddMinutes(2)),
            Event(baseTime.AddMinutes(3)),
            Event(baseTime.AddMinutes(4)));

        var result = await sut.AnalyzeAsync(timeline, []);

        Assert.Equal(AIMode.Confident, result.Mode);
        Assert.Equal(3, result.TruncatedEventCount);
    }

    [Fact]
    public async Task AnalyzeAsync_TimelineExceedingCap_PrioritizesAnomalousEventsOverNonAnomalous()
    {
        var client = new Mock<IAnthropicMessagesClient>();
        string? capturedPrompt = null;
        client
            .Setup(c => c.CreateStructuredJsonAsync(
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(),
                It.IsAny<string>(), It.IsAny<int>(), It.IsAny<TimeSpan>(), It.IsAny<CancellationToken>()))
            .Callback<string, string, string, string, int, TimeSpan, CancellationToken>((_, userPrompt, _, _, _, _, _) => capturedPrompt = userPrompt)
            .ReturnsAsync(ValidConfidentJson);

        var settings = new AnthropicSettings { MaxEventsForAnalysis = 2 };
        var sut = CreateSut(client, settings);
        var baseTime = new DateTime(2024, 3, 15, 14, 0, 0, DateTimeKind.Utc);
        // Two non-anomalous events early, one anomalous event later — with a cap of 2 the
        // anomalous event must survive truncation even though it isn't chronologically earliest.
        // "evt-001" (cited by ValidConfidentJson) must be among the retained events or the new
        // triggerEvent cross-validation would reject this as-yet-unrelated response.
        var timeline = Timeline(
            Event(baseTime, id: "evt-001"),
            Event(baseTime.AddMinutes(1), id: "evt-normal-2"),
            Event(baseTime.AddMinutes(2), anomaly: true, id: "evt-anomaly"));

        var result = await sut.AnalyzeAsync(timeline, []);

        Assert.Equal(AIMode.Confident, result.Mode);
        Assert.Equal(1, result.TruncatedEventCount);
        Assert.NotNull(capturedPrompt);
        Assert.Contains("evt-anomaly", capturedPrompt);
        Assert.Contains("evt-001", capturedPrompt);
        Assert.DoesNotContain("evt-normal-2", capturedPrompt);
    }

    [Fact]
    public async Task AnalyzeAsync_EventHasDetail_IncludesDetailInPrompt()
    {
        var client = new Mock<IAnthropicMessagesClient>();
        string? capturedPrompt = null;
        client
            .Setup(c => c.CreateStructuredJsonAsync(
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(),
                It.IsAny<string>(), It.IsAny<int>(), It.IsAny<TimeSpan>(), It.IsAny<CancellationToken>()))
            .Callback<string, string, string, string, int, TimeSpan, CancellationToken>((_, userPrompt, _, _, _, _, _) => capturedPrompt = userPrompt)
            .ReturnsAsync(ValidConfidentJson);

        var sut = CreateSut(client);
        var timeline = Timeline(Event(
            new DateTime(2024, 3, 15, 14, 3, 0, DateTimeKind.Utc),
            id: "evt-001",
            detail: "NullReferenceException at PaymentProcessor.Charge"));

        await sut.AnalyzeAsync(timeline, []);

        Assert.NotNull(capturedPrompt);
        Assert.Contains("detail=\"NullReferenceException at PaymentProcessor.Charge\"", capturedPrompt);
    }

    [Fact]
    public async Task AnalyzeAsync_EventHasNoDetail_OmitsDetailFromPrompt()
    {
        var client = new Mock<IAnthropicMessagesClient>();
        string? capturedPrompt = null;
        client
            .Setup(c => c.CreateStructuredJsonAsync(
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(),
                It.IsAny<string>(), It.IsAny<int>(), It.IsAny<TimeSpan>(), It.IsAny<CancellationToken>()))
            .Callback<string, string, string, string, int, TimeSpan, CancellationToken>((_, userPrompt, _, _, _, _, _) => capturedPrompt = userPrompt)
            .ReturnsAsync(ValidConfidentJson);

        var sut = CreateSut(client);
        var timeline = Timeline(Event(new DateTime(2024, 3, 15, 14, 3, 0, DateTimeKind.Utc), id: "evt-001"));

        await sut.AnalyzeAsync(timeline, []);

        Assert.NotNull(capturedPrompt);
        Assert.DoesNotContain("detail=", capturedPrompt);
    }

    [Fact]
    public async Task AnalyzeAsync_DetailExceedsCap_TruncatesWithMarker()
    {
        var client = new Mock<IAnthropicMessagesClient>();
        string? capturedPrompt = null;
        client
            .Setup(c => c.CreateStructuredJsonAsync(
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(),
                It.IsAny<string>(), It.IsAny<int>(), It.IsAny<TimeSpan>(), It.IsAny<CancellationToken>()))
            .Callback<string, string, string, string, int, TimeSpan, CancellationToken>((_, userPrompt, _, _, _, _, _) => capturedPrompt = userPrompt)
            .ReturnsAsync(ValidConfidentJson);

        var settings = new AnthropicSettings { MaxDetailCharsForAnalysis = 10 };
        var sut = CreateSut(client, settings);
        var fullDetail = "0123456789ABCDEFGHIJ";
        var timeline = Timeline(Event(
            new DateTime(2024, 3, 15, 14, 3, 0, DateTimeKind.Utc),
            id: "evt-001",
            detail: fullDetail));

        await sut.AnalyzeAsync(timeline, []);

        Assert.NotNull(capturedPrompt);
        Assert.Contains("detail=\"0123456789…[truncated]\"", capturedPrompt);
        Assert.DoesNotContain(fullDetail, capturedPrompt);
    }

    [Fact]
    public void AIResult_JsonSerialization_ModeSerializesAsLowercaseString()
    {
        var result = new AIResult { Mode = AIMode.Confident, Summary = "x" };
        var options = new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

        var json = JsonSerializer.Serialize(result, options);

        Assert.Contains("\"mode\":\"confident\"", json);
        Assert.DoesNotContain("\"mode\":0", json);
    }

    [Fact]
    public async Task AnalyzeAsync_NonEmptyContext_IncludesReferenceIncidentsInPrompt()
    {
        var client = new Mock<IAnthropicMessagesClient>();
        string? capturedPrompt = null;
        client
            .Setup(c => c.CreateStructuredJsonAsync(
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(),
                It.IsAny<string>(), It.IsAny<int>(), It.IsAny<TimeSpan>(), It.IsAny<CancellationToken>()))
            .Callback<string, string, string, string, int, TimeSpan, CancellationToken>((_, userPrompt, _, _, _, _, _) => capturedPrompt = userPrompt)
            .ReturnsAsync(ValidConfidentJson);

        var sut = CreateSut(client);
        var timeline = Timeline(Event(new DateTime(2024, 3, 15, 14, 3, 0, DateTimeKind.Utc), id: "evt-001"));
        var context = new[] { new ReferenceIncident { IncidentId = "INC-1001", Summary = "A similar deployment-triggered cascade." } };

        await sut.AnalyzeAsync(timeline, context);

        Assert.NotNull(capturedPrompt);
        Assert.Contains("Similar past incidents", capturedPrompt);
        Assert.Contains("INC-1001: A similar deployment-triggered cascade.", capturedPrompt);
    }

    [Fact]
    public async Task AnalyzeAsync_EmptyContext_OmitsReferenceIncidentsSectionFromPrompt()
    {
        var client = new Mock<IAnthropicMessagesClient>();
        string? capturedPrompt = null;
        client
            .Setup(c => c.CreateStructuredJsonAsync(
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(),
                It.IsAny<string>(), It.IsAny<int>(), It.IsAny<TimeSpan>(), It.IsAny<CancellationToken>()))
            .Callback<string, string, string, string, int, TimeSpan, CancellationToken>((_, userPrompt, _, _, _, _, _) => capturedPrompt = userPrompt)
            .ReturnsAsync(ValidConfidentJson);

        var sut = CreateSut(client);
        var timeline = Timeline(Event(new DateTime(2024, 3, 15, 14, 3, 0, DateTimeKind.Utc), id: "evt-001"));

        await sut.AnalyzeAsync(timeline, []);

        Assert.NotNull(capturedPrompt);
        Assert.DoesNotContain("Similar past incidents", capturedPrompt);
    }

    [Fact]
    public async Task AnalyzeAsync_NonEmptyContext_ConfidentMode_EchoesReferenceIncidentsOnResult()
    {
        var client = new Mock<IAnthropicMessagesClient>();
        client
            .Setup(c => c.CreateStructuredJsonAsync(
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(),
                It.IsAny<string>(), It.IsAny<int>(), It.IsAny<TimeSpan>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(ValidConfidentJson);

        var sut = CreateSut(client);
        var timeline = Timeline(Event(new DateTime(2024, 3, 15, 14, 3, 0, DateTimeKind.Utc), id: "evt-001"));
        var context = new[] { new ReferenceIncident { IncidentId = "INC-1001", Summary = "A similar deployment-triggered cascade.", Similarity = 0.8 } };

        var result = await sut.AnalyzeAsync(timeline, context);

        Assert.Equal(AIMode.Confident, result.Mode);
        Assert.NotNull(result.ReferenceIncidents);
        var echoed = Assert.Single(result.ReferenceIncidents);
        Assert.Equal("INC-1001", echoed.IncidentId);
        Assert.Equal(0.8, echoed.Similarity);
    }

    [Fact]
    public async Task AnalyzeAsync_NonEmptyContext_UnavailableMode_EchoesReferenceIncidentsOnResult()
    {
        var client = new Mock<IAnthropicMessagesClient>();
        client
            .Setup(c => c.CreateStructuredJsonAsync(
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(),
                It.IsAny<string>(), It.IsAny<int>(), It.IsAny<TimeSpan>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync("{ not valid json");

        var sut = CreateSut(client);
        var timeline = Timeline(Event(new DateTime(2024, 3, 15, 14, 3, 0, DateTimeKind.Utc)));
        var context = new[] { new ReferenceIncident { IncidentId = "INC-1001", Summary = "A similar deployment-triggered cascade." } };

        var result = await sut.AnalyzeAsync(timeline, context);

        Assert.Equal(AIMode.Unavailable, result.Mode);
        Assert.NotNull(result.ReferenceIncidents);
        Assert.Equal("INC-1001", Assert.Single(result.ReferenceIncidents).IncidentId);
    }

    [Fact]
    public async Task AnalyzeAsync_EmptyContext_ReferenceIncidentsIsNullOnResult()
    {
        var client = new Mock<IAnthropicMessagesClient>();
        client
            .Setup(c => c.CreateStructuredJsonAsync(
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(),
                It.IsAny<string>(), It.IsAny<int>(), It.IsAny<TimeSpan>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(ValidConfidentJson);

        var sut = CreateSut(client);
        var timeline = Timeline(Event(new DateTime(2024, 3, 15, 14, 3, 0, DateTimeKind.Utc), id: "evt-001"));

        var result = await sut.AnalyzeAsync(timeline, []);

        Assert.Null(result.ReferenceIncidents);
    }

    [Fact]
    public async Task AnalyzeAsync_NullContext_TreatsAsEmptyContextWithoutThrowing()
    {
        // context is a legitimately nullable parameter — AnalyzeAsync's never-throws guarantee
        // covers a null context the same as an empty one, never an ArgumentNullException.
        var client = new Mock<IAnthropicMessagesClient>();
        client
            .Setup(c => c.CreateStructuredJsonAsync(
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(),
                It.IsAny<string>(), It.IsAny<int>(), It.IsAny<TimeSpan>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(ValidConfidentJson);

        var sut = CreateSut(client);
        var timeline = Timeline(Event(new DateTime(2024, 3, 15, 14, 3, 0, DateTimeKind.Utc), id: "evt-001"));

        var result = await sut.AnalyzeAsync(timeline, null);

        Assert.Equal(AIMode.Confident, result.Mode);
        Assert.Null(result.ReferenceIncidents);
    }

    [Fact]
    public void AIResult_JsonSerialization_ReferenceIncidentsSerializeWithCamelCaseNames()
    {
        var result = new AIResult
        {
            Mode = AIMode.Confident,
            ReferenceIncidents = [new ReferenceIncident { IncidentId = "INC-1001", Summary = "x", Similarity = 0.5 }]
        };
        var options = new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

        var json = JsonSerializer.Serialize(result, options);

        Assert.Contains("\"referenceIncidents\":[{\"incidentId\":\"INC-1001\",\"summary\":\"x\",\"similarity\":0.5}]", json);
    }
}
