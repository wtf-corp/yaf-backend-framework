using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;
using Persistence.EfCore.PostgreSql.Tests.Fixtures;
using Persistence.EfCore.PostgreSql.Tests.Jobs.Fixtures;
using YAF.Application;
using YAF.Application.Authorization;
using YAF.Application.Context;
using YAF.Application.Jobs;
using YAF.Application.Registration;
using YAF.Core.Ids;
using YAF.Infrastructure.Jobs;
using YAF.Infrastructure.Jobs.Cron;
using YAF.Persistence.EfCore.Jobs;
using YAF.Persistence.EfCore.PostgreSql;
using YAF.Testing;
using YAF.Testing.Integration;

namespace Persistence.EfCore.PostgreSql.Tests.Jobs;

// The cron occurrence store of UseJobs, as the runtime role (07 §3, §5 item 3; plan 0032, "What isolates yaf_jobs"; T47): a triggered
// occurrence and its job row are one transaction whose key picks one winner, a skipped one has no job, and the purge keeps the latest
// occurrence of each job.
[Collection(YafCollections.Global)]
[Trait("Category", "Docker")]
public sealed class CronOccurrenceStoreTests(YafPostgreSqlFixture postgres) : IClassFixture<YafPostgreSqlFixture>
{
    private const string Job = "tests.close-sessions";
    private static readonly DateTimeOffset s_at = new(2025, 12, 31, 23, 45, 0, TimeSpan.Zero);

    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;
    private readonly TestClock _clock = new();
    private YafTestDatabase? _database;

    [Fact]
    public async Task ThreeTriggersOfOneOccurrence_LeaveOneJob()
    {
        StoredJob[] jobs = [NewJob(), NewJob(), NewJob()];
        await DatabaseAsync();

        var won = await Task.WhenAll(jobs.Select(job => ElevatedAsync(scope => scope.Get<ICronOccurrenceStore>()
            .TryTriggerAsync(Job, s_at, job, _ct).AsTask())));

        won.Should().ContainSingle(trigger => trigger);
        var winner = jobs[Array.IndexOf(won, true)];
        (await JobsAsync()).Should().ContainSingle().Which.Should().BeEquivalentTo(new { Id = winner.Id.Value, Tenant = (Guid?)null, Queue = "cron" });
        (await OccurrencesAsync()).Should().ContainSingle()
            .Which.Should().BeEquivalentTo(new { JobName = Job, ScheduledFor = s_at, Status = "triggered", JobId = (Guid?)winner.Id.Value });
    }

    [Fact]
    public async Task Loser_WritesNeitherOccurrenceNorJob()
    {
        var first = NewJob();
        await TriggerAsync(s_at, first);

        var second = await ElevatedAsync(scope => scope.Get<ICronOccurrenceStore>().TryTriggerAsync(Job, s_at, NewJob(), _ct).AsTask());

        second.Should().BeFalse();
        (await JobsAsync()).Select(row => row.Id).Should().Equal(first.Id.Value);
        (await OccurrencesAsync()).Should().ContainSingle().Which.JobId.Should().Be(first.Id.Value);
    }

    [Fact]
    public async Task OccurrenceWhoseJobAnOpenJobAlreadyHolds_IsTriggeredWithoutAJobId()
    {
        var open = NewJob() with { DeduplicationKey = "close" };
        await TriggerAsync(s_at, open);

        var triggered = await ElevatedAsync(scope => scope.Get<ICronOccurrenceStore>()
            .TryTriggerAsync(Job, s_at.AddMinutes(15), NewJob() with { DeduplicationKey = "close" }, _ct).AsTask());

        triggered.Should().BeTrue();
        (await JobsAsync()).Select(row => row.Id).Should().Equal(open.Id.Value);
        (await OccurrencesAsync()).Select(row => (row.ScheduledFor, row.Status, row.JobId)).Should().Equal(
            (s_at, "triggered", open.Id.Value), (s_at.AddMinutes(15), "triggered", null));
    }

    [Fact]
    public async Task Skipped_IsRecordedWithoutAJob()
    {
        await SkipAsync(s_at, s_at.AddMinutes(15));

        (await OccurrencesAsync()).Should().BeEquivalentTo(
        [
            new { ScheduledFor = s_at, Status = "skipped", JobId = (Guid?)null, CreatedAt = _clock.Now },
            new { ScheduledFor = s_at.AddMinutes(15), Status = "skipped", JobId = (Guid?)null, CreatedAt = _clock.Now },
        ]);
        (await JobsAsync()).Should().BeEmpty();
    }

    [Fact]
    public async Task SkippedTwice_IsRecordedOnce()
    {
        var job = NewJob();
        await TriggerAsync(s_at.AddMinutes(30), job);
        await SkipAsync(s_at);

        await SkipAsync(s_at, s_at.AddMinutes(15), s_at.AddMinutes(30));

        (await OccurrencesAsync()).Select(row => (row.ScheduledFor, row.Status, row.JobId)).Should().Equal(
            (s_at, "skipped", null), (s_at.AddMinutes(15), "skipped", null), (s_at.AddMinutes(30), "triggered", job.Id.Value));
    }

    [Fact]
    public async Task SkippedBatchWithOneRowAnotherWriterHolds_RecordsTheOthersAndCountsThem()
    {
        var other = new NpgsqlConnection((await DatabaseAsync()).MigratorConnectionString);
        await using (other.ConfigureAwait(true))
        {
            await other.OpenAsync(_ct);
            var transaction = await other.BeginTransactionAsync(_ct);
            await using (transaction.ConfigureAwait(true))
            {
                var insert = new NpgsqlCommand(
                    "INSERT INTO yaf_cron_occurrences (job_name, scheduled_for, status, created_at) VALUES ($1, $2, 'skipped', $3)", other, transaction)
                {
                    Parameters = { new() { Value = Job }, new() { Value = s_at.AddMinutes(15) }, new() { Value = _clock.Now } },
                };
                await using (insert.ConfigureAwait(true))
                {
                    await insert.ExecuteNonQueryAsync(_ct);
                }

                // The store reads before the other writer commits, and its insert waits for that commit on the key.
                var recording = ElevatedAsync(scope => scope.Get<ICronOccurrenceStore>()
                    .RecordSkippedAsync(Job, [s_at, s_at.AddMinutes(15), s_at.AddMinutes(30)], _ct).AsTask());
                await Eventually.Async(
                    async () => (await WaitingOnATransactionAsync().ConfigureAwait(true)).Should().Be(1L), TimeSpan.FromSeconds(30), _ct);
                await transaction.CommitAsync(_ct);

                (await recording.WaitAsync(TimeSpan.FromSeconds(30), _ct)).Should().Be(2);
            }
        }

        (await OccurrencesAsync()).Select(row => (row.ScheduledFor, row.Status)).Should().Equal(
            (s_at, "skipped"), (s_at.AddMinutes(15), "skipped"), (s_at.AddMinutes(30), "skipped"));
    }

    [Fact]
    public async Task ThousandAndOneSkippedOccurrences_AreAllRecordedInBatchesOfFiveHundred()
    {
        var instants = Enumerable.Range(0, 1001).Select(minute => s_at.AddMinutes(minute)).ToArray();
        var inserts = new InsertsPerTransaction();

        var recorded = await ElevatedAsync(
            scope => scope.Get<ICronOccurrenceStore>().RecordSkippedAsync(Job, instants, _ct).AsTask(),
            services => services.ConfigureDbContext<CourseContext>(options => options.AddInterceptors(inserts)));

        recorded.Should().Be(1001);
        inserts.Counts.Should().Equal(500, 500, 1);
        (await OccurrencesAsync()).Select(row => row.ScheduledFor).Should().Equal(instants);
    }

    [Fact]
    public async Task FailureInTheSecondBatch_LeavesTheFirstRecordedAndTheRestToTheNextCall()
    {
        var instants = Enumerable.Range(0, 1001).Select(minute => s_at.AddMinutes(minute)).ToArray();
        var failing = new InsertsPerTransaction { FailIn = 2 };

        var first = async () => await ElevatedAsync(
            scope => scope.Get<ICronOccurrenceStore>().RecordSkippedAsync(Job, [.. instants.Reverse()], _ct).AsTask(),
            services => services.ConfigureDbContext<CourseContext>(options => options.AddInterceptors(failing))).ConfigureAwait(true);

        await first.Should().ThrowAsync<DbUpdateException>();
        (await OccurrencesAsync()).Select(row => row.ScheduledFor).Should().Equal(instants[..500]);
        var second = await ElevatedAsync(scope => scope.Get<ICronOccurrenceStore>().RecordSkippedAsync(Job, instants, _ct).AsTask());
        second.Should().Be(501);
        (await OccurrencesAsync()).Select(row => row.ScheduledFor).Should().Equal(instants);
    }

    [Fact]
    public async Task Last_IsTheLatestRecordedInstantOfTheJob()
    {
        var before = await ElevatedAsync(scope => scope.Get<ICronOccurrenceStore>().LastAsync(Job, _ct).AsTask());
        await TriggerAsync(s_at, NewJob());
        await SkipAsync(s_at.AddMinutes(15));
        await TriggerAsync(s_at.AddHours(1), NewJob(), "tests.other");

        var last = await ElevatedAsync(scope => scope.Get<ICronOccurrenceStore>().LastAsync(Job, _ct).AsTask());

        before.Should().BeNull();
        last.Should().Be(s_at.AddMinutes(15));
    }

    [Fact]
    public async Task Purge_RemovesOccurrencesBeforeTheInstant()
    {
        await SkipAsync(s_at, s_at.AddMinutes(15));
        await TriggerAsync(s_at.AddMinutes(30), NewJob());
        _clock.Advance(TimeSpan.FromHours(1));
        await SkipAsync(s_at.AddMinutes(45));
        await TriggerAsync(s_at.AddMinutes(60), NewJob());

        var purged = await PurgeAsync(_clock.Now.AddMinutes(-30));

        purged.Should().Be(3);
        (await OccurrencesAsync()).Select(row => row.ScheduledFor).Should().Equal(s_at.AddMinutes(45), s_at.AddMinutes(60));
    }

    [Fact]
    public async Task Purge_KeepsTheLatestOccurrenceOfEachJobWhateverItsAge()
    {
        await TriggerAsync(s_at, NewJob());
        await TriggerAsync(s_at.AddDays(7), NewJob());
        await TriggerAsync(s_at, NewJob(), "tests.other");
        _clock.Advance(TimeSpan.FromDays(90));

        var purged = await PurgeAsync(_clock.Now);

        purged.Should().Be(1);
        (await OccurrencesAsync()).Select(row => (row.JobName, row.ScheduledFor)).Should().Equal((Job, s_at.AddDays(7)), ("tests.other", s_at));
    }

    [Fact]
    public async Task Purge_KeepsALatestOccurrenceThatWasSkipped()
    {
        await TriggerAsync(s_at, NewJob());
        await SkipAsync(s_at.AddMinutes(15));
        _clock.Advance(TimeSpan.FromDays(90));

        var purged = await PurgeAsync(_clock.Now);

        purged.Should().Be(1);
        (await OccurrencesAsync()).Should().ContainSingle().Which.Should().BeEquivalentTo(new { ScheduledFor = s_at.AddMinutes(15), Status = "skipped" });
    }

    [Fact]
    public async Task Trigger_WithoutElevation_Fails()
    {
        using var scope = await OpenAsync(FakeExecutionContext.ForUser(UserId.New(), TenantId.New()));
        var store = scope.Get<ICronOccurrenceStore>();

        var trigger = async () => await store.TryTriggerAsync(Job, s_at, NewJob(), _ct).ConfigureAwait(true);

        await trigger.Should().ThrowAsync<InvalidOperationException>();
        (await OccurrencesAsync()).Should().BeEmpty();
        (await JobsAsync()).Should().BeEmpty();
    }

    [Fact]
    public async Task WithoutThePolicy_TriggerWithoutElevationStillFails()
    {
        var connection = new NpgsqlConnection((await DatabaseAsync()).MigratorConnectionString);
        await using (connection.ConfigureAwait(true))
        {
            await connection.OpenAsync(_ct);
            var drop = new NpgsqlCommand("DROP POLICY yaf_tenant ON yaf_jobs; ALTER TABLE yaf_jobs DISABLE ROW LEVEL SECURITY", connection);
            await using (drop.ConfigureAwait(true))
            {
                await drop.ExecuteNonQueryAsync(_ct);
            }
        }

        using var scope = await OpenAsync(FakeExecutionContext.ForUser(UserId.New(), TenantId.New()));
        var store = scope.Get<ICronOccurrenceStore>();

        var trigger = async () => await store.TryTriggerAsync(Job, s_at, NewJob(), _ct).ConfigureAwait(true);

        await trigger.Should().ThrowAsync<InvalidOperationException>();
        (await OccurrencesAsync()).Should().BeEmpty();
        (await JobsAsync()).Should().BeEmpty();
    }

    private StoredJob NewJob() => new(JobId.New(), null, Job, "cron", "{}", CorrelationId.New(), 1, _clock.Now);

    private async Task TriggerAsync(DateTimeOffset scheduledFor, StoredJob job, string name = Job)
        => (await ElevatedAsync(scope => scope.Get<ICronOccurrenceStore>().TryTriggerAsync(name, scheduledFor, job, _ct).AsTask())
            .ConfigureAwait(true)).Should().BeTrue();

    private async Task SkipAsync(params DateTimeOffset[] scheduledFor)
        => await ElevatedAsync(async scope =>
        {
            await scope.Get<ICronOccurrenceStore>().RecordSkippedAsync(Job, scheduledFor, _ct).ConfigureAwait(true);
            return true;
        }).ConfigureAwait(true);

    // The number of locks on a transaction id that a session of the test's database waits for. Read on a connection of its own: a transaction
    // reads pg_stat_activity once and keeps what it read.
    private async Task<long> WaitingOnATransactionAsync()
    {
        var connection = new NpgsqlConnection((await DatabaseAsync().ConfigureAwait(true)).MigratorConnectionString);
        await using var _ = connection.ConfigureAwait(true);
        await connection.OpenAsync(_ct).ConfigureAwait(true);
        var count = new NpgsqlCommand(
            """
            SELECT count(*) FROM pg_locks JOIN pg_stat_activity USING (pid)
            WHERE NOT granted AND locktype = 'transactionid' AND datname = current_database()
            """,
            connection);
        await using (count.ConfigureAwait(true))
        {
            return (long)(await count.ExecuteScalarAsync(_ct).ConfigureAwait(true))!;
        }
    }

    private Task<int> PurgeAsync(DateTimeOffset before)
        => ElevatedAsync(scope => scope.Get<ICronOccurrenceStore>().PurgeAsync(before, _ct).AsTask());

    private Task<List<CronOccurrenceRow>> OccurrencesAsync()
        => ElevatedAsync(scope => scope.Context.Set<CronOccurrenceRow>().AsNoTracking()
            .OrderBy(row => row.JobName).ThenBy(row => row.ScheduledFor).ToListAsync(_ct));

    // Every row of yaf_jobs, of every tenant and of none.
    private Task<List<JobRow>> JobsAsync()
        => ElevatedAsync(scope => scope.Context.Set<JobRow>().AsNoTracking().OrderBy(row => row.Id).ToListAsync(_ct));

    // Runs the work in a scope of a system principal without a tenant under an elevation, as the cron trigger does.
    private async Task<T> ElevatedAsync<T>(Func<Scope, Task<T>> work, Action<IServiceCollection>? configure = null)
    {
        using var scope = await OpenAsync(FakeExecutionContext.ForSystem("cron-trigger", TenantId.New()).WithoutTenant(), configure)
            .ConfigureAwait(true);
        var elevation = await scope.Get<ITenantElevation>().CrossTenantAsync("cron-trigger", _ct).ConfigureAwait(true);
        await using (elevation.ConfigureAwait(true))
        {
            return await work(scope).ConfigureAwait(true);
        }
    }

    private async Task<YafTestDatabase> DatabaseAsync()
        => _database ??= await MigratedDatabase.CreateAsync(postgres, $"cron_{Guid.CreateVersion7():N}", _ct).ConfigureAwait(true);

    // A scope of a host with the course context, AddYafJobs and UseJobs, on the test's database, which the first call creates.
    private async Task<Scope> OpenAsync(FakeExecutionContext context, Action<IServiceCollection>? configure = null)
    {
        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings { EnvironmentName = Environments.Development });
        builder.Configuration.AddInMemoryCollection(
            [KeyValuePair.Create<string, string?>("ConnectionStrings:courses", (await DatabaseAsync().ConfigureAwait(true)).RuntimeConnectionString)]);
        builder.Services.AddSingleton<IExecutionContextAccessor>(context);
        builder.Services.AddSingleton(_clock.TimeProvider);
        builder.Services.AddYafApplication(_ => { });
        builder.Services.AddSingleton(JobHandlerRegistration.Create<CourseReminder, CourseReminderHandler>());
        TestKeys.AddTo(builder);
        builder.AddYafPostgres<CourseContext>("courses");
        builder.AddYafJobs(jobs => jobs.UseJobs<CourseContext>());
        configure?.Invoke(builder.Services);
        return new Scope(builder.Services.BuildServiceProvider());
    }

    // Counts the inserts into yaf_cron_occurrences of each transaction that has any, in the order the transactions start, and fails the
    // inserts of the transaction numbered FailIn.
    private sealed class InsertsPerTransaction : DbCommandInterceptor, IDbTransactionInterceptor
    {
        private const string Insert = "INSERT INTO yaf_cron_occurrences";
        private readonly List<int> _started = [];

        public int? FailIn { get; init; }

        public IEnumerable<int> Counts => _started.Where(count => count > 0);

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            var inserts = command.CommandText.Split(Insert).Length - 1;
            if (inserts > 0 && command.Transaction is not null)
            {
                if (_started.Count == FailIn)
                {
                    throw new InvalidOperationException($"The test fails the inserts of transaction {FailIn}.");
                }

                _started[^1] += inserts;
            }

            return ValueTask.FromResult(result);
        }

        public DbTransaction TransactionStarted(DbConnection connection, TransactionEndEventData eventData, DbTransaction result)
        {
            _started.Add(0);
            return result;
        }

        public ValueTask<DbTransaction> TransactionStartedAsync(
            DbConnection connection, TransactionEndEventData eventData, DbTransaction result, CancellationToken cancellationToken = default)
        {
            _started.Add(0);
            return ValueTask.FromResult(result);
        }
    }

    private sealed class Scope : IDisposable
    {
        private readonly ServiceProvider _services;
        private readonly IServiceScope _scope;

        public Scope(ServiceProvider services)
        {
            _services = services;
            _scope = _services.CreateScope();
            Context = Get<CourseContext>();
        }

        public CourseContext Context { get; }

        public T Get<T>()
            where T : notnull
            => _scope.ServiceProvider.GetRequiredService<T>();

        public void Dispose()
        {
            _scope.Dispose();
            _services.Dispose();
        }
    }
}
