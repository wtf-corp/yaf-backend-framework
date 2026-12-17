using YAF.Application.Context;
using YAF.Core.Ids;
using YAF.Infrastructure.Jobs;

namespace Infrastructure.Tests.Jobs;

// 07 §1, §1.1; plan 0032, T18, "Claims". A stored job keeps its context columns and its claim, a claim names holder, queue, batch and
// duration, the backlog's lag is the oldest due row's wait, and the local signal wakes the runner of every queue.
public sealed class JobStorePortTests
{
    private const string Payload = """{"sessionId":"0193c1a2-7d4e-7000-8000-000000000001"}""";
    private const string TraceParent = "00-4bf92f3577b34da6a3ce929d0e0e4736-00f067aa0ba902b7-01";
    private static readonly DateTimeOffset s_now = new(2026, 12, 15, 10, 15, 30, TimeSpan.Zero);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public void StoredJob_KeepsItsContextColumns()
    {
        var id = JobId.New();
        var tenant = TenantId.New();
        var correlation = CorrelationId.New();
        var initiator = new PrincipalRef(PrincipalKind.User, UserId.New());

        var job = new StoredJob(id, tenant, "catalog.close-session", "default", Payload, correlation, MaxAttempts: 10, s_now)
        {
            Initiator = initiator,
            TraceParent = TraceParent,
            DeduplicationKey = "session-1",
            Timeout = TimeSpan.FromMinutes(2),
            NotBefore = s_now.AddMinutes(5),
        };

        job.Id.Should().Be(id);
        job.Tenant.Should().Be(tenant);
        job.Name.Should().Be("catalog.close-session");
        job.Queue.Should().Be("default");
        job.Payload.Should().Be(Payload);
        job.CorrelationId.Should().Be(correlation);
        job.Initiator.Should().Be(initiator);
        job.TraceParent.Should().Be(TraceParent);
        job.DeduplicationKey.Should().Be("session-1");
        job.Timeout.Should().Be(TimeSpan.FromMinutes(2));
        job.MaxAttempts.Should().Be(10);
        job.CreatedAt.Should().Be(s_now);
        job.NotBefore.Should().Be(s_now.AddMinutes(5));
    }

    [Fact]
    public void StoredJob_CarriesItsAttemptsAndItsClaimNumber()
    {
        var job = new StoredJob(JobId.New(), TenantId.New(), "catalog.close-session", "default", Payload, CorrelationId.New(), 10, s_now)
        {
            Attempts = 2,
            ClaimedBy = "job-runner:default:host-1",
            ClaimNumber = 5,
        };

        job.Attempts.Should().Be(2);
        job.ClaimedBy.Should().Be("job-runner:default:host-1");
        job.ClaimNumber.Should().Be(5);
        job.NotBefore.Should().Be(s_now, "a job scheduled without a delay is due when created");
    }

    [Theory]
    [InlineData("", "default", "{}", 10)]
    [InlineData("catalog.close-session", "", "{}", 10)]
    [InlineData("catalog.close-session", "default", "", 10)]
    [InlineData("catalog.close-session", "default", "{}", 0)]
    public void StoredJob_RequiresANameAQueueAPayloadAndAnAttempt(string name, string queue, string payload, int maxAttempts)
    {
        var create = () => new StoredJob(JobId.New(), null, name, queue, payload, CorrelationId.New(), maxAttempts, s_now);

        create.Should().Throw<ArgumentException>();
    }

    [Theory]
    [InlineData("", "default", 20, 30)]
    [InlineData("job-runner:default:host-1", "", 20, 30)]
    [InlineData("job-runner:default:host-1", "default", 0, 30)]
    [InlineData("job-runner:default:host-1", "default", 20, 0)]
    public void JobClaim_RequiresAHolderAQueueABatchAndADuration(string holder, string queue, int batchSize, int durationSeconds)
    {
        var create = () => new JobClaim(holder, queue, batchSize, TimeSpan.FromSeconds(durationSeconds));

        create.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void JobBacklog_Lag_IsZeroWithoutAPendingRow()
    {
        var backlog = new JobBacklog(Pending: 0, Parked: 2, OldestDueAt: null);

        backlog.Lag(s_now).Should().Be(TimeSpan.Zero);
    }

    [Fact]
    public void JobBacklog_Lag_IsHowLongTheOldestDueRowHasWaited()
    {
        var backlog = new JobBacklog(Pending: 3, Parked: 1, OldestDueAt: s_now.AddSeconds(-42));

        backlog.Lag(s_now).Should().Be(TimeSpan.FromSeconds(42));
    }

    [Fact]
    public async Task Signal_WakesOneWaiter()
    {
        var signal = new JobSignal();
        var first = signal.WaitAsync("default", Ct);

        signal.Notify();
        await first.WaitAsync(TimeSpan.FromSeconds(10), Ct);
        signal.Notify();
        signal.Notify();
        await signal.WaitAsync("default", Ct).WaitAsync(TimeSpan.FromSeconds(10), Ct);
        var third = signal.WaitAsync("default", Ct);

        third.IsCompleted.Should().BeFalse("two signals while the runner worked cost it one more claim, not two");
    }

    [Fact]
    public async Task Signal_WakesTheWaiterOfEveryQueue()
    {
        // A waiting runner is woken by a work item on the thread pool, which a busy pool can hold past any bound (#1854); so the test checks
        // the signal each queue keeps pending. A wait cancelled at once makes its queue known, as a runner's first wait does.
        var signal = new JobSignal();
        var known = new CancellationToken(canceled: true);
        signal.WaitAsync("default", known).IsCanceled.Should().BeTrue();
        signal.WaitAsync("cron", known).IsCanceled.Should().BeTrue();

        signal.Notify();
        var queued = signal.WaitAsync("default", Ct);
        var cron = signal.WaitAsync("cron", Ct);

        new[] { queued, cron }.Should().OnlyContain(wait => wait.IsCompletedSuccessfully, "one Notify leaves a signal pending for every queue");
        await Task.WhenAll(queued, cron).WaitAsync(TimeSpan.FromSeconds(10), Ct);
    }
}
