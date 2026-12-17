using YAF.Core.Ids;
using YAF.Infrastructure.Jobs;
using YAF.Infrastructure.Jobs.Cron;

namespace Infrastructure.Tests.Jobs.Fixtures;

// The occurrence store of the cron trigger's tests (07 §3; plan 0032, "Cron"), as the persistence package's store behaves: the occurrence's key
// picks one winner, a triggered occurrence is kept with its job row, a skipped one already recorded stays as it is, and the purge keeps the
// latest occurrence of each job whatever its age. Several hosts may share one instance; UntilAsync completes once a condition holds.
internal sealed class InMemoryCronOccurrenceStore(TimeProvider time) : ICronOccurrenceStore
{
    private readonly Lock _gate = new();
    private readonly List<CronOccurrence> _occurrences = [];
    private readonly List<StoredJob> _jobs = [];
    private readonly List<(Func<InMemoryCronOccurrenceStore, bool> Condition, TaskCompletionSource Reached)> _waiters = [];
    private int _reads;
    private string? _failing;

    public IReadOnlyList<CronOccurrence> Occurrences => Read<IReadOnlyList<CronOccurrence>>(() => [.. _occurrences]);

    public IReadOnlyList<StoredJob> Jobs => Read<IReadOnlyList<StoredJob>>(() => [.. _jobs]);

    // How often the latest occurrence of a job was read: once per enabled job on each tick.
    public int Reads => Read(() => _reads);

    // Makes every read of the job's latest occurrence throw, as a store that keeps failing for one job would.
    public void FailReadsOf(string jobName) => _failing = jobName;

    public ValueTask<DateTimeOffset?> LastAsync(string jobName, CancellationToken ct)
    {
        if (jobName == _failing)
        {
            throw new InvalidOperationException($"The store failed for {jobName}.");
        }

        DateTimeOffset? last = null;
        Change(() =>
        {
            last = _occurrences.Where(occurrence => occurrence.JobName == jobName).Max(occurrence => (DateTimeOffset?)occurrence.ScheduledFor);
            _reads++;
        });
        return ValueTask.FromResult(last);
    }

    public ValueTask<bool> TryTriggerAsync(string jobName, DateTimeOffset scheduledFor, StoredJob job, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(job);
        var won = false;
        Change(() =>
        {
            if (_occurrences.Any(occurrence => occurrence.JobName == jobName && occurrence.ScheduledFor == scheduledFor))
            {
                return;
            }

            _occurrences.Add(new CronOccurrence(jobName, scheduledFor, "triggered", job.Id, time.GetUtcNow()));
            _jobs.Add(job);
            won = true;
        });
        return ValueTask.FromResult(won);
    }

    public ValueTask<int> RecordSkippedAsync(string jobName, IReadOnlyCollection<DateTimeOffset> scheduledFor, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(scheduledFor);
        var recorded = scheduledFor.Count(instant => TryRecord(jobName, instant, "skipped", time.GetUtcNow()));
        return ValueTask.FromResult(recorded);
    }

    public ValueTask<int> PurgeAsync(DateTimeOffset before, CancellationToken ct)
    {
        var purged = 0;
        Change(() =>
        {
            var latest = _occurrences.GroupBy(occurrence => occurrence.JobName)
                .ToDictionary(group => group.Key, group => group.Max(occurrence => occurrence.ScheduledFor), StringComparer.Ordinal);
            purged = _occurrences.RemoveAll(occurrence => occurrence.CreatedAt < before && occurrence.ScheduledFor < latest[occurrence.JobName]);
        });
        return ValueTask.FromResult(purged);
    }

    // Records an occurrence unless one is recorded at the instant, as an earlier tick would have.
    public void Record(string jobName, DateTimeOffset scheduledFor, string status, DateTimeOffset createdAt)
        => TryRecord(jobName, scheduledFor, status, createdAt);

    public Task UntilAsync(Func<InMemoryCronOccurrenceStore, bool> condition, CancellationToken ct)
    {
        var reached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Change(() => _waiters.Add((condition, reached)));
        return reached.Task.WaitAsync(TimeSpan.FromSeconds(10), ct);
    }

    // Records the occurrence unless one of the job at that instant is recorded; tells whether it did.
    private bool TryRecord(string jobName, DateTimeOffset scheduledFor, string status, DateTimeOffset createdAt)
    {
        var recorded = false;
        Change(() =>
        {
            if (!_occurrences.Any(occurrence => occurrence.JobName == jobName && occurrence.ScheduledFor == scheduledFor))
            {
                _occurrences.Add(new CronOccurrence(jobName, scheduledFor, status, null, createdAt));
                recorded = true;
            }
        });
        return recorded;
    }

    private T Read<T>(Func<T> read)
    {
        lock (_gate)
        {
            return read();
        }
    }

    private void Change(Action change)
    {
        lock (_gate)
        {
            change();
            foreach (var waiter in _waiters.Where(waiter => waiter.Condition(this)).ToList())
            {
                _waiters.Remove(waiter);
                waiter.Reached.SetResult();
            }
        }
    }
}

// One row of yaf_cron_occurrences; JobId is that of the job row of a triggered occurrence.
internal sealed record CronOccurrence(string JobName, DateTimeOffset ScheduledFor, string Status, JobId? JobId, DateTimeOffset CreatedAt);
