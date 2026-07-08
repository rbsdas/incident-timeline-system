using IncidentTimeline.Connectors.Models;
using IncidentTimeline.Connectors.Services;
using Microsoft.Extensions.DependencyInjection;

namespace IncidentTimeline.Connectors.Tests;

public class EventSourceConnectorResolverTests
{
    private class FakeConnector : IEventSourceConnector
    {
        public Task<IReadOnlyList<PulledEvent>> PullEventsAsync(
            TimeWindow window, string[]? services, string? sourceOverride = null,
            CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<PulledEvent>>([]);
    }

    private static IEventSourceConnectorResolver BuildResolver()
    {
        var services = new ServiceCollection();
        services.AddKeyedSingleton<IEventSourceConnector, FakeConnector>("mongodb");
        services.AddSingleton<IEventSourceConnectorResolver, EventSourceConnectorResolver>();
        return services.BuildServiceProvider().GetRequiredService<IEventSourceConnectorResolver>();
    }

    [Fact]
    public void Resolve_RegisteredType_ReturnsConnector()
    {
        var resolver = BuildResolver();

        var connector = resolver.Resolve("mongodb");

        Assert.IsType<FakeConnector>(connector);
    }

    [Fact]
    public void Resolve_TypeIsCaseInsensitive()
    {
        var resolver = BuildResolver();

        var connector = resolver.Resolve("MongoDB");

        Assert.IsType<FakeConnector>(connector);
    }

    [Fact]
    public void Resolve_UnregisteredType_ReturnsNull()
    {
        var resolver = BuildResolver();

        var connector = resolver.Resolve("file");

        Assert.Null(connector);
    }

    [Fact]
    public void Resolve_TypeHasWhitespacePadding_IsTrimmed()
    {
        var resolver = BuildResolver();

        var connector = resolver.Resolve("  mongodb  ");

        Assert.IsType<FakeConnector>(connector);
    }
}
