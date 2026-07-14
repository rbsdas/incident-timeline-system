using IncidentTimeline.Sanitization.Configuration;
using IncidentTimeline.Sanitization.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Moq;

namespace IncidentTimeline.Sanitization.Tests;

public class DiRegistrationTests
{
    [Fact]
    public void ISanitizationService_ResolvesAsSanitizationService()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<ISanitizationService, SanitizationService>();

        var provider = services.BuildServiceProvider();
        var resolved = provider.GetRequiredService<ISanitizationService>();

        Assert.IsType<SanitizationService>(resolved);
    }

    [Fact]
    public void ISanitizationService_ResolvedViaSingleton_ReturnsSameInstance()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<ISanitizationService, SanitizationService>();

        var provider = services.BuildServiceProvider();
        var first = provider.GetRequiredService<ISanitizationService>();
        var second = provider.GetRequiredService<ISanitizationService>();

        Assert.Same(first, second);
    }

    [Fact]
    public void IIncidentAIService_ResolvesAsAnthropicIncidentAIService()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(Mock.Of<IAnthropicMessagesClient>());
        services.AddSingleton(Options.Create(new AnthropicSettings()));
        services.AddSingleton<IIncidentAIService, AnthropicIncidentAIService>();

        var provider = services.BuildServiceProvider();
        var resolved = provider.GetRequiredService<IIncidentAIService>();

        Assert.IsType<AnthropicIncidentAIService>(resolved);
    }

    [Fact]
    public void IIncidentAIService_ResolvedViaSingleton_ReturnsSameInstance()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(Mock.Of<IAnthropicMessagesClient>());
        services.AddSingleton(Options.Create(new AnthropicSettings()));
        services.AddSingleton<IIncidentAIService, AnthropicIncidentAIService>();

        var provider = services.BuildServiceProvider();
        var first = provider.GetRequiredService<IIncidentAIService>();
        var second = provider.GetRequiredService<IIncidentAIService>();

        Assert.Same(first, second);
    }

    [Fact]
    public void IIncidentContextRetriever_ResolvesAsStaticIncidentContextRetriever()
    {
        var services = new ServiceCollection();
        services.AddSingleton(Options.Create(new StaticContextRetrieverSettings()));
        services.AddSingleton<IIncidentContextRetriever, StaticIncidentContextRetriever>();

        var provider = services.BuildServiceProvider();
        var resolved = provider.GetRequiredService<IIncidentContextRetriever>();

        Assert.IsType<StaticIncidentContextRetriever>(resolved);
    }

    [Fact]
    public void IIncidentContextRetriever_ResolvedViaSingleton_ReturnsSameInstance()
    {
        var services = new ServiceCollection();
        services.AddSingleton(Options.Create(new StaticContextRetrieverSettings()));
        services.AddSingleton<IIncidentContextRetriever, StaticIncidentContextRetriever>();

        var provider = services.BuildServiceProvider();
        var first = provider.GetRequiredService<IIncidentContextRetriever>();
        var second = provider.GetRequiredService<IIncidentContextRetriever>();

        Assert.Same(first, second);
    }
}
