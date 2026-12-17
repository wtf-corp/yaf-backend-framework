namespace YAF.Infrastructure.Jobs.Cron;

/// <summary>The port through which the cron trigger records occurrences in <c>yaf_cron_occurrences</c> (07 §3). The persistence package
/// implements it. The trigger calls every member but <see cref="PurgeAsync"/> under its standing elevation (reason <c>cron-trigger</c>),
/// which the job row without a tenant needs; <c>yaf.jobs.purge</c> calls <see cref="PurgeAsync"/> inside an elevation of its own.</summary>
public interface ICronOccurrenceStore
{
    /// <summary>Reads the latest recorded occurrence of a cron job, triggered or skipped.</summary>
    /// <param name="jobName">The cron job's name.</param>
    /// <param name="ct">Cancels the read.</param>
    /// <returns>Its <c>scheduled_for</c>; <see langword="null"/> when none is recorded.</returns>
    ValueTask<DateTimeOffset?> LastAsync(string jobName, CancellationToken ct);

    /// <summary>Records the occurrence as triggered together with its job row, in one transaction of the store's own; the occurrence's key
    /// picks one winner among instances, and the loser writes nothing. When a pending or running job holds the job row's deduplication key,
    /// the job row is not written: that job is the occurrence's work, and the occurrence is recorded as triggered without a job id.</summary>
    /// <param name="jobName">The cron job's name.</param>
    /// <param name="scheduledFor">The occurrence.</param>
    /// <param name="job">The job row of queue <c>cron</c>, without a tenant.</param>
    /// <param name="ct">Cancels the write.</param>
    /// <returns><see langword="false"/> when the occurrence was already recorded; <see langword="true"/> when this call recorded it, also
    /// without its job row.</returns>
    /// <exception cref="InvalidOperationException">The caller is not inside an elevation.</exception>
    ValueTask<bool> TryTriggerAsync(string jobName, DateTimeOffset scheduledFor, StoredJob job, CancellationToken ct);

    /// <summary>Records occurrences as skipped, without a job; one already recorded stays as it is, also one another instance records
    /// while this call writes. They are written oldest first, in transactions of at most 500 occurrences, each of its own; a failure leaves
    /// only the batches before it recorded.</summary>
    /// <param name="jobName">The cron job's name.</param>
    /// <param name="scheduledFor">The occurrences.</param>
    /// <param name="ct">Cancels the write.</param>
    /// <returns>The number of occurrences this call recorded, which leaves out those already recorded.</returns>
    ValueTask<int> RecordSkippedAsync(string jobName, IReadOnlyCollection<DateTimeOffset> scheduledFor, CancellationToken ct);

    /// <summary>Removes the occurrences recorded before the instant except the latest of each job, whatever its age, which the catch-up
    /// rule reads.</summary>
    /// <param name="before">The instant <see cref="IJobStore.PurgeAsync"/> is given.</param>
    /// <param name="ct">Cancels the write.</param>
    /// <returns>The number of occurrences removed.</returns>
    ValueTask<int> PurgeAsync(DateTimeOffset before, CancellationToken ct);
}
