using System.Security.Cryptography;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;
using Microsoft.Extensions.Options;
using Npgsql;
using Persistence.EfCore.PostgreSql.Tests.Fixtures;
using Persistence.EfCore.PostgreSql.Tests.Messaging.OutboxFixtures;
using YAF.Application;
using YAF.Application.Context;
using YAF.Application.Messaging;
using YAF.Application.Telemetry;
using YAF.Core.Ids;
using YAF.Core.Results;
using YAF.Infrastructure.Health;
using YAF.Infrastructure.Messaging;
using YAF.Infrastructure.Messaging.Outbox;
using YAF.Persistence.EfCore.Idempotency;
using YAF.Persistence.EfCore.Messaging;
using YAF.Persistence.EfCore.Migrator;
using YAF.Persistence.EfCore.PostgreSql;
using YAF.Persistence.EfCore.PostgreSql.Messaging;
using YAF.Testing;
using YAF.Testing.Integration;

namespace Persistence.EfCore.PostgreSql.Tests.Messaging;

// The outbox wake-up across instances (06 §3.1, wake-up; 05 §10, §11 "Pooling"; plan 0028, T8, deviation 1): the listener of a context with
// an outbox listens for NOTIFY yaf_outbox on ConnectionStrings:<name>-direct only, and wakes the host's relay through its local signal. The
// host's clock stands still and its poll interval is ten minutes, so a row published comes from a notification, never from a poll. Rows are
// written and notifications sent from sessions outside the host, as another instance of the service does.
[Collection(YafCollections.Global)]
[Trait("Category", "Docker")]
public sealed class OutboxNotificationTests(YafPostgreSqlFixture postgres) : IClassFixture<YafPostgreSqlFixture>
{
    private static readonly TimeSpan s_pollInterval = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan s_timeout = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan s_wakeUp = TimeSpan.FromSeconds(5);

    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;
    private readonly TestClock _clock = new();
    private readonly MeasureProbe _probe = new();

    [Fact]
    public async Task NotificationFromAnotherSession_WakesTheRelayBeforeThePoll()
    {
        var database = await CreateDatabaseAsync();
        using var host = ServiceHost(database, direct: true);
        await host.StartAsync(_ct);
        await IdleAndListeningAsync(database);

        var row = await InsertRowAsync(database);
        await NotifyAsync(database);

        await WaitForPublishedAsync(database, row);
        await host.StopAsync(_ct);
    }

    [Fact]
    public async Task WithoutDirectConnection_PollsAndSaysSo()
    {
        var database = await CreateDatabaseAsync();
        using var host = ServiceHost(database, direct: false);

        await host.StartAsync(_ct);
        await Listener(host.Services).ExecuteTask!.WaitAsync(s_timeout, _ct);

        WakeUpModes(host.Services).Should().Equal("polling");
        (await ListenerPidAsync(database)).Should().BeNull();
        await host.StopAsync(_ct);
    }

    [Fact]
    public async Task WithDirectConnection_SaysNotifications()
    {
        var database = await CreateDatabaseAsync();
        using var host = ServiceHost(database, direct: true);

        await host.StartAsync(_ct);
        await ListeningAsync(database);

        WakeUpModes(host.Services).Should().Equal("notifications");
        await host.StopAsync(_ct);
    }

    [Fact]
    public async Task DirectConnectionWithoutVerifyFull_FailsTheStartOutsideDevelopment()
    {
        var verified = new NpgsqlConnectionStringBuilder(postgres.ConnectionString) { SslMode = SslMode.VerifyFull }.ConnectionString;
        var unverified = new NpgsqlConnectionStringBuilder(postgres.ConnectionString) { SslMode = SslMode.Prefer }.ConnectionString;
        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings { EnvironmentName = Environments.Production });
        builder.Configuration.AddInMemoryCollection([
            KeyValuePair.Create<string, string?>("ConnectionStrings:courses", verified),
            KeyValuePair.Create<string, string?>("ConnectionStrings:courses-direct", unverified),
            KeyValuePair.Create<string, string?>("Redaction:Hmac:KeyId", "1"),
            KeyValuePair.Create<string, string?>("Redaction:Hmac:Key", Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))),
        ]);
        TestKeys.AddTo(builder);
        builder.Services.AddSingleton(_clock.TimeProvider);
        builder.Services.AddYafApplication(_ => { });
        builder.AddYafPostgres<CourseContext>("courses");
        using var host = builder.Build();

        var start = () => host.StartAsync(_ct);

        await start.Should().ThrowAsync<OptionsValidationException>().WithMessage("ConnectionStrings:courses-direct must set SSL Mode=VerifyFull*");
    }

    [Fact]
    public async Task ListenerConnectionLost_LogsItsTypeAndListensAgain()
    {
        var database = await CreateDatabaseAsync();
        using var host = ServiceHost(database, direct: true);
        await host.StartAsync(_ct);
        var first = await ListeningAsync(database);

        await TerminateAsync(database, first);

        // The listener listens again after a poll interval on the host's clock, so the clock moves until another session listens.
        await Eventually.Async(
            async () =>
            {
                _clock.Advance(s_pollInterval);
                (await ListenerPidAsync(database).ConfigureAwait(true)).Should().NotBeNull().And.NotBe(first);
            },
            s_timeout,
            _ct);
        var failure = Logs(host.Services).First(Failed);
        failure.Level.Should().Be(LogLevel.Warning);
        failure.Exception.Should().BeNull();
        failure.GetStructuredStateValue("ExceptionType").Should().NotBeNullOrEmpty();
        await host.StopAsync(_ct);
    }

    [Fact]
    public async Task MigratorHost_DoesNotListen()
    {
        using var host = ServiceHost(
            new YafTestDatabase("Host=localhost;Database=none", "Host=localhost;Database=none", "none"),
            direct: true,
            builder => builder.Services.AddHostedService<MigratorWorker<CourseContext>>());
        var listener = Listener(host.Services);

        await listener.StartAsync(_ct);
        await listener.ExecuteTask!.WaitAsync(s_timeout, _ct);

        listener.ExecuteTask.IsCompletedSuccessfully.Should().BeTrue();
        WakeUpModes(host.Services).Should().BeEmpty();
    }

    [Fact]
    public async Task Listener_RegistersItsHeartbeat()
    {
        var database = await CreateDatabaseAsync();
        using var host = ServiceHost(database, direct: true);
        await host.StartAsync(_ct);
        await ListeningAsync(database);

        var register = () => host.Services.GetRequiredService<IHeartbeatRegistry>().Register("yaf.outbox-listener", TimeSpan.FromSeconds(1));

        register.Should().Throw<InvalidOperationException>();
        await host.StopAsync(_ct);
    }

    [Fact]
    public async Task ReceivedNotification_SendsNone()
    {
        var database = await CreateDatabaseAsync();
        var sent = new CountingSignal();
        using var host = ServiceHost(database, direct: true, builder => builder.Services.Replace(ServiceDescriptor.Singleton<IOutboxSignal>(sent)));
        await host.StartAsync(_ct);
        await IdleAndListeningAsync(database);

        var row = await InsertRowAsync(database);
        await NotifyAsync(database);

        await WaitForPublishedAsync(database, row);
        sent.Count.Should().Be(0);
        await host.StopAsync(_ct);
    }

    [Fact]
    public async Task CommitOnOneHost_WakesTheRelayOfAnother()
    {
        var database = await CreateDatabaseAsync();
        using var hostB = ServiceHost(database, direct: true);
        await hostB.StartAsync(_ct);
        await IdleAndListeningAsync(database);
        using var hostA = ServiceHost(database, direct: true, probe: new MeasureProbe { Hold = true });
        await hostA.StartAsync(_ct);

        (await PublishAsync(hostA)).IsSuccess.Should().BeTrue();

        // Host A's relay claims nothing, so the row is published by host B, whose clock stands still.
        await WaitForAllPublishedAsync(database, s_wakeUp);
        await hostA.StopAsync(_ct);
        await hostB.StopAsync(_ct);
    }

    [Fact]
    public async Task HostWithoutDirectConnection_SendsNoNotification()
    {
        var database = await CreateDatabaseAsync();
        using var host = ServiceHost(database, direct: false);
        await host.StartAsync(_ct);
        await _probe.Measured.Task.WaitAsync(s_timeout, _ct);

        var received = await NotificationsAsync(database, async () =>
        {
            (await PublishAsync(host).ConfigureAwait(true)).IsSuccess.Should().BeTrue();
            await WaitForAllPublishedAsync(database, s_wakeUp).ConfigureAwait(true);
        });

        received.Should().BeEmpty();
        host.Services.GetRequiredService<IOutboxSignal>().Should().NotBeOfType<OutboxNotifier>();
        await host.StopAsync(_ct);
    }

    // The direct connection refuses every connection, so no notification can go out, and the local relay, whose clock stands still, still
    // publishes the row at once.
    [Fact]
    public async Task FailedNotification_DoesNotFailTheCommand()
    {
        var database = await CreateDatabaseAsync();
        var refused = new NpgsqlConnectionStringBuilder(database.RuntimeConnectionString) { Host = "127.0.0.1", Port = 1 }.ConnectionString;
        using var host = ServiceHost(database, direct: true, directConnectionString: refused);
        await host.StartAsync(_ct);
        await _probe.Measured.Task.WaitAsync(s_timeout, _ct);

        (await PublishAsync(host)).IsSuccess.Should().BeTrue();

        await WaitForAllPublishedAsync(database, s_wakeUp);
        var notifier = host.Services.GetRequiredService<IOutboxSignal>().Should().BeOfType<OutboxNotifier>().Subject;
        await notifier.Sent.WaitAsync(s_timeout, _ct);
        await host.StopAsync(_ct);
    }

    [Fact]
    public async Task Notify_WakesTheLocalRelayBeforeItSends()
    {
        var local = new CountingSignal();
        var notifier = new OutboxNotifier(local, "Host=127.0.0.1;Port=1");
        await using (notifier)
        {
            notifier.Notify();

            local.Count.Should().Be(1);
        }
    }

    [Fact]
    public async Task ManyCommits_SendFewerNotificationsThanCommits()
    {
        const int commits = 50;
        var database = await CreateDatabaseAsync();
        using var host = ServiceHost(database, direct: true);
        var notifier = (OutboxNotifier)host.Services.GetRequiredService<IOutboxSignal>();

        // The unit of work notifies once after each commit that wrote an outbox row.
        var received = await NotificationsAsync(database, () =>
        {
            for (var i = 0; i < commits; i++)
            {
                notifier.Notify();
            }

            return notifier.Sent;
        });

        received.Should().NotBeEmpty().And.HaveCountLessThan(commits);
    }

    // A call that finds a notification being sent, and then finds the sending loop ended before it can ask for another, sends one itself
    // (item 39). The hook holds the second call between its two compare-exchanges until the first call's loop has ended.
    [Fact]
    public async Task NotifyAsTheSendingEnds_SendsAnother()
    {
        var database = await CreateDatabaseAsync();
        var notifier = new OutboxNotifier(null, database.RuntimeConnectionString);
        await using (notifier)
        {
            var held = false;
            var received = await NotificationsAsync(database, () =>
            {
                notifier.Notify();
                notifier.BetweenCompareExchanges = () =>
                {
                    notifier.BetweenCompareExchanges = null;
                    held = SpinWait.SpinUntil(() => notifier.Sent.IsCompleted, s_timeout);
                };
                notifier.Notify();
                return notifier.Sent;
            });

            held.Should().BeTrue();
            received.Should().HaveCount(2);
        }
    }

    // A provider disposed synchronously disposes the notifier too (item 40).
    [Fact]
    public void SynchronousDisposal_DoesNotThrow()
    {
        using var host = ServiceHost(new YafTestDatabase("Host=localhost;Database=none", "Host=localhost;Database=none", "none"), direct: true);
        host.Services.GetRequiredService<IOutboxSignal>().Should().BeOfType<OutboxNotifier>();

        var dispose = () => ((IDisposable)host.Services).Dispose();

        dispose.Should().NotThrow();
    }

    [Fact]
    public void Notifier_WinsWhenPostgresIsAddedFirst()
    {
        using var host = ServiceHost(new YafTestDatabase("Host=localhost;Database=none", "Host=localhost;Database=none", "none"), direct: true);

        host.Services.GetServices<IOutboxSignal>().Should().ContainSingle().Which.Should().BeOfType<OutboxNotifier>();
    }

    [Fact]
    public void Notifier_WinsWhenMessagingIsAddedFirst()
    {
        using var host = ServiceHost(
            new YafTestDatabase("Host=localhost;Database=none", "Host=localhost;Database=none", "none"), direct: true, messagingFirst: true);

        host.Services.GetServices<IOutboxSignal>().Should().ContainSingle().Which.Should().BeOfType<OutboxNotifier>();
    }

    private static bool Failed(FakeLogRecord record) => record.Id.Id == TelemetryCatalog.OutboxListenerFailed;

    private static OutboxListener Listener(IServiceProvider services) => services.GetServices<IHostedService>().OfType<OutboxListener>().Single();

    private static IReadOnlyList<FakeLogRecord> Logs(IServiceProvider services) => services.GetRequiredService<FakeLogCollector>().GetSnapshot();

    // The wake-up modes the host logged with 2013, in order.
    private static IEnumerable<string?> WakeUpModes(IServiceProvider services) => Logs(services)
        .Where(record => record.Id.Id == TelemetryCatalog.OutboxWakeUpMode)
        .Select(record => record.GetStructuredStateValue("WakeUpMode"));

    private Task<YafTestDatabase> CreateDatabaseAsync()
        => MigratedDatabase.CreateAsync(postgres, $"notify_{Guid.CreateVersion7():N}", _ct);

    // A service of the test model with an outbox, its relay, the in-memory transport and this assembly's handlers; with
    // ConnectionStrings:courses-direct, the runtime role's connection unless another is given, when direct is true. The relay's store has the
    // probe in front of it, the test's own unless another is given.
    private IHost ServiceHost(
        YafTestDatabase database,
        bool direct,
        Action<HostApplicationBuilder>? configure = null,
        MeasureProbe? probe = null,
        string? directConnectionString = null,
        bool messagingFirst = false)
    {
        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings { EnvironmentName = Environments.Development });
        builder.Configuration.AddInMemoryCollection([
            KeyValuePair.Create<string, string?>("ConnectionStrings:courses", database.RuntimeConnectionString),
            KeyValuePair.Create("ConnectionStrings:courses-direct", direct ? directConnectionString ?? database.RuntimeConnectionString : null),
            KeyValuePair.Create<string, string?>("Messaging:App", "tests"),
            KeyValuePair.Create<string, string?>("Messaging:Service", "courses"),
            KeyValuePair.Create<string, string?>("Messaging:Transport", "InMemory"),
            KeyValuePair.Create<string, string?>("Messaging:Topology", "Provision"),
            KeyValuePair.Create<string, string?>("Outbox:PollInterval", s_pollInterval.ToString()),
        ]);
        builder.Logging.AddFakeLogging();
        builder.Services.AddSingleton(_clock.TimeProvider);
        builder.Services.AddScoped(_ => new RequestContext());
        builder.Services.AddYafApplication(app => app.AddHandlersFrom<OutboxHost>().UsePipeline(pipeline => pipeline.UseDefaults()));
        var accessor = builder.Services.Single(descriptor => descriptor.ServiceType == typeof(IExecutionContextAccessor));
        builder.Services.Remove(accessor);
        builder.Services.AddScoped(provider => provider.GetRequiredService<RequestContext>().Context
            ?? (IExecutionContextAccessor)accessor.ImplementationFactory!(provider));
        TestKeys.AddTo(builder);
        if (messagingFirst)
        {
            // The first call registers the relay and its signal; UseOutbox needs the context, so it comes in the second.
            builder.AddYafMessaging(_ => { });
        }

        builder.AddYafPostgres<CourseContext>("courses");
        builder.Services.AddYafIdempotency<CourseContext>();
        builder.AddYafMessaging(messaging => messaging
            .UseOutbox<CourseContext>()
            .PublishEventsFrom(typeof(CourseAnnouncedV1).Assembly)
            .UseTransportFromConfiguration());
        var store = builder.Services.Single(descriptor => descriptor.ServiceType == typeof(IOutboxStore));
        builder.Services.Remove(store);
        builder.Services.AddScoped(provider => (probe ?? _probe).Watch((IOutboxStore)store.ImplementationFactory!(provider)));
        configure?.Invoke(builder);
        return builder.Build();
    }

    // Waits until the relay has measured its backlog after its first cycles, so that it waits for a signal or its poll, and until the
    // listener's session listens.
    private async Task IdleAndListeningAsync(YafTestDatabase database)
    {
        await _probe.Measured.Task.WaitAsync(s_timeout, _ct).ConfigureAwait(true);
        await ListeningAsync(database).ConfigureAwait(true);
    }

    // Waits until a session of the test database listens, and returns its process id.
    private async Task<int> ListeningAsync(YafTestDatabase database)
    {
        int? pid = null;
        await Eventually.Async(
            async () =>
            {
                pid = await ListenerPidAsync(database).ConfigureAwait(true);
                pid.Should().NotBeNull();
            },
            s_timeout,
            _ct).ConfigureAwait(true);
        return pid!.Value;
    }

    private Task WaitForPublishedAsync(YafTestDatabase database, Guid row) => Eventually.Async(
        async () => (await ScalarAsync(database, connection => new("SELECT published_at IS NOT NULL FROM yaf_outbox WHERE id = $1", connection)
        {
            Parameters = { new() { Value = row } },
        }).ConfigureAwait(true)).Should().Be(true),
        s_timeout,
        _ct);

    // Waits until every row of the outbox is published; true only once there is a row.
    private Task WaitForAllPublishedAsync(YafTestDatabase database, TimeSpan timeout) => Eventually.Async(
        async () => (await ScalarAsync(database, connection => new("SELECT bool_and(published_at IS NOT NULL) FROM yaf_outbox", connection))
            .ConfigureAwait(true)).Should().Be(true),
        timeout,
        _ct);

    // Sends a command that publishes one event, as a user of a new tenant in a scope of its own, as an entry point does.
    private async Task<Result> PublishAsync(IHost host)
    {
        var scope = host.Services.CreateAsyncScope();
        await using (scope.ConfigureAwait(true))
        {
            scope.ServiceProvider.GetRequiredService<RequestContext>().Context = FakeExecutionContext.ForUser(UserId.New(), TenantId.New());
            return await scope.ServiceProvider.GetRequiredService<IDispatcher>()
                .SendAsync(new PublishHandler.Command(publisher => publisher.Publish(new CourseAnnouncedV1(1))), _ct)
                .ConfigureAwait(true);
        }
    }

    // The payloads of the notifications on yaf_outbox that a session of its own receives while act runs: once act has completed, it sends a
    // NOTIFY of its own and reads until that arrives, so every notification sent before is counted.
    private async Task<IReadOnlyList<string>> NotificationsAsync(YafTestDatabase database, Func<Task> act)
    {
        var connection = new NpgsqlConnection(SuperuserConnectionString(database));
        await using (connection.ConfigureAwait(true))
        {
            var received = new List<string>();
            connection.Notification += (_, notification) => received.Add(notification.Payload);
            await connection.OpenAsync(_ct).ConfigureAwait(true);
            var listen = new NpgsqlCommand("LISTEN yaf_outbox", connection);
            await using (listen.ConfigureAwait(true))
            {
                await listen.ExecuteNonQueryAsync(_ct).ConfigureAwait(true);
            }

            await act().ConfigureAwait(true);
            await ScalarAsync(database, other => new("NOTIFY yaf_outbox, 'end'", other)).ConfigureAwait(true);
            while (!received.Contains("end"))
            {
                (await connection.WaitAsync(s_timeout, _ct).ConfigureAwait(true)).Should().BeTrue();
            }

            return received[..received.IndexOf("end")];
        }
    }

    // Commits one due row of a new tenant, as another instance's unit of work does.
    private async Task<Guid> InsertRowAsync(YafTestDatabase database)
    {
        var id = Guid.CreateVersion7();
        await ScalarAsync(database, connection => new(
            "INSERT INTO yaf_outbox (id, tenant_id, type, envelope, created_at, not_before, attempts) "
            + "VALUES ($1, $2, 'tests.outbox.course-announced.v1', '{}'::jsonb, $3, $3, 0)",
            connection)
        {
            Parameters = { new() { Value = id }, new() { Value = TenantId.New().Value }, new() { Value = _clock.Now } },
        }).ConfigureAwait(true);
        return id;
    }

    private Task<object?> NotifyAsync(YafTestDatabase database) => ScalarAsync(database, connection => new("NOTIFY yaf_outbox", connection));

    private Task<object?> TerminateAsync(YafTestDatabase database, int pid) => ScalarAsync(
        database, connection => new("SELECT pg_terminate_backend($1)", connection) { Parameters = { new() { Value = pid } } });

    // The process id of the session of the test database whose last command was LISTEN yaf_outbox, if one is connected.
    private async Task<int?> ListenerPidAsync(YafTestDatabase database) => await ScalarAsync(database, connection => new(
        "SELECT pid FROM pg_stat_activity WHERE datname = current_database() AND query = 'LISTEN yaf_outbox'", connection))
        .ConfigureAwait(true) as int?;

    // Runs the command it creates on the test database as the server's superuser, which sees every session and every tenant's rows, and
    // returns the first column of its first row.
    private async Task<object?> ScalarAsync(YafTestDatabase database, Func<NpgsqlConnection, NpgsqlCommand> create)
    {
        var connection = new NpgsqlConnection(SuperuserConnectionString(database));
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

    // The server's superuser on the test database, which sees every session and every tenant's rows.
    private string SuperuserConnectionString(YafTestDatabase database) => new NpgsqlConnectionStringBuilder(postgres.ConnectionString)
    {
        Database = new NpgsqlConnectionStringBuilder(database.RuntimeConnectionString).Database,
    }.ConnectionString;

    // Completes Measured once the relay has measured its backlog, which it does after the cycles of a wake-up and before it waits again. With
    // Hold, the relay claims nothing, so that another host's relay takes the rows.
    private sealed class MeasureProbe
    {
        public TaskCompletionSource Measured { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public bool Hold { get; init; }

        public IOutboxStore Watch(IOutboxStore store) => new Store(store, this);

        private sealed class Store(IOutboxStore inner, MeasureProbe probe) : IOutboxStore
        {
            public void Add(OutboxMessage message) => inner.Add(message);

            public ValueTask<IReadOnlyList<OutboxMessage>> ClaimAsync(OutboxClaim claim, CancellationToken ct)
                => probe.Hold ? ValueTask.FromResult<IReadOnlyList<OutboxMessage>>([]) : inner.ClaimAsync(claim, ct);

            public ValueTask MarkPublishedAsync(MessageId id, CancellationToken ct) => inner.MarkPublishedAsync(id, ct);

            public async ValueTask<OutboxBacklog> MeasureAsync(CancellationToken ct)
            {
                var backlog = await inner.MeasureAsync(ct).ConfigureAwait(false);
                probe.Measured.TrySetResult();
                return backlog;
            }

            public ValueTask RecordFailureAsync(MessageId id, int attempts, DateTimeOffset notBefore, string lastError, bool park, CancellationToken ct)
                => inner.RecordFailureAsync(id, attempts, notBefore, lastError, park, ct);

            public ValueTask ReleaseClaimsAsync(string holder, CancellationToken ct) => inner.ReleaseClaimsAsync(holder, ct);
        }
    }

    // The context of a scope when a test gives one; otherwise the scope's context is the one its entry point began, as the relay's is.
    private sealed class RequestContext
    {
        public FakeExecutionContext? Context { get; set; }
    }

    // Counts the notifications sent through IOutboxSignal.
    private sealed class CountingSignal : IOutboxSignal
    {
        private int _count;

        public int Count => Volatile.Read(ref _count);

        public void Notify() => Interlocked.Increment(ref _count);
    }
}
