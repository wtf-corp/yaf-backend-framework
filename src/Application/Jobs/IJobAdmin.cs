using YAF.Core.Ids;
using YAF.Core.Results;

namespace YAF.Application.Jobs;

/// <summary>
/// Lets an operator see jobs and act on a parked or pending one (<c>07</c> §1.1): a job is parked after its last attempt failed, and stays
/// so until it is requeued or cancelled.
/// </summary>
/// <remarks>
/// It acts on the jobs the caller's context can see: its tenant's, and every tenant's inside an elevation. The persistence package
/// registers the implementation with the job store.
/// </remarks>
public interface IJobAdmin
{
    /// <summary>Lists the visible jobs, oldest first, without their payloads.</summary>
    /// <param name="status">Only the jobs in this status, or every job when <see langword="null"/>.</param>
    /// <param name="limit">The most jobs to return; at least 1.</param>
    /// <param name="ct">A token to cancel the operation.</param>
    /// <returns>At most <paramref name="limit"/> jobs; empty when none is visible.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="limit"/> is zero or negative.</exception>
    ValueTask<IReadOnlyList<JobInfo>> ListAsync(JobStatus? status, int limit, CancellationToken ct);

    /// <summary>Requeues a parked job: it is pending again, due at once, from attempt 0, under its deduplication key.</summary>
    /// <param name="jobId">The id of the job.</param>
    /// <param name="ct">A token to cancel the operation.</param>
    /// <returns>
    /// Success, or <see cref="JobErrors.NotFound"/> when no visible job has the id, or <see cref="JobErrors.NotParked"/> when the job is not
    /// parked, or <see cref="JobErrors.DuplicateOpen"/> when a pending or running job holds its deduplication key.
    /// </returns>
    ValueTask<Result> RequeueAsync(JobId jobId, CancellationToken ct);

    /// <summary>Cancels a pending or parked job: it is marked failed, with the reason as its last error, and never runs.</summary>
    /// <param name="jobId">The id of the job.</param>
    /// <param name="reason">Why the operator cancels the job; not blank.</param>
    /// <param name="ct">A token to cancel the operation.</param>
    /// <returns>
    /// Success, or <see cref="JobErrors.NotFound"/> when no visible job has the id, or <see cref="JobErrors.NotOpen"/> when the job is
    /// running, succeeded or failed.
    /// </returns>
    /// <exception cref="ArgumentException"><paramref name="reason"/> is null, empty or white space.</exception>
    ValueTask<Result> CancelAsync(JobId jobId, string reason, CancellationToken ct);
}
