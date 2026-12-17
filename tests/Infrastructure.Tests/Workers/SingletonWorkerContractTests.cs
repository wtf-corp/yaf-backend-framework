using Infrastructure.Tests.Messaging.ConsumerFixtures;
using Infrastructure.Tests.Workers.Fixtures;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using YAF.Application.Configuration;
using YAF.Infrastructure.Health;
using YAF.Infrastructure.Workers;

namespace Infrastructure.Tests.Workers;

// 07 §4; 10 §1 (fail at startup); plan 0032, T35. A worker is registered once however often it is added, and two workers that would share
// one lock are refused when the host starts, since a name is known only once its worker is built. The container builds the workers below, which
// CA1812 does not see; the tests create each one once, as the expected value.
public sealed class SingletonWorkerContractTests
{
    private const string SharedName = "tests.sealer";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task AddYafSingletonWorker_Twice_RegistersTheWorkerOnce()
    {
        var services = new ServiceCollection();

        services.AddYafSingletonWorker<Sealer>().AddYafSingletonWorker<Sealer>();

        await using var provider = services.BuildServiceProvider();
        provider.GetServices<ISingletonWorker>().Should().ContainSingle().Which.Should().BeOfType<Sealer>();
        provider.GetServices<IStartupCheck>().Should().ContainSingle();
    }

    [Fact]
    public async Task TwoWorkersWithOneName_AreRefused()
    {
        using var host = Build(services => services.AddYafSingletonWorker<Sealer>().AddYafSingletonWorker<OtherSealer>());

        var start = () => host.StartAsync(Ct);

        (await start.Should().ThrowAsync<OptionsValidationException>())
            .Which.Message.Should().Contain(SharedName).And.Contain(new Sealer().GetType().FullName)
            .And.Contain(new OtherSealer().GetType().FullName);
    }

    [Fact]
    public async Task TwoWorkersWithTwoNames_Start()
    {
        using var host = Build(services => services.AddSingleton<IDistributedLock>(new InMemoryDistributedLock())
            .AddSingleton(TimeProvider.System).AddSingleton<IHeartbeatRegistry, HeartbeatRegistry>()
            .AddYafSingletonWorker<Sealer>().AddYafSingletonWorker<Sweeper>());

        await host.StartAsync(Ct);

        host.Services.GetServices<ISingletonWorker>().Select(worker => worker.Name).Should().Equal(SharedName, new Sweeper().Name);
        await host.StopAsync(Ct);
    }

    public static TheoryData<TimeSpan> NoPause => new(TimeSpan.Zero, TimeSpan.FromSeconds(-1), Timeout.InfiniteTimeSpan);

    // Plan 0034, T32: a worker without a pause would run in a loop on the holder of its lock.
    [Theory]
    [MemberData(nameof(NoPause))]
    public async Task WorkerWithAnIntervalOfZeroOrLess_FailsTheStart(TimeSpan interval)
    {
        using var host = Build(services => services.AddSingleton(new Pause(interval))
            .AddSingleton<IDistributedLock>(new InMemoryDistributedLock())
            .AddSingleton(TimeProvider.System).AddSingleton<IHeartbeatRegistry, HeartbeatRegistry>()
            .AddYafSingletonWorker<Spinner>());

        var start = () => host.StartAsync(Ct);

        (await start.Should().ThrowAsync<OptionsValidationException>())
            .Which.Message.Should().Contain(new Spinner(new Pause(interval)).GetType().FullName).And.Contain(nameof(ISingletonWorker.Interval));
    }

    [Fact]
    public async Task MigratorHost_ChecksNoWorker()
    {
        using var host = Build(services =>
        {
            services.AddYafSingletonWorker<Sealer>().AddYafSingletonWorker<OtherSealer>();
            services.Add(ServiceDescriptor.Singleton(typeof(IHostedService), MigratorWorker.StandIn()));
        });

        var start = () => host.StartAsync(Ct);

        await start.Should().NotThrowAsync();
        await host.StopAsync(Ct);
    }

    // Nothing but the workers: the refusal needs neither AddYafApplication nor AddYafOptions.
    private static IHost Build(Action<IServiceCollection> configure)
    {
        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings());
        configure(builder.Services);
        return builder.Build();
    }

    private abstract class Worker(string name) : ISingletonWorker
    {
        public string Name => name;

        public TimeSpan Interval => TimeSpan.FromSeconds(1);

        public ValueTask RunAsync(CancellationToken ct) => ValueTask.CompletedTask;
    }

    private sealed class Sealer() : Worker(SharedName);

    private sealed class OtherSealer() : Worker(SharedName);

    private sealed class Sweeper() : Worker("tests.sweeper");

    private sealed record Pause(TimeSpan Interval);

    private sealed class Spinner(Pause pause) : ISingletonWorker
    {
        public string Name => "tests.spinner";

        public TimeSpan Interval => pause.Interval;

        public ValueTask RunAsync(CancellationToken ct) => ValueTask.CompletedTask;
    }
}
