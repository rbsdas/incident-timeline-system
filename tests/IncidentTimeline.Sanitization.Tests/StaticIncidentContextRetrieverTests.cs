using IncidentTimeline.Sanitization.Configuration;
using IncidentTimeline.Sanitization.Models;
using IncidentTimeline.Sanitization.Services;
using Microsoft.Extensions.Options;

namespace IncidentTimeline.Sanitization.Tests;

public class StaticIncidentContextRetrieverTests
{
    private static StaticIncidentContextRetriever CreateSut(int maxResults = 3) =>
        new(Options.Create(new StaticContextRetrieverSettings { MaxResults = maxResults }));

    private static SanitizedTimeline Timeline(string[] services, string[] eventTypes) => new()
    {
        IncidentId = "inc-1",
        WindowStart = new DateTime(2024, 3, 15, 14, 0, 0, DateTimeKind.Utc),
        WindowEnd = new DateTime(2024, 3, 15, 15, 0, 0, DateTimeKind.Utc),
        Services = [.. services],
        Events = [.. eventTypes.Select(t => new TimelineEventEntry
        {
            Id = Guid.NewGuid().ToString(),
            Timestamp = new DateTime(2024, 3, 15, 14, 3, 0, DateTimeKind.Utc),
            Source = "logs",
            Service = services.Length > 0 ? services[0] : "unknown",
            Type = t,
            Message = "event"
        })]
    };

    [Fact]
    public async Task GetRelevantContextAsync_OverlappingServicesAndTypes_ReturnsMatchesWithPositiveSimilarity()
    {
        var sut = CreateSut();
        var timeline = Timeline(["payment-api", "order-processor"], ["deploy_start", "error", "warn"]);

        var result = (await sut.GetRelevantContextAsync(timeline)).ToList();

        Assert.NotEmpty(result);
        Assert.All(result, r => Assert.True(r.Similarity > 0));
    }

    [Fact]
    public async Task GetRelevantContextAsync_NoServiceOrTypeOverlap_ReturnsEmpty()
    {
        var sut = CreateSut();
        var timeline = Timeline(["totally-unknown-service"], ["totally_unknown_type"]);

        var result = await sut.GetRelevantContextAsync(timeline);

        Assert.Empty(result);
    }

    [Fact]
    public async Task GetRelevantContextAsync_ServicesOnlyOverlapWithNoEvents_ReturnsMatchesWithPositiveSimilarity()
    {
        // SanitizedTimeline.Services and Events are independent lists — an empty Events list
        // (zero type overlap) must not suppress a services-only match.
        var sut = CreateSut();
        var timeline = Timeline(["payment-api"], []);

        var result = (await sut.GetRelevantContextAsync(timeline)).ToList();

        Assert.NotEmpty(result);
        Assert.All(result, r => Assert.True(r.Similarity > 0));
    }

    [Fact]
    public async Task GetRelevantContextAsync_MultipleMatches_OrderedDescendingBySimilarity()
    {
        var sut = CreateSut(maxResults: 10);
        var timeline = Timeline(["payment-api", "order-processor"], ["deploy_start", "error", "warn"]);

        var result = (await sut.GetRelevantContextAsync(timeline)).ToList();

        Assert.True(result.Count >= 2);
        for (var i = 0; i < result.Count - 1; i++)
            Assert.True(result[i].Similarity >= result[i + 1].Similarity);
    }

    [Fact]
    public async Task GetRelevantContextAsync_MoreMatchesThanMaxResults_IsCapped()
    {
        var sut = CreateSut(maxResults: 2);
        var timeline = Timeline(["payment-api", "order-processor"], ["deploy_start", "error", "warn"]);

        var result = (await sut.GetRelevantContextAsync(timeline)).ToList();

        Assert.Equal(2, result.Count);
        // INC-1001 (score 0.8) and INC-1006 (score 0.75) are the unambiguous top two for this
        // timeline — no other corpus entry ties either score, so this is deterministic.
        Assert.Contains(result, r => r.IncidentId == "INC-1001");
        Assert.Contains(result, r => r.IncidentId == "INC-1006");
    }

    [Fact]
    public async Task GetRelevantContextAsync_MatchedEntry_PassesThroughIncidentIdAndSummaryUnchanged()
    {
        var sut = CreateSut(maxResults: 1);
        var timeline = Timeline(["payment-api", "order-processor"], ["deploy_start", "error", "warn"]);

        var result = (await sut.GetRelevantContextAsync(timeline)).ToList();

        var top = Assert.Single(result);
        Assert.Equal("INC-1001", top.IncidentId);
        Assert.Equal(
            "A payment-api deployment introduced a connection pool misconfiguration, causing a queue depth spike and cascading errors in order-processor; recovered within 12 minutes of rollback.",
            top.Summary);
    }

    [Fact]
    public async Task GetRelevantContextAsync_KnownInput_ComputesExactSimilarityScore()
    {
        // auth-service + deploy_start isolates INC-1004 (service+type match: (1+1)/4 = 0.5),
        // an exact binary-representable value — pins the normalization arithmetic itself,
        // not just relative ordering.
        var sut = CreateSut(maxResults: 10);
        var timeline = Timeline(["auth-service"], ["deploy_start"]);

        var result = (await sut.GetRelevantContextAsync(timeline)).ToList();

        var match = result.Single(r => r.IncidentId == "INC-1004");
        Assert.Equal(0.5, match.Similarity);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public async Task GetRelevantContextAsync_MaxResultsZeroOrNegative_ReturnsEmpty(int maxResults)
    {
        var sut = CreateSut(maxResults);
        var timeline = Timeline(["payment-api", "order-processor"], ["deploy_start", "error", "warn"]);

        var result = await sut.GetRelevantContextAsync(timeline);

        Assert.Empty(result);
    }

    [Fact]
    public async Task GetRelevantContextAsync_DuplicateServicesInTimeline_DedupedCorrectly()
    {
        var sut = CreateSut(maxResults: 10);
        var singleServiceTimeline = Timeline(["payment-api"], []);
        var duplicatedServiceTimeline = Timeline(["payment-api", "payment-api"], []);

        var singleResult = (await sut.GetRelevantContextAsync(singleServiceTimeline)).ToList();
        var duplicatedResult = (await sut.GetRelevantContextAsync(duplicatedServiceTimeline)).ToList();

        Assert.Equal(
            singleResult.Select(r => (r.IncidentId, r.Similarity)),
            duplicatedResult.Select(r => (r.IncidentId, r.Similarity)));
    }
}
