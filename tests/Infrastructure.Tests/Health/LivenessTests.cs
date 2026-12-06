using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;
using YAF.Infrastructure;
using YAF.Infrastructure.Health;
using YAF.Testing;

namespace Infrastructure.Tests.Health;

// 12 §6 (live), §9 item 4; 07 §4 (heartbeats); plan 0020, T26. Liveness is the heartbeat check only: a loop that has not beaten for three
// intervals turns it unhealthy, so the orchestrator restarts the instance.
public sealed class LivenessTests : IDisposable
{
    private static readonly TimeSpan s_interval = TimeSpan.FromSeconds(10);

    private readonly TestClock _clock = new(new DateTimeOffset(2026, 12, 6, 9, 0, 0, TimeSpan.Zero));
    private readonly ServiceProvider _provider;

    public LivenessTests()
    {
        _provider = new ServiceCollection()
            .AddLogging()
            .AddSingleton(_clock.TimeProvider)
            .AddYafInfrastructure()
            .BuildServiceProvider();
    }

    [Fact]
    public async Task Heartbeat_StalledForThreeIntervals_LivenessIsUnhealthy()
    {
        var heartbeat = _provider.GetRequiredService<IHeartbeatRegistry>().Register("outbox-relay", s_interval);
        heartbeat.Beat();

        _clock.Advance(s_interval * 3);
        var report = await CheckLivenessAsync();

        report.Status.Should().Be(HealthStatus.Unhealthy);
        report.Entries.Should().ContainSingle().Which.Value.Description.Should().BeNull();
    }

    [Fact]
    public async Task Heartbeat_Fresh_Healthy()
    {
        var registry = _provider.GetRequiredService<IHeartbeatRegistry>();
        var relay = registry.Register("outbox-relay", s_interval);
        registry.Register("job-runner", TimeSpan.FromMinutes(1));

        _clock.Advance(s_interval * 2);
        relay.Beat();
        _clock.Advance(s_interval * 2);
        var report = await CheckLivenessAsync();

        report.Status.Should().Be(HealthStatus.Healthy);
    }

    [Fact]
    public async Task NoHeartbeat_Healthy()
    {
        _clock.Advance(TimeSpan.FromDays(1));

        var report = await CheckLivenessAsync();

        report.Status.Should().Be(HealthStatus.Healthy);
        report.Entries.Should().ContainSingle();
    }

    [Fact]
    public void Liveness_HasNoOtherCheck()
    {
        var services = new ServiceCollection().AddYafInfrastructure().AddYafInfrastructure();
        services.AddHealthChecks().AddCheck("database", () => HealthCheckResult.Healthy(), tags: [YafHealthTags.Ready]);
        using var provider = services.BuildServiceProvider();

        var registrations = provider.GetRequiredService<IOptions<HealthCheckServiceOptions>>().Value.Registrations;

        registrations.Where(registration => registration.Tags.Contains(YafHealthTags.Live)).Should().ContainSingle()
            .Which.Tags.Should().Equal(YafHealthTags.Live);
        services.Should().ContainSingle(descriptor => descriptor.ServiceType == typeof(IHeartbeatRegistry));
    }

    [Fact]
    public void Check_TimeoutIsAtMostTwoSeconds()
    {
        var registration = _provider.GetRequiredService<IOptions<HealthCheckServiceOptions>>().Value.Registrations
            .Should().ContainSingle(registration => registration.Tags.Contains(YafHealthTags.Live)).Subject;

        registration.Timeout.Should().BePositive().And.BeLessThanOrEqualTo(TimeSpan.FromSeconds(2));
    }

    [Fact]
    public void Register_SameNameTwice_Throws()
    {
        var registry = _provider.GetRequiredService<IHeartbeatRegistry>();
        registry.Register("outbox-relay", s_interval);

        var act = () => registry.Register("outbox-relay", s_interval);

        act.Should().Throw<InvalidOperationException>();
    }

    public void Dispose() => _provider.Dispose();

    private Task<HealthReport> CheckLivenessAsync() =>
        _provider.GetRequiredService<HealthCheckService>()
            .CheckHealthAsync(registration => registration.Tags.Contains(YafHealthTags.Live), TestContext.Current.CancellationToken);
}
