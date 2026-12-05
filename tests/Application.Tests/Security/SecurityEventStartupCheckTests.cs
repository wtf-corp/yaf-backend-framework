using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using YAF.Application;
using YAF.Application.Security;

namespace Application.Tests.Security;

public sealed class SecurityEventStartupCheckTests
{
    [Fact]
    public async Task HostWithoutALoggerFactory_FailsStartupNamingIt()
    {
        var start = () => StartingAsync(Bare(services => services.AddMetrics()));

        (await start.Should().ThrowAsync<OptionsValidationException>()).WithMessage("*ILoggerFactory*AddLogging()*").Which.Message.Should().NotContain("IMeterFactory");
    }

    [Fact]
    public async Task HostWithoutAMeterFactory_FailsStartupNamingIt()
    {
        var start = () => StartingAsync(Bare(services => services.AddLogging()));

        (await start.Should().ThrowAsync<OptionsValidationException>()).WithMessage("*IMeterFactory*AddMetrics()*").Which.Message.Should().NotContain("ILoggerFactory");
    }

    [Fact]
    public async Task HostWithoutEither_FailsStartupNamingBoth()
    {
        var start = () => StartingAsync(Bare(_ => { }));

        (await start.Should().ThrowAsync<OptionsValidationException>()).WithMessage("*ILoggerFactory*AddLogging()*IMeterFactory*AddMetrics()*");
    }

    [Fact]
    public async Task SinkWithoutTheInfrastructureRecorder_FailsStartup()
    {
        var start = () => StartingAsync(Bare(services => services.AddLogging().AddMetrics().AddSingleton<ISecurityEventSink>(new OwnSink())));

        (await start.Should().ThrowAsync<OptionsValidationException>()).WithMessage("*ISecurityEventSink*AddYafInfrastructure()*");
    }

    [Fact]
    public async Task SinkWithARecorderThatCallsIt_Starts()
    {
        var start = () => StartingAsync(Bare(services => services.AddLogging().AddMetrics()
            .AddSingleton<ISecurityEventRecorder>(new OwnRecorder()).AddSingleton<ISecurityEventSink>(new OwnSink())));

        await start.Should().NotThrowAsync();
    }

    [Fact]
    public async Task HostWithLoggingAndMetrics_Starts()
    {
        var builder = Host.CreateEmptyApplicationBuilder(settings: null);
        builder.Services.AddYafApplication(_ => { });
        using var host = builder.Build();

        await host.StartAsync(TestContext.Current.CancellationToken);
        await host.StopAsync(TestContext.Current.CancellationToken);
    }

    private static IServiceCollection Bare(Action<IServiceCollection> arrange)
    {
        var services = new ServiceCollection();
        arrange(services);
        return services.AddYafApplication(_ => { });
    }

    /// <summary>Runs every startup validator, as a host does before it starts any hosted service.</summary>
    private static async Task StartingAsync(IServiceCollection services)
    {
        using var provider = services.BuildServiceProvider();
        foreach (var validator in provider.GetServices<IAsyncStartupValidator>())
        {
            await validator.ValidateAsync(TestContext.Current.CancellationToken).ConfigureAwait(false);
        }
    }

    private sealed class OwnRecorder : ISecurityEventRecorder
    {
        public void Record(SecurityEvent securityEvent)
        {
        }
    }

    private sealed class OwnSink : ISecurityEventSink
    {
        public void Write(SecurityEvent securityEvent)
        {
        }
    }
}
