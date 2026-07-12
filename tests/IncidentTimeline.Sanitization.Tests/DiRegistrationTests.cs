using IncidentTimeline.Sanitization.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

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
}
