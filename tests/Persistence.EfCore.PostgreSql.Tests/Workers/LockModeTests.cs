using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;
using Microsoft.Extensions.Options;
using Persistence.EfCore.PostgreSql.Tests.Fixtures;
using Persistence.EfCore.PostgreSql.Tests.Tenancy;
using YAF.Application;
using YAF.Application.Telemetry;
using YAF.Infrastructure.Workers;
using YAF.Persistence.EfCore;
using YAF.Persistence.EfCore.Migrator;
using YAF.Persistence.EfCore.PostgreSql;
using YAF.Persistence.EfCore.PostgreSql.Workers;
using YAF.Persistence.EfCore.Workers;
using YAF.Testing;

namespace Persistence.EfCore.PostgreSql.Tests.Workers;

// Which lock a host has, by ConnectionStrings:<name>-direct (07 §4; 05 §10; ADR-0047; plan 0032, T54). No host here connects.
public sealed class LockModeTests
{
    private const string Main = "Host=main.invalid;Database=courses";
    private const string Direct = "Host=direct.invalid;Database=courses";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void WithTheDirectConnection_TheLockIsAdvisory(bool leaseLockFirst)
    {
        using var host = Build(Direct, services => services.AddYafLeaseLock<CourseContext>(), leaseLockFirst);

        host.Services.GetServices<IDistributedLock>().Should().ContainSingle().Which.Should().BeOfType<AdvisoryDistributedLock>();
    }

    [Fact]
    public void WithoutIt_TheLockIsALease()
    {
        using var host = Build(direct: null, services => services.AddYafLeaseLock<CourseContext>());

        host.Services.GetServices<IDistributedLock>().Should().ContainSingle().Which.Should().BeOfType<LeaseDistributedLock<CourseContext>>();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task LockOfTheApp_KeepsPrecedence(bool appFirst)
    {
        using var host = Build(Direct, services => AddWorker(services).AddSingleton<IDistributedLock>(new AppLock()), appFirst);

        await host.StartAsync(Ct);

        host.Services.GetRequiredService<IDistributedLock>().Should().BeOfType<AppLock>();
        Modes(host).Should().BeEmpty("the mode of a lock that is not YAF's is unknown");
        await host.StopAsync(Ct);
    }

    [Theory]
    [InlineData(Direct, "a session advisory lock", "set")]
    [InlineData(null, "a lease row", "not set")]
    public async Task Mode_IsLoggedOnceAtStart(string? direct, string mode, string state)
    {
        using var host = Build(direct, services => AddWorker(services).AddYafLeaseLock<CourseContext>());

        await host.StartAsync(Ct);

        var record = Modes(host).Should().ContainSingle().Subject;
        record.Level.Should().Be(LogLevel.Information);
        record.Message.Should().Be($"Singleton workers are locked by {mode}: ConnectionStrings:courses-direct is {state}");
        await host.StopAsync(Ct);
    }

    [Fact]
    public async Task LeaseModeWithAWorkerAndNoLeaseLock_FailsTheStartNamingAddYafLeaseLock()
    {
        using var host = Build<TransactionScopeHost.NoteContext>(direct: null, services => services
            .AddSingleton<ISingletonWorker>(new IdleWorker()).AddYafSingletonWorker<IdleWorker>());

        var start = () => host.StartAsync(Ct);

        (await start.Should().ThrowAsync<OptionsValidationException>()).Which.Message.Should().Contain("AddYafLeaseLock");
    }

    [Fact]
    public async Task HostWithoutASingletonWorker_LogsNoLockMode()
    {
        using var host = Build<TransactionScopeHost.NoteContext>(direct: null);

        await host.StartAsync(Ct);

        host.Services.GetService<IDistributedLock>().Should().BeNull();
        Modes(host).Should().BeEmpty("no singleton worker runs in this host");
        await host.StopAsync(Ct);
    }

    // The migrator's own start would connect, so only the mode log is started.
    [Theory]
    [InlineData(Direct)]
    [InlineData(null)]
    public async Task MigratorHost_LogsNoLockMode(string? direct)
    {
        using var host = Build(direct, services => AddWorker(services).AddYafLeaseLock<CourseContext>()
            .AddHostedService<MigratorWorker<CourseContext>>());
        var modeLog = host.Services.GetServices<IHostedService>().OfType<DistributedLockSelection.ModeLog>().Should().ContainSingle().Subject;

        await modeLog.StartAsync(Ct);

        Modes(host).Should().BeEmpty("no singleton worker runs in a migrator host");
    }

    // A singleton worker without the worker host, which would try the lock, so that no host here connects.
    private static IServiceCollection AddWorker(IServiceCollection services) => services.AddSingleton<ISingletonWorker>(new IdleWorker());

    private static IEnumerable<FakeLogRecord> Modes(IHost host) => host.Services.GetRequiredService<FakeLogCollector>().GetSnapshot()
        .Where(record => record.Id.Id == TelemetryCatalog.SingletonLockMode);

    // A host of the test model, with the other registrations before or after AddYafPostgres.
    private static IHost Build(string? direct, Action<IServiceCollection>? configure = null, bool configureFirst = false)
        => Build<CourseContext>(direct, configure, configureFirst);

    // The test model is audited, and its audit registration adds the lease lock (07 §4), so a host without a lock has a context of notes.
    private static IHost Build<TContext>(string? direct, Action<IServiceCollection>? configure = null, bool configureFirst = false)
        where TContext : YafDbContext
    {
        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings { EnvironmentName = Environments.Development });
        builder.Configuration.AddInMemoryCollection([
            KeyValuePair.Create<string, string?>("ConnectionStrings:courses", Main),
            KeyValuePair.Create("ConnectionStrings:courses-direct", direct),
        ]);
        builder.Logging.AddFakeLogging();
        builder.Services.AddSingleton(new TestClock().TimeProvider);
        builder.Services.AddYafApplication(_ => { });
        TestKeys.AddTo(builder);
        if (configureFirst)
        {
            configure?.Invoke(builder.Services);
        }

        builder.AddYafPostgres<TContext>("courses");
        if (!configureFirst)
        {
            configure?.Invoke(builder.Services);
        }

        return builder.Build();
    }

    private sealed class AppLock : IDistributedLock
    {
        public ValueTask<IDistributedLockHandle?> TryAcquireAsync(string name, CancellationToken ct) => ValueTask.FromResult<IDistributedLockHandle?>(null);
    }

    private sealed class IdleWorker : ISingletonWorker
    {
        public string Name => "tests.idle";

        public TimeSpan Interval => TimeSpan.FromSeconds(1);

        public ValueTask RunAsync(CancellationToken ct) => ValueTask.CompletedTask;
    }
}
