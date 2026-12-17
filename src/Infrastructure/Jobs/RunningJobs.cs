using YAF.Core.Ids;

namespace YAF.Infrastructure.Jobs;

// The handlers one job runner runs side by side (07 §1.1, MaxConcurrency; plan 0032, T24): at most the queue's MaxConcurrency, each on a task
// of its own, so a slow handler holds one slot and not the others. A job is held from its claim until its run returns an outcome; one whose
// run the shutdown timeout cancelled, or which still runs when it ends, stays held, and the runner releases its claim. Each outcome is handed
// to the runner to settle (T25); an exception that escapes the run is settled as a failure, so it is logged and counted as an attempt, also
// one other than a cancellation after the shutdown timeout ended (plan 0034, T17). The
// new claim of a job whose earlier run goes on is kept beside it, without a slot, and handed to the runner to release once that run has ended
// (plan 0034, T15); one still kept at the end is released with the held ones.
internal sealed class RunningJobs(int maxConcurrency, JobExecution execution, Func<StoredJob, JobOutcome, Task> settle,
                                  Func<StoredJob, Task> release)
{
    private readonly Lock _gate = new();
    private readonly Dictionary<JobId, StoredJob> _held = [];
    private readonly Dictionary<JobId, StoredJob> _kept = [];
    private int _running;
    private TaskCompletionSource _ended = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public int Free
    {
        get
        {
            lock (_gate)
            {
                return maxConcurrency - _running;
            }
        }
    }

    public IReadOnlyCollection<StoredJob> Held
    {
        get
        {
            lock (_gate)
            {
                return [.. _held.Values];
            }
        }
    }

    public IReadOnlyCollection<StoredJob> Kept
    {
        get
        {
            lock (_gate)
            {
                return [.. _kept.Values];
            }
        }
    }

    // True when an earlier run of the job goes on: its new claim is then kept until that run has ended.
    public bool KeepWhileItRuns(StoredJob job)
    {
        lock (_gate)
        {
            if (!_held.ContainsKey(job.Id))
            {
                return false;
            }

            _kept[job.Id] = job;
            return true;
        }
    }

    public void Start(StoredJob job, CancellationToken ct)
    {
        lock (_gate)
        {
            _held[job.Id] = job;
            _running++;
        }

        _ = RunAsync(job, ct);
    }

    // Completes at once while a slot is free, else when a run ends.
    public Task WhenFreeAsync(CancellationToken ct)
    {
        lock (_gate)
        {
            return _running < maxConcurrency ? Task.CompletedTask : _ended.Task.WaitAsync(ct);
        }
    }

    public async Task WhenAllEndedAsync(CancellationToken ct)
    {
        while (true)
        {
            Task ended;
            lock (_gate)
            {
                if (_running == 0)
                {
                    return;
                }

                ended = _ended.Task;
            }

            await ended.WaitAsync(ct).ConfigureAwait(false);
        }
    }

    private async Task RunAsync(StoredJob job, CancellationToken ct)
    {
        try
        {
            // On the thread pool, so that a handler's synchronous start does not hold back the runner's loop.
            JobOutcome outcome;
            try
            {
                outcome = await Task.Run(() => execution.RunAsync(job, ct).AsTask(), CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is not OutOfMemoryException && !(exception is OperationCanceledException && ct.IsCancellationRequested))
            {
                outcome = JobOutcome.Failed(exception);
            }

            await settle(job, outcome).ConfigureAwait(false);
            StoredJob? kept;
            lock (_gate)
            {
                _held.Remove(job.Id);
                _kept.Remove(job.Id, out kept);
            }

            if (kept is not null)
            {
                await release(kept).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // The shutdown timeout ended the run: the claim stays held for the runner to release.
        }
        finally
        {
            TaskCompletionSource ended;
            lock (_gate)
            {
                _running--;
                (ended, _ended) = (_ended, new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));
            }

            ended.SetResult();
        }
    }
}
