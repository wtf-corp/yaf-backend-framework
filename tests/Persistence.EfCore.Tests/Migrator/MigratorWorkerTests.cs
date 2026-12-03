using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using YAF.Persistence.EfCore;
using YAF.Persistence.EfCore.Migrator;

namespace Persistence.EfCore.Tests.Migrator;

// 05 §9: the migrator worker runs the migrator once, stops the host, and leaves exit code 0, or non-zero on failure (plan 0018, T32). The
// worker sets the process's exit code, so each test puts it back.
public sealed class MigratorWorkerTests : IDisposable
{
    private readonly FakeLifetime _lifetime = new();

    public void Dispose() => Environment.ExitCode = 0;

    [Fact]
    public async Task Run_MigratesOnceAndStopsTheHost()
    {
        var migrator = new FakeMigrator(_ => Task.CompletedTask);
        using var worker = new MigratorWorker<MigratedContext>(migrator, _lifetime, NullLogger<MigratorWorker<MigratedContext>>.Instance);

        await worker.StartAsync(TestContext.Current.CancellationToken);
        await worker.ExecuteTask!.WaitAsync(TestContext.Current.CancellationToken);

        (migrator.Calls, _lifetime.Stopped, Environment.ExitCode).Should().Be((1, true, 0));
    }

    [Fact]
    public async Task Failure_SetsANonZeroExitCodeAndStops()
    {
        var migrator = new FakeMigrator(_ => throw new InvalidOperationException("Table sessions has no policy yaf_tenant."));
        using var worker = new MigratorWorker<MigratedContext>(migrator, _lifetime, NullLogger<MigratorWorker<MigratedContext>>.Instance);

        await worker.StartAsync(TestContext.Current.CancellationToken);
        await worker.ExecuteTask!.WaitAsync(TestContext.Current.CancellationToken);

        (_lifetime.Stopped, Environment.ExitCode).Should().Be((true, 1));
    }

    [Fact]
    public async Task Cancellation_StopsWithoutAnError()
    {
        var started = new TaskCompletionSource();
        var migrator = new FakeMigrator(async ct =>
        {
            started.SetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, ct).ConfigureAwait(false);
        });
        using var worker = new MigratorWorker<MigratedContext>(migrator, _lifetime, NullLogger<MigratorWorker<MigratedContext>>.Instance);
        await worker.StartAsync(TestContext.Current.CancellationToken);
        await started.Task.WaitAsync(TestContext.Current.CancellationToken);

        await worker.StopAsync(TestContext.Current.CancellationToken);

        (worker.ExecuteTask!.IsCompletedSuccessfully, Environment.ExitCode).Should().Be((true, 0));
    }

    private sealed class FakeMigrator(Func<CancellationToken, Task> migrate) : IDatabaseMigrator<MigratedContext>
    {
        public int Calls { get; private set; }

        public Task MigrateAsync(CancellationToken ct)
        {
            Calls++;
            return migrate(ct);
        }
    }

    private sealed class FakeLifetime : IHostApplicationLifetime
    {
        public bool Stopped { get; private set; }

        public CancellationToken ApplicationStarted => CancellationToken.None;

        public CancellationToken ApplicationStopping => CancellationToken.None;

        public CancellationToken ApplicationStopped => CancellationToken.None;

        public void StopApplication() => Stopped = true;
    }

    // The worker only names its context type, so it is never created.
    private abstract class MigratedContext(DbContextOptions options, IYafDbContextServices services) : YafDbContext(options, services);
}
