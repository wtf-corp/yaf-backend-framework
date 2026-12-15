using YAF.Application.Jobs;
using YAF.Infrastructure.Jobs;

namespace Infrastructure.Tests.Jobs.Fixtures;

// The job store of the engines' tests (07 §1, §1.1; plan 0032, "Claims" and "Deduplication"), as the persistence package's store behaves: an
// open row holds its deduplication key, a claim takes due pending rows and expired running ones by not_before and id, and every settling call
// changes a row only while it is running under the same holder and claim number. There is no unit of work: a row is kept when it is added.
internal sealed class InMemoryJobStore(TimeProvider time) : IJobStore
{
    private readonly Lock _gate = new();
    private readonly List<Row> _rows = [];

    public IReadOnlyList<Row> Rows
    {
        get
        {
            lock (_gate)
            {
                return [.. _rows.Select(row => row with { })];
            }
        }
    }

    public bool TryAdd(StoredJob job)
    {
        ArgumentNullException.ThrowIfNull(job);
        lock (_gate)
        {
            if (job.DeduplicationKey is { } key && _rows.Any(row => row.IsOpen && row.Job.Tenant == job.Tenant && row.Job.Name == job.Name
                && row.Job.DeduplicationKey == key))
            {
                return false;
            }

            _rows.Add(new Row(job, JobStatus.Pending));
            return true;
        }
    }

    public ValueTask<IReadOnlyList<StoredJob>> ClaimAsync(JobClaim claim, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(claim);
        var now = time.GetUtcNow();
        lock (_gate)
        {
            var claimed = _rows
                .Where(row => row.Job.Queue == claim.Queue && (row.Status == JobStatus.Pending && row.Job.NotBefore <= now
                    || row.Status == JobStatus.Running && row.ClaimedUntil < now))
                .OrderBy(row => row.Job.NotBefore).ThenBy(row => row.Job.Id.Value).Take(claim.BatchSize).ToList();
            foreach (var row in claimed)
            {
                row.Job = row.Job with
                {
                    ClaimedBy = claim.Holder,
                    ClaimNumber = row.Job.ClaimNumber + 1,
                    Attempts = row.Job.Attempts + (row.Status == JobStatus.Running ? 1 : 0),
                };
                (row.Status, row.ClaimedUntil) = (JobStatus.Running, now + claim.Duration);
            }

            return ValueTask.FromResult<IReadOnlyList<StoredJob>>([.. claimed.Select(row => row.Job)]);
        }
    }

    public bool Complete(StoredJob job) => Settle(job, row => (row.Status, row.CompletedAt) = (JobStatus.Succeeded, time.GetUtcNow()));

    public ValueTask<bool> CompleteAsync(StoredJob job, CancellationToken ct) => ValueTask.FromResult(Complete(job));

    public ValueTask<bool> RecordFailureAsync(StoredJob job, JobStatus status, int attempts, DateTimeOffset notBefore, string lastError,
                                              CancellationToken ct)
    {
        if (status is not (JobStatus.Pending or JobStatus.Parked or JobStatus.Failed))
        {
            throw new ArgumentOutOfRangeException(nameof(status));
        }

        return ValueTask.FromResult(Settle(job, row =>
        {
            row.Job = Unclaimed(row.Job) with { Attempts = attempts, NotBefore = notBefore };
            (row.Status, row.LastError) = (status, lastError);
            row.CompletedAt = status == JobStatus.Pending ? null : time.GetUtcNow();
        }));
    }

    public ValueTask<bool> RescheduleAsync(StoredJob job, DateTimeOffset notBefore, CancellationToken ct) =>
        ValueTask.FromResult(Settle(job, row => (row.Job, row.Status) = (Unclaimed(row.Job) with { NotBefore = notBefore }, JobStatus.Pending)));

    public ValueTask ExtendClaimsAsync(IReadOnlyCollection<StoredJob> jobs, TimeSpan duration, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(jobs);
        foreach (var job in jobs)
        {
            Settle(job, row => row.ClaimedUntil = time.GetUtcNow() + duration);
        }

        return ValueTask.CompletedTask;
    }

    public ValueTask ReleaseClaimsAsync(IReadOnlyCollection<StoredJob> jobs, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(jobs);
        foreach (var job in jobs)
        {
            Settle(job, row => (row.Job, row.Status) = (Unclaimed(row.Job), JobStatus.Pending));
        }

        return ValueTask.CompletedTask;
    }

    public ValueTask<JobBacklog> MeasureAsync(string queue, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        lock (_gate)
        {
            var pending = _rows.Where(row => row.Job.Queue == queue && row.Status == JobStatus.Pending).ToList();
            var due = pending.Where(row => row.Job.NotBefore <= now).Select(row => (DateTimeOffset?)row.Job.NotBefore).Min();
            return ValueTask.FromResult(new JobBacklog(pending.Count, _rows.Count(row => row.Job.Queue == queue && row.Status == JobStatus.Parked), due));
        }
    }

    public ValueTask<int> PurgeAsync(DateTimeOffset before, CancellationToken ct)
    {
        lock (_gate)
        {
            return ValueTask.FromResult(_rows.RemoveAll(row => row.Status is JobStatus.Succeeded or JobStatus.Failed && row.CompletedAt < before));
        }
    }

    private static StoredJob Unclaimed(StoredJob job) => job with { ClaimedBy = null };

    // Changes the row only while it is running under the job's holder and claim number.
    private bool Settle(StoredJob job, Action<Row> change)
    {
        ArgumentNullException.ThrowIfNull(job);
        lock (_gate)
        {
            var row = _rows.Find(row => row.Job.Id == job.Id && row.Status == JobStatus.Running && row.Job.ClaimedBy == job.ClaimedBy
                && row.Job.ClaimNumber == job.ClaimNumber);
            if (row is not null)
            {
                change(row);
            }

            return row is not null;
        }
    }

    // One row of yaf_jobs: the job with its claim, and the columns the store keeps beside it.
    internal sealed record Row(StoredJob Job, JobStatus Status)
    {
        public StoredJob Job { get; set; } = Job;

        public JobStatus Status { get; set; } = Status;

        public bool IsOpen => Status is JobStatus.Pending or JobStatus.Running;

        public DateTimeOffset? ClaimedUntil { get; set; }

        public DateTimeOffset? CompletedAt { get; set; }

        public string? LastError { get; set; }
    }
}
