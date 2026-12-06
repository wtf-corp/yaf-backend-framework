using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Hosting.Internal;
using Microsoft.Extensions.Logging.Abstractions;
using YAF.Infrastructure;
using YAF.Infrastructure.Health;

namespace Infrastructure.Tests.Health;

// 12 §6 (ready: not shutting down); plan 0020, T27. Once the host is stopping, readiness turns unhealthy, so the load balancer stops sending
// traffic before the instance goes away.
public sealed class ShutdownTests : IDisposable
{
    private readonly ApplicationLifetime _lifetime = new(NullLogger<ApplicationLifetime>.Instance);
    private readonly ServiceProvider _provider;

    public ShutdownTests()
    {
        _provider = new ServiceCollection()
            .AddLogging()
            .AddSingleton<IHostApplicationLifetime>(_lifetime)
            .AddYafInfrastructure()
            .BuildServiceProvider();
    }

    [Fact]
    public async Task Stopping_ReadinessIsUnhealthy()
    {
        _lifetime.StopApplication();

        var report = await CheckReadinessAsync();

        report.Entries.Should().NotBeEmpty();
        report.Status.Should().Be(HealthStatus.Unhealthy);
        report.Entries.Should().ContainSingle().Which.Value.Description.Should().BeNull();
    }

    [Fact]
    public async Task Running_ReadinessIsHealthy()
    {
        var report = await CheckReadinessAsync();

        report.Entries.Should().ContainSingle();
        report.Status.Should().Be(HealthStatus.Healthy);
    }

    public void Dispose() => _provider.Dispose();

    private Task<HealthReport> CheckReadinessAsync() =>
        _provider.GetRequiredService<HealthCheckService>()
            .CheckHealthAsync(registration => registration.Tags.Contains(YafHealthTags.Ready), TestContext.Current.CancellationToken);
}
