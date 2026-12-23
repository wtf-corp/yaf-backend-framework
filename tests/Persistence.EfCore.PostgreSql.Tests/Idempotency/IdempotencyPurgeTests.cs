using System.Collections.Concurrent;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;
using Persistence.EfCore.PostgreSql.Tests.Fixtures;
using YAF.Application;
using YAF.Application.Context;
using YAF.Application.Jobs;
using YAF.Application.Registration;
using YAF.Application.Scheduling;
using YAF.Application.Security;
using YAF.Application.UnitOfWork;
using YAF.Core.Ids;
using YAF.Core.Results;
using YAF.Infrastructure.Jobs;
using YAF.Infrastructure.Jobs.Cron;
using YAF.Persistence.EfCore.Idempotency;
using YAF.Persistence.EfCore.Jobs;
using YAF.Persistence.EfCore.PostgreSql;
using YAF.Testing;
using YAF.Testing.Integration;
using static Persistence.EfCore.PostgreSql.Tests.Protection.RepositoryProtectionTests;

namespace Persistence.EfCore.PostgreSql.Tests.Idempotency;

// The cron job yaf.idempotency.purge, which AddYafIdempotency registers (04 §6; 05 §2; 07 §3; plan 0038, T15). The purge runs as a cron
// execution does: as its system principal, without a tenant, in a unit of work. The rows are written and read as the migrator, with
// row-level security bypassed. The schedule tests start a host with AddYafJobs whose occurrence store is the test's, at 03:50 with 03:00 as
// each cron job's last occurrence.
[Trait("Category", "Docker")]
[Control("S10")]
public sealed class IdempotencyPurgeTests(YafPostgreSqlFixture postgres) : IClassFixture<YafPostgreSqlFixture>
{
    private const string Name = "yaf.idempotency.purge";
    private const string Control = "tests.control";

    private static readonly DateTimeOffset s_last = new(2026, 1, 1, 3, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset s_now = new(2026, 1, 1, 3, 50, 0, TimeSpan.Zero);

    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;
    private readonly TenantId _first = TenantId.New();
    private readonly TenantId _second = TenantId.New();
    private readonly OccurrenceStore _occurrences = new();

    [Fact]
    public async Task ExpiredRowsOfEveryTenant_AreDeleted_OthersStay()
    {
        var database = await RowsAsync();
        using var host = CronHost(database);

        (await RunCronJobAsync(host)).ShouldSucceed();

        (await KeysAsync(database)).Should().BeEquivalentTo([$"{_first.Value}/live", $"{_second.Value}/live"]);
    }

    [Fact]
    public async Task Purge_RunsInsideAnElevation()
    {
        using var host = CronHost(await RowsAsync());

        (await RunCronJobAsync(host)).ShouldSucceed();

        host.Events.Select(e => (e.Type, e.Reason)).Should().Equal(
            (SecurityEventTypes.ElevationStarted, "idempotency-purge"), (SecurityEventTypes.ElevationEnded, "idempotency-purge"));
    }

    // Registered without AddYafJobs, which runs nothing; with it, the first tick triggers the occurrence of 03:45.
    [Fact]
    public async Task TheJob_IsRegisteredWithItsDefaultSchedule()
    {
        using var withoutJobs = CronHost(await RowsAsync());
        using var scope = withoutJobs.CreateScope();
        using var host = await StartAsync();

        scope.ServiceProvider.GetServices<CronJobRegistration>().Should()
            .ContainSingle(job => job.Name == Name).Which.DefaultSchedule.Should().Be("0 45 3 * * *");
        (await TriggeredAsync(host)).Should().Equal((Name, s_now.AddMinutes(-5)), (Control, s_now.AddMinutes(-4)));
    }

    [Fact]
    public async Task CronJobsEnabledFalse_TurnsItOff()
    {
        using var host = await StartAsync(KeyValuePair.Create<string, string?>($"Cron:Jobs:{Name}:Enabled", "false"));

        (await TriggeredAsync(host)).Should().Equal((Control, s_now.AddMinutes(-4)));
    }

    // A database in which each tenant has a row that expired a minute ago and one that expires in an hour, keyed "<tenant>/<expired|live>".
    private async Task<YafTestDatabase> RowsAsync()
    {
        var database = await MigratedDatabase.CreateAsync(postgres, $"idempotency_purge_{Guid.CreateVersion7():N}", _ct).ConfigureAwait(true);
        await MigratorAsync(database, connection => new(
            "INSERT INTO yaf_idempotency (tenant_id, key, request_name, payload_hash, classification, created_at, expires_at) "
            + "SELECT t, t || '/' || k, 'tests.enrol', '\\x00', 'Public', $2, e FROM unnest($1::uuid[]) t, "
            + "(VALUES ('expired', $2 - interval '1 minute'), ('live', $2 + interval '1 hour')) AS v(k, e)",
            connection)
        {
            Parameters = { new() { Value = new[] { _first.Value, _second.Value } }, new() { Value = s_now } },
        }).ConfigureAwait(true);
        return database;
    }

    // A host whose scopes act as a cron execution's: the cron job's system principal, without a tenant. It keeps the security events.
    private Instance<CourseContext> CronHost(YafTestDatabase database) => new(
        database.RuntimeConnectionString,
        _first,
        Instance<CourseContext>.NewRingKeys(),
        new TestClock(s_now).TimeProvider,
        services => services
            .AddYafIdempotency<CourseContext>()
            .AddSingleton<IExecutionContextAccessor>(FakeExecutionContext.ForSystem($"cron:{Name}", _first).WithoutTenant()));

    // Runs one occurrence through the registration, in the unit of work of a scope of its own.
    private async Task<Result> RunCronJobAsync(Instance<CourseContext> host)
    {
        using var scope = host.CreateScope();
        var services = scope.ServiceProvider;
        var cronJob = services.GetServices<CronJobRegistration>().Should().ContainSingle(job => job.Name == Name).Subject;
        return await services.GetRequiredService<IUnitOfWork>()
            .ExecuteAsync(token => cronJob.InvokeAsync(services, new Occurrence(), token), _ct).ConfigureAwait(true);
    }

    private async Task<string[]> KeysAsync(YafTestDatabase database) => (string[])(await MigratorAsync(
        database, connection => new("SELECT coalesce(array_agg(key), '{}') FROM yaf_idempotency", connection)).ConfigureAwait(true))!;

    // Runs the command it creates as the migrator login, which owns the tables, with row-level security bypassed.
    private async Task<object?> MigratorAsync(YafTestDatabase database, Func<NpgsqlConnection, NpgsqlCommand> create)
    {
        var connection = new NpgsqlConnection(database.MigratorConnectionString);
        await using (connection.ConfigureAwait(true))
        {
            await connection.OpenAsync(_ct).ConfigureAwait(true);
            var bypass = new NpgsqlCommand("SELECT set_config('yaf.tenant_ids', '', false), set_config('yaf.bypass_rls', 'on', false)", connection);
            var command = create(connection);
            await using (bypass.ConfigureAwait(true))
            await using (command.ConfigureAwait(true))
            {
                await bypass.ExecuteNonQueryAsync(_ct).ConfigureAwait(true);
                return await command.ExecuteScalarAsync(_ct).ConfigureAwait(true);
            }
        }
    }

    // A started host of the test model with AddYafIdempotency, AddYafJobs, the test's occurrence store and the control cron job, which is
    // registered after the purge, so a tick comes to it last.
    private async Task<IHost> StartAsync(params KeyValuePair<string, string?>[] settings)
    {
        var database = await MigratedDatabase.CreateAsync(postgres, $"idempotency_purge_{Guid.CreateVersion7():N}", _ct).ConfigureAwait(true);
        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings { EnvironmentName = Environments.Development });
        builder.Configuration.AddInMemoryCollection(
            [.. Instance<CourseContext>.NewRingKeys(), .. settings, new("ConnectionStrings:courses", database.RuntimeConnectionString)]);
        builder.Services.AddSingleton(new TestClock(s_now).TimeProvider);
        builder.Services.AddYafApplication(_ => { });
        builder.AddYafPostgres<CourseContext>("courses");
        builder.Services.AddYafIdempotency<CourseContext>();
        builder.Services.AddSingleton(CronJobRegistration.Create<ControlCronJob>(Control, "0 46 3 * * *"));
        builder.AddYafJobs(configure => configure.UseJobs<CourseContext>());
        builder.Services.AddSingleton<ICronOccurrenceStore>(_occurrences);
        var host = builder.Build();
        await host.StartAsync(_ct).ConfigureAwait(true);
        return host;
    }

    // What the first tick triggered of the purge and the control cron job, once it has come to the latter; the other framework cron jobs
    // are left out.
    private async Task<IReadOnlyCollection<(string Name, DateTimeOffset ScheduledFor)>> TriggeredAsync(IHost host)
    {
        await _occurrences.ControlTriggered.WaitAsync(TimeSpan.FromSeconds(30), _ct).ConfigureAwait(true);
        await host.StopAsync(_ct).ConfigureAwait(true);
        return [.. _occurrences.Triggered.Where(triggered => triggered.Name is Name or Control)];
    }

    private sealed class Occurrence : CronContext
    {
        public override string Name => IdempotencyPurgeTests.Name;

        public override DateTimeOffset ScheduledFor => s_now;

        public override ValueTask ForEachTenantAsync(
            IReadOnlyCollection<TenantId> tenants, Func<TenantId, IJobScheduler, CancellationToken, ValueTask> schedule, CancellationToken ct)
            => throw new InvalidOperationException("The purge does not fan out.");
    }

    // Abstract, so that the generated registry of this assembly does not list it; no test runs it.
    private abstract class ControlCronJob : ICronJob
    {
        public abstract ValueTask<Result> ExecuteAsync(CronContext ctx, CancellationToken ct);
    }

    // Keeps the occurrences the trigger triggers, writing no job row.
    private sealed class OccurrenceStore : ICronOccurrenceStore
    {
        private readonly TaskCompletionSource _control = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly ConcurrentQueue<(string Name, DateTimeOffset ScheduledFor)> _triggered = new();

        public Task ControlTriggered => _control.Task;

        public IReadOnlyCollection<(string Name, DateTimeOffset ScheduledFor)> Triggered => _triggered;

        public ValueTask<DateTimeOffset?> LastAsync(string jobName, CancellationToken ct) => ValueTask.FromResult<DateTimeOffset?>(s_last);

        public ValueTask<bool> TryTriggerAsync(string jobName, DateTimeOffset scheduledFor, StoredJob job, CancellationToken ct)
        {
            _triggered.Enqueue((jobName, scheduledFor));
            if (jobName == Control)
            {
                _control.TrySetResult();
            }

            return ValueTask.FromResult(true);
        }

        public ValueTask<int> RecordSkippedAsync(string jobName, IReadOnlyCollection<DateTimeOffset> scheduledFor, CancellationToken ct) => default;

        public ValueTask<int> PurgeAsync(DateTimeOffset before, CancellationToken ct) => ValueTask.FromResult(0);
    }
}
