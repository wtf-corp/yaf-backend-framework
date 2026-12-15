using YAF.Application.Jobs;

namespace YAF.Infrastructure.Jobs;

/// <summary>The port through which the scheduler writes and the runners read and settle <c>yaf_jobs</c> (07 §1, §1.1). The persistence
/// package implements it over the unit of work's context; a host has one.</summary>
/// <remarks>
/// <para><see cref="TryAdd"/> and <see cref="Complete"/> run in the caller's unit of work and context; outside an elevation they reach only
/// the context's tenants. The runner calls every other member but <see cref="PurgeAsync"/> under its standing elevation (reason
/// <c>job-runner</c>), so they act on the rows of every tenant and of none; <c>yaf.jobs.purge</c> calls <see cref="PurgeAsync"/> inside an
/// elevation of its own.</para>
/// <para>A claim is identified by its holder and its claim number, which <see cref="StoredJob.ClaimedBy"/> and
/// <see cref="StoredJob.ClaimNumber"/> carry. Every call that takes a claimed job changes its row only while it is <c>running</c> with that
/// holder and claim number, so a runner whose claim expired and was taken by another changes nothing.</para>
/// </remarks>
public interface IJobStore
{
    /// <summary>Writes the row at once on the unit of work's connection and transaction, without flushing its tracked changes; it is kept
    /// when the unit of work commits.</summary>
    /// <param name="job">The row, unclaimed.</param>
    /// <returns><see langword="false"/> when a pending or running job of the same tenant and name holds its deduplication key, and nothing
    /// was written.</returns>
    /// <exception cref="InvalidOperationException">No unit of work is active in the caller's scope.</exception>
    bool TryAdd(StoredJob job);

    /// <summary>Claims due <c>pending</c> rows and <c>running</c> rows whose claim expired, of the claim's queue, in the order of
    /// <c>not_before</c>, then id, until now plus <see cref="JobClaim.Duration"/>. Each is set <c>running</c> and its claim number grows by
    /// one; taking over an expired claim also adds one to its attempts. Two concurrent claims never return the same row.</summary>
    /// <param name="claim">The holder, the queue, the batch size and the duration.</param>
    /// <param name="ct">Cancels the claim.</param>
    /// <returns>At most <see cref="JobClaim.BatchSize"/> rows as claimed; empty when none is due.</returns>
    ValueTask<IReadOnlyList<StoredJob>> ClaimAsync(JobClaim claim, CancellationToken ct);

    /// <summary>Marks a job with a tenant <c>succeeded</c> in the caller's unit of work, the job's own, so the completion commits with the
    /// handler's changes. Runs in the tenant's context, not under the elevation.</summary>
    /// <param name="job">The job as claimed.</param>
    /// <returns><see langword="false"/> when the claim was lost and nothing changed; the caller then fails the unit of work.</returns>
    /// <exception cref="InvalidOperationException">No unit of work is active in the caller's scope.</exception>
    bool Complete(StoredJob job);

    /// <summary>Marks a job without a tenant <c>succeeded</c> in a transaction of the store's own, after the handler's unit of work
    /// committed.</summary>
    /// <param name="job">The job as claimed.</param>
    /// <param name="ct">Cancels the write.</param>
    /// <returns><see langword="false"/> when the claim was lost and nothing changed.</returns>
    ValueTask<bool> CompleteAsync(StoredJob job, CancellationToken ct);

    /// <summary>Records a failed attempt and clears the claim: <see cref="JobStatus.Pending"/> again from <paramref name="notBefore"/>, or
    /// <see cref="JobStatus.Parked"/> or <see cref="JobStatus.Failed"/> now.</summary>
    /// <param name="job">The job as claimed.</param>
    /// <param name="status">Pending, parked or failed.</param>
    /// <param name="attempts">The failed attempts so far, this one included.</param>
    /// <param name="notBefore">When a pending job may be claimed again.</param>
    /// <param name="lastError">The exception's type or the error codes, never a message or a value.</param>
    /// <param name="ct">Cancels the write.</param>
    /// <returns><see langword="false"/> when the claim was lost and nothing changed.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="status"/> is neither pending, parked nor failed.</exception>
    ValueTask<bool> RecordFailureAsync(StoredJob job, JobStatus status, int attempts, DateTimeOffset notBefore, string lastError,
                                       CancellationToken ct);

    /// <summary>Returns the job to <c>pending</c> from <paramref name="notBefore"/> and clears its claim, for <see cref="JobErrors.Retry"/>;
    /// attempts and last error stay as they are.</summary>
    /// <param name="job">The job as claimed.</param>
    /// <param name="notBefore">When the job may be claimed again.</param>
    /// <param name="ct">Cancels the write.</param>
    /// <returns><see langword="false"/> when the claim was lost and nothing changed.</returns>
    ValueTask<bool> RescheduleAsync(StoredJob job, DateTimeOffset notBefore, CancellationToken ct);

    /// <summary>Extends the claims of the jobs until now plus <paramref name="duration"/> while their handlers run.</summary>
    /// <param name="jobs">The jobs as claimed.</param>
    /// <param name="duration">How long the claims hold from now; <c>Jobs:ClaimDuration</c>.</param>
    /// <param name="ct">Cancels the write.</param>
    ValueTask ExtendClaimsAsync(IReadOnlyCollection<StoredJob> jobs, TimeSpan duration, CancellationToken ct);

    /// <summary>Returns the jobs to <c>pending</c> and clears their claims at the runner's stop, so another runner may claim them at once;
    /// attempts and <c>not_before</c> stay.</summary>
    /// <param name="jobs">The jobs as claimed.</param>
    /// <param name="ct">Cancels the write.</param>
    ValueTask ReleaseClaimsAsync(IReadOnlyCollection<StoredJob> jobs, CancellationToken ct);

    /// <summary>Measures the pending and parked rows of a queue.</summary>
    /// <param name="queue">The queue to measure.</param>
    /// <param name="ct">Cancels the read.</param>
    /// <returns>The queue's backlog.</returns>
    ValueTask<JobBacklog> MeasureAsync(string queue, CancellationToken ct);

    /// <summary>Removes the <c>succeeded</c> and <c>failed</c> rows completed before the instant; other rows stay.</summary>
    /// <param name="before">Now minus <c>Jobs:Retention</c>.</param>
    /// <param name="ct">Cancels the write.</param>
    /// <returns>The number of rows removed.</returns>
    ValueTask<int> PurgeAsync(DateTimeOffset before, CancellationToken ct);
}
