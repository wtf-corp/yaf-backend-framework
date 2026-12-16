using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;
using Persistence.EfCore.PostgreSql.Tests.Fixtures;
using YAF.Infrastructure.Workers;
using YAF.Persistence.EfCore.PostgreSql;
using YAF.Testing;
using YAF.Testing.Integration;

namespace Persistence.EfCore.PostgreSql.Tests.Workers;

// The session advisory lock of AddYafPostgres, as the runtime role (07 §4; 05 §10; ADR-0047; plan 0032, T54). Every instance is a host of its
// own whose main connection string leads nowhere, so a lock that is taken was taken on the direct one. Each test has a database of its own,
// and advisory locks are local to a database, so pg_locks shows the test's locks only.
[Trait("Category", "Docker")]
public sealed class AdvisoryLockTests(YafPostgreSqlFixture postgres) : IClassFixture<YafPostgreSqlFixture>, IAsyncLifetime
{
    private const string AdvisoryLocks =
        "FROM pg_locks WHERE locktype = 'advisory' AND database = (SELECT oid FROM pg_database WHERE datname = current_database())";

    private static readonly TimeSpan s_patience = TimeSpan.FromSeconds(30);

    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;
    private readonly string _name = $"tests.{Guid.CreateVersion7():N}";
    private readonly List<ServiceProvider> _instances = [];
    private readonly List<IDistributedLockHandle> _held = [];
    private string _direct = null!;
    private NpgsqlDataSource _sessions = null!;

    public async ValueTask InitializeAsync()
    {
        _direct = (await postgres.CreateDatabaseWithRolesAsync($"advisory_{Guid.CreateVersion7():N}").ConfigureAwait(true)).RuntimeConnectionString;
        _sessions = NpgsqlDataSource.Create(_direct);
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var held in _held)
        {
            await held.DisposeAsync().ConfigureAwait(true);
        }

        foreach (var instance in _instances)
        {
            await instance.DisposeAsync().ConfigureAwait(true);
        }

        await _sessions.DisposeAsync().ConfigureAwait(true);
    }

    [Fact]
    public async Task OfThreeContenders_OneHoldsTheLock()
    {
        IDistributedLock[] contenders = [Instance(), Instance(), Instance()];

        var handles = await Task.WhenAll(contenders.Select(contender => TakeAsync(contender)));

        var held = handles.Should().ContainSingle(handle => handle != null).Subject;
        (await TakeAsync(contenders[Array.IndexOf(handles, held)])).Should().BeNull("a second attempt of the holder is another contender");
        (await TakeAsync(contenders[0], $"{_name}.other")).Should().NotBeNull("two names are two locks");
    }

    [Fact]
    public async Task ClosedConnectionOfTheHolder_LetsAnotherTakeOver()
    {
        var held = await TakeAsync(Instance());
        var other = Instance();
        await ScalarAsync($"SELECT pg_terminate_backend(pid) {AdvisoryLocks}");

        IDistributedLockHandle? taken = null;
        await Eventually.Async(
            async () => (taken = await TakeAsync(other).ConfigureAwait(true)).Should().NotBeNull(), s_patience, _ct);
        await held!.DisposeAsync();

        taken!.Lost.IsCancellationRequested.Should().BeFalse();
        (await TakeAsync(Instance())).Should().BeNull("the late release of the old holder releases nothing");
    }

    // The holder sends nothing after it took the lock.
    [Fact]
    public async Task BrokenConnection_SignalsLost()
    {
        var held = await TakeAsync(Instance());
        var before = held!.Lost.IsCancellationRequested;
        var lost = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var registration = held.Lost.Register(lost.SetResult);

        await ScalarAsync($"SELECT pg_terminate_backend(pid) {AdvisoryLocks}");

        await lost.Task.WaitAsync(s_patience, _ct);
        before.Should().BeFalse();
    }

    [Fact]
    public async Task Dispose_Unlocks()
    {
        var held = await TakeAsync(Instance());
        var lost = held!.Lost;

        await held.DisposeAsync();
        await held.DisposeAsync();

        (await ScalarAsync($"SELECT count(*) {AdvisoryLocks}")).Should().Be(0L);
        lost.IsCancellationRequested.Should().BeFalse("a release is no loss");
        (await TakeAsync(Instance())).Should().NotBeNull();
    }

    // Instances of two versions of a service must agree on the key, so it never changes: the first eight bytes of SHA-256 of
    // "yaf.singleton/tests.sweeper", big-endian.
    [Fact]
    public async Task Key_IsTheSameInEveryProcess()
    {
        await TakeAsync(Instance(), "tests.sweeper");

        (await ScalarAsync($"SELECT (classid::bigint << 32) | objid::bigint {AdvisoryLocks}")).Should().Be(9093895666260727610L);
    }

    // Asks an instance for the lock and, when it is given, disposes the handle with the test.
    private async Task<IDistributedLockHandle?> TakeAsync(IDistributedLock instance, string? name = null)
    {
        var handle = await instance.TryAcquireAsync(name ?? _name, _ct).ConfigureAwait(true);
        if (handle is not null)
        {
            lock (_held)
            {
                _held.Add(handle);
            }
        }

        return handle;
    }

    // Runs a statement as the runtime role, which sees every lock and may end its own sessions.
    private async Task<object?> ScalarAsync(string sql)
    {
        using var command = _sessions.CreateCommand(sql);
        return await command.ExecuteScalarAsync(_ct).ConfigureAwait(true);
    }

    // The lock of a new host on the test's database.
    private IDistributedLock Instance()
    {
        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings { EnvironmentName = Environments.Development });
        builder.Configuration.AddInMemoryCollection([
            KeyValuePair.Create<string, string?>("ConnectionStrings:courses", "Host=main.invalid;Database=courses"),
            KeyValuePair.Create<string, string?>("ConnectionStrings:courses-direct", _direct),
        ]);
        builder.AddYafPostgres<CourseContext>("courses");
        var instance = builder.Services.BuildServiceProvider();
        _instances.Add(instance);
        return instance.GetRequiredService<IDistributedLock>();
    }
}
