using YAF.Core.Ids;

namespace YAF.Infrastructure.Jobs;

// The handlers one job runner runs side by side (07 §1.1, MaxConcurrency; plan 0032, T24): at most the queue's MaxConcurrency, each on a task
// of its own, so a slow handler holds one slot and not the others. A job is held from its claim until its run returns an outcome; one whose
// run the shutdown timeout cancelled, or which still runs when it ends, stays held, and the runner releases its claim. Each outcome is handed
// to the runner to settle (T25); an exception that escapes the run is settled as a failure, so it is logged and counted as an attempt.
internal sealed class RunningJobs(int maxConcurrency, JobExecution execution, Func<StoredJob, JobOutcome, Task> settle)
{
    private readonly Lock _gate = new();
    private readonly Dictionary<JobId, StoredJob> _held = [];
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
            catch (Exception exception) when (exception is not OutOfMemoryException && !ct.IsCancellationRequested)
            {
                outcome = JobOutcome.Failed(exception);
            }

            await settle(job, outcome).ConfigureAwait(false);
            lock (_gate)
            {
                _held.Remove(job.Id);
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
