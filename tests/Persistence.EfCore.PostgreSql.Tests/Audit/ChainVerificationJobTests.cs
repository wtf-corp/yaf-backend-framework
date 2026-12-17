using System.Collections.Concurrent;
using System.Reflection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;
using Persistence.EfCore.PostgreSql.Tests.Fixtures;
using YAF.Application;
using YAF.Application.Authorization;
using YAF.Application.Context;
using YAF.Application.Jobs;
using YAF.Application.Pipeline;
using YAF.Application.Registration;
using YAF.Application.Scheduling;
using YAF.Application.Security;
using YAF.Application.UnitOfWork;
using YAF.Core.Ids;
using YAF.Core.Results;
using YAF.Infrastructure.Jobs;
using YAF.Infrastructure.Jobs.Cron;
using YAF.Persistence.EfCore.Audit;
using YAF.Persistence.EfCore.Jobs;
using YAF.Persistence.EfCore.PostgreSql;
using YAF.Testing;
using YAF.Testing.Integration;
using static Persistence.EfCore.PostgreSql.Tests.Protection.RepositoryProtectionTests;

namespace Persistence.EfCore.PostgreSql.Tests.Audit;

// The cron job yaf.audit.verify, which the audit feature registers as a CronJobRegistration service (05 §7; 07 §3; plan 0032, Q4, Q7, T55).
// The first tests run its registration as a cron execution does: as its system principal, without a tenant, in a unit of work. The schedule
// tests start a host with AddYafJobs whose occurrence store is the test's, at 11:20 with 10:17 as each cron job's last occurrence. A
// snapshot's xmin is held back by a transaction open anywhere on the server, so the class has a container of its own.
[Trait("Category", "Docker")]
[Control("S10")]
[Control("C-LG-2")]
public sealed class ChainVerificationJobTests(YafPostgreSqlFixture postgres) : IClassFixture<YafPostgreSqlFixture>
{
    private const string Name = "yaf.audit.verify";
    private const string Control = "tests.control";

    private static readonly DateTimeOffset s_last = new(2026, 1, 1, 10, 17, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset s_now = new(2026, 1, 1, 11, 20, 0, TimeSpan.Zero);

    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;
    private readonly TenantId _first = TenantId.New();
    private readonly TenantId _second = TenantId.New();
    private readonly KeyValuePair<string, string?>[] _keys = Instance<CourseContext>.NewRingKeys();
    private readonly OccurrenceStore _occurrences = new();

    [Fact]
    public async Task CronJob_VerifiesEveryTenantsChain()
    {
        var database = await SealedChainsAsync();
        using var host = CronHost(database);

        (await RunCronJobAsync(host)).ShouldSucceed();

        (await AnchoredTenantsAsync(database)).Should().BeEquivalentTo([_first.Value, _second.Value]);
        host.Events.Should().NotContain(e => e.Type == SecurityEventTypes.AuditChainBroken);
    }

    // The run succeeds: the broken chain is reported once, by the verifier, and the intact chain's anchor is kept.
    [Fact]
    public async Task BrokenChain_RecordsAuditChainBroken()
    {
        var database = await SealedChainsAsync();
        await MigratorAsync(
            database,
            connection => new("UPDATE yaf_audit SET origin = 'forged' WHERE tenant_id = $1", connection) { Parameters = { new() { Value = _first.Value } } });
        using var host = CronHost(database);

        (await RunCronJobAsync(host)).ShouldSucceed();

        host.Events.Should().ContainSingle(e => e.Type == SecurityEventTypes.AuditChainBroken)
            .Which.Should().Match<SecurityEvent>(e => e.Severity == SecurityEventSeverity.Critical && e.Tenant == _first);
        (await AnchoredTenantsAsync(database)).Should().Equal(_second.Value);
    }

    [Fact]
    public async Task Job_OpensAnElevationOfItsOwn()
    {
        using var host = CronHost(await SealedChainsAsync());

        (await RunCronJobAsync(host)).ShouldSucceed();

        host.Events.Select(e => (e.Type, e.Reason)).Should().Equal(
            (SecurityEventTypes.ElevationStarted, "audit-verification"), (SecurityEventTypes.ElevationEnded, "audit-verification"));
    }

    // Its limit is its own, not Yaf:Pipeline:DefaultTimeout (owner's decisions of 2026-12-16 and 2026-12-17 on #1746): the job runner runs the
    // occurrence of 11:17 that the trigger records, and a verification that takes 2 s on the clock is not cancelled after the default's 1 s.
    [Fact]
    public async Task CronJob_HasALimitOfItsOwn()
    {
        typeof(AuditChainVerificationJob).GetCustomAttribute<TimeoutAttribute>().Should().BeEquivalentTo(new { Seconds = 3000 });
        var clock = new TestClock(s_now);
        var verifier = new WaitingVerifier(clock.TimeProvider, TimeSpan.FromSeconds(2));
        using var host = await HostAsync(
            clock,
            [new("Yaf:Pipeline:DefaultTimeout", "00:00:01")],
            async (builder, database) =>
            {
                builder.AddYafJobs(configure => configure.UseJobs<CourseContext>());
                builder.Services.AddSingleton<IAuditChainVerifier>(verifier);
                await MigratorAsync(database, connection => new(
                    "INSERT INTO yaf_cron_occurrences (job_name, scheduled_for, status, created_at) VALUES ($1, $2, 'skipped', $2)", connection)
                {
                    Parameters = { new() { Value = Name }, new() { Value = s_last } },
                }).ConfigureAwait(true);
            });

        await verifier.Waiting.WaitAsync(TimeSpan.FromSeconds(30), _ct);
        clock.Advance(TimeSpan.FromSeconds(2));

        (await verifier.Finished.WaitAsync(TimeSpan.FromSeconds(30), _ct)).Should().BeTrue("the default limit must not cancel the run");
        await host.StopAsync(_ct);
    }

    [Fact]
    public async Task HostWithAuditAndWithoutJobs_StillStarts()
    {
        using var host = await StartAsync(jobs: false);

        host.Services.GetServices<CronJobRegistration>().Should().ContainSingle(job => job.Name == Name);
        await host.StopAsync(_ct);
    }

    [Fact]
    public async Task Schedule_ComesFromCronJobsConfiguration()
    {
        using var host = await StartAsync(jobs: true, [new($"Cron:Jobs:{Name}", "0 5 * * * *")]);

        (await TriggeredAsync(host)).Should().Equal((Name, s_now.AddMinutes(-15)), (Control, s_now.AddMinutes(-1)));
    }

    [Fact]
    public async Task WithoutAnySetting_RunsOnItsDefaultSchedule()
    {
        using var host = await StartAsync(jobs: true);

        (await TriggeredAsync(host)).Should().Equal((Name, s_now.AddMinutes(-3)), (Control, s_now.AddMinutes(-1)));
    }

    [Fact]
    public async Task DisabledInConfiguration_IsNotTriggered()
    {
        using var host = await StartAsync(jobs: true, [new($"Cron:Jobs:{Name}:Enabled", "false")]);

        (await TriggeredAsync(host)).Should().Equal((Control, s_now.AddMinutes(-1)));
    }

    // A database in which each of the two tenants has one sealed audit row.
    private async Task<YafTestDatabase> SealedChainsAsync()
    {
        var database = await MigratedDatabase.CreateAsync(postgres, $"verify_job_{Guid.CreateVersion7():N}", _ct).ConfigureAwait(true);
        await SaveCourseAsync(database, _first).ConfigureAwait(true);
        await SaveCourseAsync(database, _second).ConfigureAwait(true);
        using var sealer = CronHost(database);
        using var scope = sealer.CreateScope();
        var elevation = await scope.ServiceProvider.GetRequiredService<ITenantElevation>().CrossTenantAsync("audit-sealer", _ct).ConfigureAwait(true);
        await using (elevation.ConfigureAwait(true))
        {
            (await scope.ServiceProvider.GetRequiredService<IAuditSealer>().SealAsync(_ct).ConfigureAwait(true)).Should().Be(2);
        }

        return database;
    }

    private async Task SaveCourseAsync(YafTestDatabase database, TenantId tenant)
    {
        using var writer = new Instance<CourseContext>(database.RuntimeConnectionString, tenant, _keys, new TestClock().TimeProvider);
        var course = new CourseData();
        Course.Create(CourseId.New(), "Audited").Snapshot(course);
        await writer.SaveAsync(
            (db, _) =>
            {
                db.Courses.Add(course);
                return Task.CompletedTask;
            },
            _ct).ConfigureAwait(true);
    }

    // A host whose scopes act as a cron execution's: the cron job's system principal, without a tenant. It keeps the security events.
    private Instance<CourseContext> CronHost(YafTestDatabase database) => new(
        database.RuntimeConnectionString,
        _first,
        _keys,
        new TestClock().TimeProvider,
        services => services.AddSingleton<IExecutionContextAccessor>(FakeExecutionContext.ForSystem($"cron:{Name}", _first).WithoutTenant()));

    // Runs one occurrence through the registration, in the unit of work of a scope of its own.
    private async Task<Result> RunCronJobAsync(Instance<CourseContext> host)
    {
        using var scope = host.CreateScope();
        var services = scope.ServiceProvider;
        var cronJob = services.GetServices<CronJobRegistration>().Should().ContainSingle(job => job.Name == Name).Subject;
        return await services.GetRequiredService<IUnitOfWork>()
            .ExecuteAsync(token => cronJob.InvokeAsync(services, new Occurrence(), token), _ct).ConfigureAwait(true);
    }

    private async Task<Guid[]> AnchoredTenantsAsync(YafTestDatabase database) => (Guid[])(await MigratorAsync(
        database, connection => new("SELECT coalesce(array_agg(tenant_id), '{}') FROM yaf_audit_anchor", connection)).ConfigureAwait(true))!;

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

    // A started host of the test model with the settings; with jobs, also AddYafJobs, the test's occurrence store and the control cron job,
    // which is registered after the audit feature's, so a tick comes to it last.
    private Task<IHost> StartAsync(bool jobs, params KeyValuePair<string, string?>[] settings) => HostAsync(new TestClock(s_now), settings, (builder, _) =>
    {
        if (jobs)
        {
            builder.Services.AddSingleton(CronJobRegistration.Create<ControlCronJob>(Control, "0 19 * * * *"));
            builder.AddYafJobs(configure => configure.UseJobs<CourseContext>());
            builder.Services.AddSingleton<ICronOccurrenceStore>(_occurrences);
        }

        return Task.CompletedTask;
    });

    // A started host of the test model on a database of its own, with the clock and the settings, after configure has run.
    private async Task<IHost> HostAsync(
        TestClock clock, KeyValuePair<string, string?>[] settings, Func<HostApplicationBuilder, YafTestDatabase, Task> configure)
    {
        var database = await MigratedDatabase.CreateAsync(postgres, $"verify_job_{Guid.CreateVersion7():N}", _ct).ConfigureAwait(true);
        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings { EnvironmentName = Environments.Development });
        builder.Configuration.AddInMemoryCollection([.. _keys, .. settings, new("ConnectionStrings:courses", database.RuntimeConnectionString)]);
        builder.Services.AddSingleton(clock.TimeProvider);
        builder.Services.AddYafApplication(_ => { });
        builder.AddYafPostgres<CourseContext>("courses");
        await configure(builder, database).ConfigureAwait(true);
        var host = builder.Build();
        await host.StartAsync(_ct).ConfigureAwait(true);
        return host;
    }

    // What the first tick triggered, once it has come to the control cron job.
    private async Task<IReadOnlyCollection<(string Name, DateTimeOffset ScheduledFor)>> TriggeredAsync(IHost host)
    {
        await _occurrences.ControlTriggered.WaitAsync(TimeSpan.FromSeconds(30), _ct).ConfigureAwait(true);
        await host.StopAsync(_ct).ConfigureAwait(true);
        return _occurrences.Triggered;
    }

    private sealed class Occurrence : CronContext
    {
        public override string Name => ChainVerificationJobTests.Name;

        public override DateTimeOffset ScheduledFor => s_now;

        public override ValueTask ForEachTenantAsync(
            IReadOnlyCollection<TenantId> tenants, Func<TenantId, IJobScheduler, CancellationToken, ValueTask> schedule, CancellationToken ct)
            => throw new InvalidOperationException("The verification does not fan out.");
    }

    // A verifier that waits for its duration on the clock; Finished tells whether that wait ended or was cancelled.
    private sealed class WaitingVerifier(TimeProvider time, TimeSpan duration) : IAuditChainVerifier
    {
        private readonly TaskCompletionSource _waiting = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource<bool> _finished = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task Waiting => _waiting.Task;

        public Task<bool> Finished => _finished.Task;

        public async Task<bool> VerifyAsync(CancellationToken ct)
        {
            var wait = Task.Delay(duration, time, ct);
            _waiting.TrySetResult();
            try
            {
                await wait.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                _finished.TrySetResult(false);
                throw;
            }

            _finished.TrySetResult(true);
            return true;
        }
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
