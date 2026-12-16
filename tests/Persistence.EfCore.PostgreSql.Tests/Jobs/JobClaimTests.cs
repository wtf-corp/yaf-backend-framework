using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;
using Persistence.EfCore.PostgreSql.Tests.Fixtures;
using Persistence.EfCore.PostgreSql.Tests.Jobs.Fixtures;
using Persistence.EfCore.PostgreSql.Tests.UnitOfWork;
using YAF.Application;
using YAF.Application.Authorization;
using YAF.Application.Context;
using YAF.Application.Jobs;
using YAF.Application.Registration;
using YAF.Application.UnitOfWork;
using YAF.Core.Ids;
using YAF.Core.Results;
using YAF.Infrastructure.Jobs;
using YAF.Persistence.EfCore.Jobs;
using YAF.Persistence.EfCore.PostgreSql;
using YAF.Testing;
using YAF.Testing.Integration;

namespace Persistence.EfCore.PostgreSql.Tests.Jobs;

// The claim of the store of UseJobs, as the runtime role (07 §1.1, §5 item 2; 05 §4; research §3; T42): due pending rows and running rows
// whose claim expired, of one queue, under FOR UPDATE SKIP LOCKED, inside the runner's elevation.
[Collection(YafCollections.Global)]
[Trait("Category", "Docker")]
public sealed class JobClaimTests(YafPostgreSqlFixture postgres) : IClassFixture<YafPostgreSqlFixture>
{
    private const string Holder = "job-runner:default:a";
    private const string Other = "job-runner:default:b";
    private static readonly TimeSpan s_duration = TimeSpan.FromMinutes(1);

    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;
    private readonly TenantId _tenant = TenantId.New();
    private readonly TestClock _clock = new();
    private YafTestDatabase? _database;

    [Fact]
    public async Task TwoClaims_AtOnce_NeverReturnTheSameRow()
    {
        await AddAsync([.. Enumerable.Range(0, 40).Select(_ => NewJob())]);

        var claims = await Task.WhenAll(Enumerable.Range(1, 4).Select(runner => ClaimAsync($"job-runner:default:{runner}", 10)));

        claims.SelectMany(jobs => jobs).Select(job => job.Id).Should().OnlyHaveUniqueItems().And.HaveCount(40);
        (await RowsAsync()).Should().OnlyContain(row => row.Status == "running" && row.ClaimNumber == 1);
    }

    [Fact]
    public async Task Claim_TakesOnlyDuePendingRowsOfItsQueue()
    {
        var held = NewJob();
        var done = NewJob();
        await AddAsync(held, done);
        var claimed = await ClaimAsync(Other);
        await ElevatedAsync(scope => scope.Get<IJobStore>().CompleteAsync(claimed.Single(job => job.Id == done.Id), _ct).AsTask());
        var due = NewJob();
        await AddAsync(due, NewJob() with { NotBefore = _clock.Now.AddSeconds(1) }, NewJob("maintenance"));

        var jobs = await ClaimAsync();

        jobs.Select(job => job.Id).Should().Equal(due.Id);
    }

    [Fact]
    public async Task ExpiredClaim_IsTakenAgainAndCountsAnAttempt()
    {
        var job = NewJob();
        await AddAsync(job);
        await ClaimAsync();

        var whileHeld = await ClaimAsync(Other);
        _clock.Advance(s_duration + TimeSpan.FromSeconds(1));
        var afterExpiry = await ClaimAsync(Other);

        whileHeld.Should().BeEmpty();
        afterExpiry.Should().ContainSingle().Which.Should().BeEquivalentTo(new { job.Id, ClaimedBy = Other, Attempts = 1, ClaimNumber = 2 });
        (await RowAsync(job)).Should().BeEquivalentTo(new { Status = "running", ClaimedBy = Other, Attempts = 1, ClaimNumber = 2 });
    }

    [Fact]
    public async Task ExpiredClaimTakenBackByItsOwnHolder_HasAnotherAttemptAndClaimNumber()
    {
        await AddAsync(NewJob());
        var first = (await ClaimAsync()).Single();
        _clock.Advance(s_duration + TimeSpan.FromSeconds(1));

        var second = (await ClaimAsync()).Single();

        second.Should().BeEquivalentTo(new { first.Id, ClaimedBy = Holder, Attempts = first.Attempts + 1, ClaimNumber = first.ClaimNumber + 1 });
    }

    [Fact]
    public async Task EveryClaim_HasANewClaimNumber()
    {
        var job = NewJob();
        await AddAsync(job);
        List<int> numbers = [];

        var claimed = (await ClaimAsync()).Single();
        numbers.Add(claimed.ClaimNumber);
        await ElevatedAsync(scope => scope.Get<IJobStore>().RecordFailureAsync(claimed, JobStatus.Pending, 1, _clock.Now, "x", _ct).AsTask());
        claimed = (await ClaimAsync()).Single();
        numbers.Add(claimed.ClaimNumber);
        await ReleaseAsync(claimed);
        claimed = (await ClaimAsync()).Single();
        numbers.Add(claimed.ClaimNumber);

        numbers.Should().Equal(1, 2, 3);
        (await RowAsync(job)).ClaimNumber.Should().Be(3);
    }

    [Fact]
    public async Task RescheduledRow_IsClaimedWithANewClaimNumberAndTheSameAttempts()
    {
        await AddAsync(NewJob());
        var claimed = (await ClaimAsync()).Single();
        await ElevatedAsync(scope => scope.Get<IJobStore>().RecordFailureAsync(claimed, JobStatus.Pending, 1, _clock.Now, "x", _ct).AsTask());
        claimed = (await ClaimAsync()).Single();
        await ElevatedAsync(scope => scope.Get<IJobStore>().RescheduleAsync(claimed, _clock.Now, _ct).AsTask());

        var again = (await ClaimAsync()).Single();

        again.Should().BeEquivalentTo(new { Attempts = 1, ClaimNumber = 3 });
    }

    [Fact]
    public async Task ReleasedClaim_KeepsItsAttempts()
    {
        await AddAsync(NewJob());
        await ClaimAsync();
        _clock.Advance(s_duration + TimeSpan.FromSeconds(1));
        var taken = (await ClaimAsync(Other)).Single();
        await ReleaseAsync(taken);

        var again = (await ClaimAsync()).Single();

        taken.Attempts.Should().Be(1);
        again.Should().BeEquivalentTo(new { Attempts = 1, ClaimNumber = 3, ClaimedBy = Holder });
    }

    [Fact]
    public async Task Claim_SetsRunningAndTheHolder()
    {
        var job = NewJob() with
        {
            Initiator = new PrincipalRef(PrincipalKind.User, UserId.New()),
            TraceParent = "00-0af7651916cd43dd8448eb211c80319c-b7ad6b7169203331-01",
            DeduplicationKey = "course-1",
            Timeout = TimeSpan.FromSeconds(30),
            NotBefore = _clock.Now.AddMinutes(-1),
        };
        await AddAsync(job);

        var claimed = await ClaimAsync();

        claimed.Should().ContainSingle().Which.Should().Be(job with { ClaimedBy = Holder, ClaimNumber = 1 });
        (await RowAsync(job)).Should().BeEquivalentTo(new
        {
            Status = "running", ClaimedBy = Holder, ClaimedUntil = (DateTimeOffset?)(_clock.Now + s_duration), ClaimNumber = 1, Attempts = 0,
        });
    }

    [Fact]
    public async Task Claim_ReadsRowsOfEveryTenantAndOfNoneInsideTheElevation()
    {
        StoredJob[] jobs = [NewJob(), NewJob(TenantId.New()), NewJob(tenant: null)];
        await AddAsync(jobs);

        var claimed = await ClaimAsync();

        claimed.Select(job => job.Id).Should().BeEquivalentTo(jobs.Select(job => job.Id));
    }

    [Fact]
    public async Task Claim_WithoutElevation_ReadsNone()
    {
        await AddAsync(NewJob(), NewJob(tenant: null));
        var claim = new JobClaim(Holder, "default", 10, s_duration);

        IReadOnlyList<StoredJob> byTheTenant;
        using (var scope = await OpenAsync(FakeExecutionContext.ForUser(UserId.New(), _tenant)))
        {
            byTheTenant = await scope.Get<IJobStore>().ClaimAsync(claim, _ct);
        }

        IReadOnlyList<JobRow> byTheRunner;
        using (var scope = await OpenAsync(Runner()))
        {
            byTheRunner = await scope.Get<IJobStatements>().ClaimAsync(claim, _clock.Now, _ct);
        }

        byTheTenant.Should().BeEmpty();
        byTheRunner.Should().BeEmpty();
        (await RowsAsync()).Should().OnlyContain(row => row.Status == "pending" && row.ClaimNumber == 0);
    }

    [Fact]
    public async Task Claim_IsInOrderOfNotBeforeThenId()
    {
        var ids = Enumerable.Range(0, 3).Select(_ => JobId.New()).OrderBy(id => id.Value).ToArray();
        await AddAsync(
            NewJob() with { Id = ids[0], NotBefore = _clock.Now.AddMinutes(-1) },
            NewJob() with { Id = ids[1], NotBefore = _clock.Now.AddMinutes(-3) },
            NewJob() with { Id = ids[2], NotBefore = _clock.Now.AddMinutes(-3) });

        var first = await ClaimAsync(batchSize: 2);
        var rest = await ClaimAsync();

        first.Select(job => job.Id).Should().Equal(ids[1], ids[2]);
        rest.Select(job => job.Id).Should().Equal(ids[0]);
    }

    // Each half of the candidates' search goes through its own partial index (plan 0032, "Claims"). The table is tiny, so sequential scans are
    // switched off in the claim's transaction before its statement is explained; a search no index serves would still scan the table.
    [Fact]
    public async Task Claim_UsesBothPartialIndexes()
    {
        await AddAsync(NewJob(), NewJob());
        await ClaimAsync(batchSize: 1);
        var explain = new ExplainClaim();

        using (var scope = await OpenAsync(Runner(), services => services.ConfigureDbContext<CourseContext>(options => options.AddInterceptors(explain))))
        {
            var elevation = await scope.Get<ITenantElevation>().CrossTenantAsync("job claim tests", _ct);
            await using (elevation.ConfigureAwait(true))
            {
                await scope.Get<IJobStore>().ClaimAsync(new JobClaim(Holder, "default", 10, s_duration), _ct);
            }
        }

        explain.Plan.Should().Contain(line => line.Contains("ix_yaf_jobs_claim", StringComparison.Ordinal))
            .And.Contain(line => line.Contains("ix_yaf_jobs_expired_claim", StringComparison.Ordinal))
            .And.NotContain(line => line.Contains("Seq Scan", StringComparison.Ordinal));
    }

    private StoredJob NewJob(string queue = "default") => NewJob(_tenant, queue);

    private StoredJob NewJob(TenantId? tenant, string queue = "default")
        => new(JobId.New(), tenant, "tests.course-reminder", queue, "{}", CorrelationId.New(), 3, _clock.Now);

    // Writes the rows with the store, in one unit of work of an elevated scope, which may write a row of any tenant and of none.
    private async Task AddAsync(params StoredJob[] jobs)
        => (await ElevatedAsync(scope => scope.Get<IUnitOfWork>().ExecuteAsync(
            _ =>
            {
                jobs.Should().OnlyContain(job => scope.Get<IJobStore>().TryAdd(job));
                return ValueTask.FromResult(Result.Success());
            },
            _ct).AsTask()).ConfigureAwait(true)).ShouldSucceed();

    // Claims as a runner does: inside its elevation.
    private Task<IReadOnlyList<StoredJob>> ClaimAsync(string holder = Holder, int batchSize = 10, string queue = "default")
        => ElevatedAsync(scope => scope.Get<IJobStore>().ClaimAsync(new JobClaim(holder, queue, batchSize, s_duration), _ct).AsTask());

    private Task<bool> ReleaseAsync(StoredJob job) => ElevatedAsync(async scope =>
    {
        await scope.Get<IJobStore>().ReleaseClaimsAsync([job], _ct).ConfigureAwait(true);
        return true;
    });

    private async Task<JobRow> RowAsync(StoredJob job) => (await RowsAsync().ConfigureAwait(true)).Single(row => row.Id == job.Id.Value);

    // Every row of the table, of every tenant and of none.
    private Task<List<JobRow>> RowsAsync()
        => ElevatedAsync(scope => scope.Context.Set<JobRow>().AsNoTracking().OrderBy(row => row.Id).ToListAsync(_ct));

    // Runs the work in a scope of a system principal without a tenant under an elevation, as the runner does.
    private async Task<T> ElevatedAsync<T>(Func<Scope, Task<T>> work)
    {
        using var scope = await OpenAsync(Runner()).ConfigureAwait(true);
        var elevation = await scope.Get<ITenantElevation>().CrossTenantAsync("job claim tests", _ct).ConfigureAwait(true);
        await using (elevation.ConfigureAwait(true))
        {
            return await work(scope).ConfigureAwait(true);
        }
    }

    private static FakeExecutionContext Runner() => FakeExecutionContext.ForSystem("job-runner", TenantId.New()).WithoutTenant();

    private async Task<YafTestDatabase> DatabaseAsync()
        => _database ??= await MigratedDatabase.CreateAsync(postgres, $"jobs_{Guid.CreateVersion7():N}", _ct).ConfigureAwait(true);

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

    // Explains the claim's statement with its own parameters, on its connection and in its transaction, before it runs.
    private sealed class ExplainClaim : DbCommandInterceptor
    {
        public List<string> Plan { get; } = [];

        public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            var text = command.CommandText;
            if (text.Contains("SKIP LOCKED", StringComparison.Ordinal))
            {
                var explain = new NpgsqlBatchCommand("EXPLAIN (COSTS OFF) " + text[text.IndexOf("UPDATE ", StringComparison.Ordinal)..]);
                foreach (NpgsqlParameter parameter in command.Parameters)
                {
                    explain.Parameters.Add(parameter.Clone());
                }

                var batch = new NpgsqlBatch((NpgsqlConnection)command.Connection!, (NpgsqlTransaction?)command.Transaction)
                {
                    BatchCommands = { new NpgsqlBatchCommand("SET LOCAL enable_seqscan = off"), explain },
                };
                await using (batch.ConfigureAwait(true))
                {
                    var reader = await batch.ExecuteReaderAsync(cancellationToken).ConfigureAwait(true);
                    await using (reader.ConfigureAwait(true))
                    {
                        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(true))
                        {
                            Plan.Add(reader.GetString(0));
                        }
                    }
                }
            }

            return result;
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
