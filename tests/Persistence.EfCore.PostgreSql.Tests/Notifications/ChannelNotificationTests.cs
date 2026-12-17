using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;
using YAF.Infrastructure;
using YAF.Persistence.EfCore.PostgreSql.Notifications;
using YAF.Testing;
using YAF.Testing.Integration;

namespace Persistence.EfCore.PostgreSql.Tests.Notifications;

// The channel listener and notifier serve any channel (07 §1.1, wake-up mirrors the outbox; ADR-0046; plan 0032, T45): two listeners on two
// channels of one database, each with a signal of its own, as the outbox and the jobs have. The clock stands still and the poll interval is ten
// minutes, so a signal comes from a notification, never from a poll. Notifications are sent from sessions outside the listeners, as another
// instance of the service does.
[Collection(YafCollections.Global)]
[Trait("Category", "Docker")]
public sealed class ChannelNotificationTests(YafPostgreSqlFixture postgres) : IClassFixture<YafPostgreSqlFixture>
{
    private const string First = "yaf_first";
    private const string Second = "yaf_second";

    private static readonly TimeSpan s_pollInterval = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan s_timeout = TimeSpan.FromSeconds(30);

    // How long a listener's signal is waited for when it must not come.
    private static readonly TimeSpan s_quiet = TimeSpan.FromSeconds(1);

    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;
    private readonly TestClock _clock = new();

    [Fact]
    public async Task NotificationOnASecondChannel_WakesOnlyItsOwnSignal()
    {
        var database = await CreateDatabaseAsync();
        await using var services = Services();
        using var first = new FirstListener(services, database);
        using var second = new SecondListener(services, database);
        await StartAsync(database, first, second);

        await NotifyAsync(database, Second);

        await UntilAsync(() => second.Signals.Should().Be(1));
        var stray = () => first.Signalled.WaitAsync(s_quiet, _ct);
        await stray.Should().ThrowAsync<TimeoutException>();
        await NotifyAsync(database, First);
        await UntilAsync(() => first.Signals.Should().Be(1));
        second.Signals.Should().Be(1);
        await StopAsync(first, second);
    }

    [Fact]
    public async Task TwoChannels_ShareNoConnectionState()
    {
        var database = await CreateDatabaseAsync();
        await using var services = Services();
        using var first = new FirstListener(services, database);
        using var second = new SecondListener(services, database);
        var (firstPid, secondPid) = await StartAsync(database, first, second);

        await TerminateAsync(database, firstPid);

        await UntilAsync(() => first.Failures.Should().ContainSingle());
        firstPid.Should().NotBe(secondPid);
        (await ListenerPidAsync(database, Second)).Should().Be(secondPid);
        await NotifyAsync(database, Second);
        await UntilAsync(() => second.Signals.Should().Be(1));
        second.Failures.Should().BeEmpty();
        await StopAsync(first, second);
    }

    [Fact]
    public async Task LostConnection_IsListenedForAgainPerChannel()
    {
        var database = await CreateDatabaseAsync();
        await using var services = Services();
        using var first = new FirstListener(services, database);
        using var second = new SecondListener(services, database);
        var (firstPid, secondPid) = await StartAsync(database, first, second);

        await TerminateAsync(database, firstPid);

        // The listener listens again after a poll interval on the host's clock, so the clock moves until another session listens.
        await Eventually.Async(
            async () =>
            {
                _clock.Advance(s_pollInterval);
                (await ListenerPidAsync(database, First).ConfigureAwait(true)).Should().NotBeNull().And.NotBe(firstPid);
            },
            s_timeout,
            _ct);
        first.Failures.Should().ContainSingle().Which.Should().Be("ConnectionStrings:channels-direct");
        (await ListenerPidAsync(database, Second)).Should().Be(secondPid);
        second.Failures.Should().BeEmpty();
        await NotifyAsync(database, First);
        await UntilAsync(() => first.Signals.Should().Be(1));
        await StopAsync(first, second);
    }

    [Fact]
    public async Task Notifier_SendsOnItsOwnChannel()
    {
        var database = await CreateDatabaseAsync();
        var local = 0;
        var notifier = new ChannelNotifier(() => Interlocked.Increment(ref local), Second, database);
        await using (notifier)
        {
            var received = await NotificationsAsync(database, () =>
            {
                notifier.Notify();
                return notifier.Sent;
            });

            received.Should().Equal(Second);
            local.Should().Be(1);
        }
    }

    private Task UntilAsync(Action assert) => Eventually.Async(
        () =>
        {
            assert();
            return Task.CompletedTask;
        },
        s_timeout,
        _ct);

    // The services a listener reads: the clock, logging and the heartbeat registry.
    private ServiceProvider Services() => new ServiceCollection()
        .AddSingleton(_clock.TimeProvider)
        .AddLogging()
        .AddYafInfrastructure()
        .BuildServiceProvider();

    private Task<string> CreateDatabaseAsync() => postgres.CreateDatabaseAsync($"channels_{Guid.CreateVersion7():N}");

    // Starts both listeners and waits until each has a session that listens on its channel; returns their process ids.
    private async Task<(int First, int Second)> StartAsync(string database, TestListener first, TestListener second)
    {
        await first.StartAsync(_ct).ConfigureAwait(true);
        await second.StartAsync(_ct).ConfigureAwait(true);
        return (await ListeningAsync(database, First).ConfigureAwait(true), await ListeningAsync(database, Second).ConfigureAwait(true));
    }

    private async Task StopAsync(TestListener first, TestListener second)
    {
        await first.StopAsync(_ct).ConfigureAwait(true);
        await second.StopAsync(_ct).ConfigureAwait(true);
    }

    // Waits until a session of the test database listens on the channel, and returns its process id.
    private async Task<int> ListeningAsync(string database, string channel)
    {
        int? pid = null;
        await Eventually.Async(
            async () =>
            {
                pid = await ListenerPidAsync(database, channel).ConfigureAwait(true);
                pid.Should().NotBeNull();
            },
            s_timeout,
            _ct).ConfigureAwait(true);
        return pid!.Value;
    }

    // The channels of the notifications that a session of its own, listening on both channels, receives while act runs: once act has
    // completed, it sends a NOTIFY on a channel of its own and reads until that arrives, so every notification sent before is counted.
    private async Task<IReadOnlyList<string>> NotificationsAsync(string database, Func<Task> act)
    {
        const string end = "yaf_end";
        var connection = new NpgsqlConnection(database);
        await using (connection.ConfigureAwait(true))
        {
            var received = new List<string>();
            connection.Notification += (_, notification) => received.Add(notification.Channel);
            await connection.OpenAsync(_ct).ConfigureAwait(true);
            var listen = new NpgsqlCommand($"LISTEN {First}; LISTEN {Second}; LISTEN {end}", connection);
            await using (listen.ConfigureAwait(true))
            {
                await listen.ExecuteNonQueryAsync(_ct).ConfigureAwait(true);
            }

            await act().ConfigureAwait(true);
            await NotifyAsync(database, end).ConfigureAwait(true);
            while (!received.Contains(end))
            {
                (await connection.WaitAsync(s_timeout, _ct).ConfigureAwait(true)).Should().BeTrue();
            }

            return received[..received.IndexOf(end)];
        }
    }

    private Task<object?> NotifyAsync(string database, string channel) => ScalarAsync(
        database, connection => new("SELECT pg_notify($1, '')", connection) { Parameters = { new() { Value = channel } } });

    private Task<object?> TerminateAsync(string database, int pid) => ScalarAsync(
        database, connection => new("SELECT pg_terminate_backend($1)", connection) { Parameters = { new() { Value = pid } } });

    // The process id of the session of the test database whose last command was LISTEN on the channel, if one is connected.
    private async Task<int?> ListenerPidAsync(string database, string channel) => await ScalarAsync(database, connection => new(
        "SELECT pid FROM pg_stat_activity WHERE datname = current_database() AND query = 'LISTEN ' || $1", connection)
    {
        Parameters = { new() { Value = channel } },
    }).ConfigureAwait(true) as int?;

    // Runs the command it creates on the test database as the server's superuser, which sees every session, and returns the first column of
    // its first row.
    private async Task<object?> ScalarAsync(string database, Func<NpgsqlConnection, NpgsqlCommand> create)
    {
        var connection = new NpgsqlConnection(database);
        await using (connection.ConfigureAwait(true))
        {
            await connection.OpenAsync(_ct).ConfigureAwait(true);
            var command = create(connection);
            await using (command.ConfigureAwait(true))
            {
                return await command.ExecuteScalarAsync(_ct).ConfigureAwait(true);
            }
        }
    }

    // The registration of channel First.
    private sealed class FirstListener(IServiceProvider services, string database) : TestListener(services, First, database)
    {
        protected override NpgsqlCommand Listen(NpgsqlConnection connection) => new("LISTEN yaf_first", connection);
    }

    // The registration of channel Second.
    private sealed class SecondListener(IServiceProvider services, string database) : TestListener(services, Second, database)
    {
        protected override NpgsqlCommand Listen(NpgsqlConnection connection) => new("LISTEN yaf_second", connection);
    }

    // One channel's registration for the tests: it counts its signals and records the key of each failure it logs.
    private abstract class TestListener(IServiceProvider services, string channel, string database)
        : ChannelListener(services, $"yaf.{channel}-listener", "channels", database)
    {
        private readonly List<string> _failures = [];
        private readonly TaskCompletionSource _signalled = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _signals;

        public int Signals => Volatile.Read(ref _signals);

        // Completes at the first signal.
        public Task Signalled => _signalled.Task;

        public IReadOnlyList<string> Failures
        {
            get
            {
                lock (_failures)
                {
                    return [.. _failures];
                }
            }
        }

        protected override bool Serves(IServiceProvider services) => true;

        protected override Action LocalSignal(IServiceProvider services) => () =>
        {
            Interlocked.Increment(ref _signals);
            _signalled.TrySetResult();
        };

        protected override TimeSpan PollInterval(IServiceProvider services) => s_pollInterval;

        protected override void LogWakeUpMode(ILogger logger, string wakeUpMode, string directConnectionKey, string directConnectionState)
        {
        }

        protected override void LogFailed(ILogger logger, string directConnectionKey, string exceptionType, TimeSpan retryDelay)
        {
            lock (_failures)
            {
                _failures.Add(directConnectionKey);
            }
        }
    }
}
