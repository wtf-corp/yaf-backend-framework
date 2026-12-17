using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;
using Persistence.EfCore.PostgreSql.Tests.Fixtures;
using YAF.Application;
using YAF.Infrastructure.Workers;
using YAF.Persistence.EfCore;
using YAF.Persistence.EfCore.PostgreSql;
using YAF.Persistence.EfCore.Workers;
using YAF.Testing;
using YAF.Testing.Integration;

namespace Persistence.EfCore.PostgreSql.Tests.Workers;

// The lease lock of AddYafLeaseLock, as the runtime role (07 §4; 05 §10; plan 0032, T53). Every instance is a host of its own on the test's
// database; one with a clock of its own that stands still is a holder that died, since it renews nothing.
[Trait("Category", "Docker")]
public sealed class LeaseLockTests(YafPostgreSqlFixture postgres) : IClassFixture<YafPostgreSqlFixture>, IAsyncLifetime
{
    private static readonly TimeSpan s_lease = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan s_renewal = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan s_patience = TimeSpan.FromSeconds(30);

    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;
    private readonly string _name = $"tests.{Guid.CreateVersion7():N}";
    private readonly TestClock _clock = new();
    private readonly List<ServiceProvider> _instances = [];
    private readonly List<IDistributedLockHandle> _held = [];
    private YafTestDatabase _database = null!;
    private NpgsqlDataSource _owner = null!;

    public async ValueTask InitializeAsync()
    {
        _database = await MigratedDatabase.CreateAsync(postgres, $"lease_{Guid.CreateVersion7():N}", _ct).ConfigureAwait(true);
        _owner = NpgsqlDataSource.Create(_database.MigratorConnectionString);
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

        await _owner.DisposeAsync().ConfigureAwait(true);
    }

    [Fact]
    public async Task OfThreeContenders_OneHoldsTheLease()
    {
        IDistributedLock[] contenders = [Instance(_clock), Instance(_clock), Instance(_clock)];

        var handles = await Task.WhenAll(contenders.Select(contender => TakeAsync(contender)));

        var held = handles.Should().ContainSingle(handle => handle != null).Subject;
        (await TakeAsync(contenders[Array.IndexOf(handles, held)])).Should().BeNull();
    }

    [Fact]
    public async Task InsertThatLosesTheRace_HoldsNothing()
    {
        using var connection = await _owner.OpenConnectionAsync(_ct);
        using var transaction = await connection.BeginTransactionAsync(_ct);
        using var insert = new NpgsqlCommand("INSERT INTO yaf_leases VALUES ($1, 'other', $2, $2)", connection, transaction)
        {
            Parameters = { new() { Value = _name }, new() { Value = _clock.Now } },
        };
        await insert.ExecuteNonQueryAsync(_ct);
        var asking = TakeAsync(Instance(_clock));
        await Eventually.Async(
            async () => (await ScalarAsync("SELECT count(*) FROM pg_locks WHERE NOT granted AND locktype = 'transactionid'").ConfigureAwait(true)).Should().Be(1L),
            s_patience, _ct);

        await transaction.CommitAsync(_ct);

        (await asking.WaitAsync(s_patience, _ct)).Should().BeNull();
    }

    [Fact]
    public async Task Holder_RenewsBeforeTheExpiry()
    {
        var held = await TakeAsync(Instance(_clock));

        await AdvanceToRenewalAsync();
        await AdvanceToRenewalAsync();
        await AdvanceToRenewalAsync();

        held!.Lost.IsCancellationRequested.Should().BeFalse();
        (await TakeAsync(Instance(_clock))).Should().BeNull();
    }

    [Fact]
    public async Task ExpiredLease_IsTakenOver()
    {
        var dead = await TakeAsync(Instance(new TestClock()));
        var other = Instance(_clock);
        _clock.Advance(s_lease - TimeSpan.FromSeconds(1));
        (await TakeAsync(other)).Should().BeNull();
        _clock.Advance(TimeSpan.FromSeconds(1));

        var taken = await TakeAsync(other);
        await dead!.DisposeAsync();

        taken.Should().NotBeNull();
        (await TakeAsync(Instance(_clock))).Should().BeNull("the late release of the old holder releases nothing");
    }

    [Fact]
    public async Task HolderThatCannotRenew_LosesTheLockAtTheExpiry()
    {
        var held = await TakeAsync(Instance(_clock));
        await ScalarAsync($"REVOKE UPDATE ON yaf_leases FROM {_database.RuntimeRole}");

        _clock.Advance(s_lease - TimeSpan.FromSeconds(1));
        var before = held!.Lost.IsCancellationRequested;
        _clock.Advance(TimeSpan.FromSeconds(1));

        before.Should().BeFalse();
        held.Lost.IsCancellationRequested.Should().BeTrue();
    }

    [Fact]
    public async Task RenewalThatFindsTheRowHeldByAnother_CancelsLostAtOnce()
    {
        var held = await TakeAsync(Instance(_clock));
        await ScalarAsync($"UPDATE yaf_leases SET holder = 'other', expires_at = expires_at + interval '1 minute' WHERE name = '{_name}'");

        _clock.Advance(s_renewal);

        await LostBeforeTheExpiryAsync(held!);
    }

    [Fact]
    public async Task RenewalThatFindsTheRowGone_CancelsLostAtOnce()
    {
        var held = await TakeAsync(Instance(_clock));
        await ScalarAsync($"DELETE FROM yaf_leases WHERE name = '{_name}'");

        _clock.Advance(s_renewal);

        await LostBeforeTheExpiryAsync(held!);
    }

    [Fact]
    public async Task Dispose_ReleasesAtOnce()
    {
        var other = Instance(_clock);
        var first = await TakeAsync(Instance(_clock));

        await first!.DisposeAsync();
        var second = await TakeAsync(other);
        await first.DisposeAsync();

        second.Should().NotBeNull();
        first.Lost.IsCancellationRequested.Should().BeFalse();
    }

    [Fact]
    public async Task TwoNames_AreTwoLeases()
    {
        var instance = Instance(_clock);

        var lower = await TakeAsync(instance);
        var upper = await TakeAsync(instance, _name.ToUpperInvariant());

        lower.Should().NotBeNull();
        upper.Should().NotBeNull();
    }

    [Fact]
    public async Task NameLongerThanTheColumn_IsRefused()
    {
        var acquire = () => TakeAsync(Instance(_clock), new string('a', 201));

        await acquire.Should().ThrowAsync<ArgumentException>().WithParameterName("name");
    }

    [Fact]
    public void AddYafLeaseLock_RegistersTheLeaseLockOnce()
    {
        var services = new ServiceCollection();
        var withALock = new ServiceCollection().AddSingleton<IDistributedLock>(_ => throw new NotSupportedException());
        var registered = withALock.ToList();

        var returned = services.AddYafLeaseLock<CourseContext>().AddYafLeaseLock<CourseContext>();
        withALock.AddYafLeaseLock<CourseContext>();

        returned.Should().BeSameAs(services);
        services.Should().ContainSingle(descriptor => descriptor.ServiceType == typeof(IDistributedLock));
        withALock.Should().Equal(registered);
    }

    [Fact]
    public void AddYafLeaseLock_OnAContextWithoutTheInterface_Throws()
    {
        var add = () => new ServiceCollection().AddYafLeaseLock<YafDbContext>();

        add.Should().Throw<InvalidOperationException>().WithMessage($"*{nameof(YafDbContext)}*{nameof(ILeasesDbContext)}*");
    }

    private async Task AdvanceToRenewalAsync()
    {
        _clock.Advance(s_renewal);
        await Eventually.Async(
            async () => (await ScalarAsync($"SELECT expires_at FROM yaf_leases WHERE name = '{_name}'").ConfigureAwait(true))
                .Should().Be((_clock.Now + s_lease).UtcDateTime),
            s_patience, _ct).ConfigureAwait(true);
    }

    // Waits for the handle's token while the clock of the lock stands one renewal into the lease, so only the failed renewal can cancel it.
    private async Task LostBeforeTheExpiryAsync(IDistributedLockHandle held)
    {
        await Eventually.Async(
            () =>
            {
                held.Lost.IsCancellationRequested.Should().BeTrue();
                return Task.CompletedTask;
            },
            s_patience, _ct).ConfigureAwait(true);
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

    // Runs a statement as the owner of the tables.
    private async Task<object?> ScalarAsync(string sql)
    {
        using var command = _owner.CreateCommand(sql);
        return await command.ExecuteScalarAsync(_ct).ConfigureAwait(true);
    }

    // The lock of a new host on the test's database.
    private IDistributedLock Instance(TestClock clock)
    {
        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings { EnvironmentName = Environments.Development });
        builder.Configuration.AddInMemoryCollection(
            [KeyValuePair.Create<string, string?>("ConnectionStrings:courses", _database.RuntimeConnectionString)]);
        builder.Services.AddSingleton(clock.TimeProvider);
        builder.Services.AddYafApplication(_ => { });
        TestKeys.AddTo(builder);
        builder.AddYafPostgres<CourseContext>("courses");
        builder.Services.AddYafLeaseLock<CourseContext>();
        var instance = builder.Services.BuildServiceProvider();
        _instances.Add(instance);
        return instance.GetRequiredService<IDistributedLock>();
    }
}
