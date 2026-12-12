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
using YAF.Application.Telemetry;
using YAF.Core.Ids;
using YAF.Infrastructure.Health;
using YAF.Infrastructure.Messaging;
using YAF.Infrastructure.Messaging.Outbox;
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

    private static bool Failed(FakeLogRecord record) => record.Id.Id == TelemetryCatalog.OutboxListenerFailed;

    private static OutboxListener Listener(IServiceProvider services) => services.GetServices<IHostedService>().OfType<OutboxListener>().Single();

    private static IReadOnlyList<FakeLogRecord> Logs(IServiceProvider services) => services.GetRequiredService<FakeLogCollector>().GetSnapshot();

    // The wake-up modes the host logged with 2013, in order.
    private static IEnumerable<string?> WakeUpModes(IServiceProvider services) => Logs(services)
        .Where(record => record.Id.Id == TelemetryCatalog.OutboxWakeUpMode)
        .Select(record => record.GetStructuredStateValue("WakeUpMode"));

    private Task<YafTestDatabase> CreateDatabaseAsync()
        => MigratedDatabase.CreateAsync(postgres, $"notify_{Guid.CreateVersion7():N}", _ct);

    // A service of the test model with an outbox, its relay and the in-memory transport; with ConnectionStrings:courses-direct, the runtime
    // role's connection, when direct is true. The relay's store has the probe in front of it.
    private IHost ServiceHost(YafTestDatabase database, bool direct, Action<HostApplicationBuilder>? configure = null)
    {
        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings { EnvironmentName = Environments.Development });
        builder.Configuration.AddInMemoryCollection([
            KeyValuePair.Create<string, string?>("ConnectionStrings:courses", database.RuntimeConnectionString),
            KeyValuePair.Create("ConnectionStrings:courses-direct", direct ? database.RuntimeConnectionString : null),
            KeyValuePair.Create<string, string?>("Messaging:App", "tests"),
            KeyValuePair.Create<string, string?>("Messaging:Service", "courses"),
            KeyValuePair.Create<string, string?>("Messaging:Transport", "InMemory"),
            KeyValuePair.Create<string, string?>("Messaging:Topology", "Provision"),
            KeyValuePair.Create<string, string?>("Outbox:PollInterval", s_pollInterval.ToString()),
        ]);
        builder.Logging.AddFakeLogging();
        builder.Services.AddSingleton(_clock.TimeProvider);
        builder.Services.AddYafApplication(_ => { });
        TestKeys.AddTo(builder);
        builder.AddYafPostgres<CourseContext>("courses");
        builder.AddYafMessaging(messaging => messaging
            .UseOutbox<CourseContext>()
            .PublishEventsFrom(typeof(CourseAnnouncedV1).Assembly)
            .UseTransportFromConfiguration());
        var store = builder.Services.Single(descriptor => descriptor.ServiceType == typeof(IOutboxStore));
        builder.Services.Remove(store);
        builder.Services.AddScoped(provider => _probe.Watch((IOutboxStore)store.ImplementationFactory!(provider)));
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
        var connection = new NpgsqlConnection(new NpgsqlConnectionStringBuilder(postgres.ConnectionString)
        {
            Database = new NpgsqlConnectionStringBuilder(database.RuntimeConnectionString).Database,
        }.ConnectionString);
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

    // Completes Measured once the relay has measured its backlog, which it does after the cycles of a wake-up and before it waits again.
    private sealed class MeasureProbe
    {
        public TaskCompletionSource Measured { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public IOutboxStore Watch(IOutboxStore store) => new Store(store, this);

        private sealed class Store(IOutboxStore inner, MeasureProbe probe) : IOutboxStore
        {
            public void Add(OutboxMessage message) => inner.Add(message);

            public ValueTask<IReadOnlyList<OutboxMessage>> ClaimAsync(OutboxClaim claim, CancellationToken ct) => inner.ClaimAsync(claim, ct);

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

    // Counts the notifications sent through IOutboxSignal, as the notifier of T9 would send them.
    private sealed class CountingSignal : IOutboxSignal
    {
        private int _count;

        public int Count => Volatile.Read(ref _count);

        public void Notify() => Interlocked.Increment(ref _count);
    }
}
