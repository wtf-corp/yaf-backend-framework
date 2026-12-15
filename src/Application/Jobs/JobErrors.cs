using YAF.Core.Results;

namespace YAF.Application.Jobs;

/// <summary>
/// The outcomes a job handler returns to control what the runner does with its job, and the errors with which <see cref="IJobAdmin"/>
/// refuses to requeue or cancel a job (<c>07</c> §1.1).
/// </summary>
public sealed class JobErrors : IErrorCatalog
{
    /// <summary>
    /// The error with which a handler gives up on its job: the runner marks it failed and neither retries nor parks it. Code
    /// <c>core.jobs.abandon</c>, kind <see cref="ErrorKind.Failure"/>.
    /// </summary>
    [ErrorCode("core.jobs.abandon")]
    public static readonly ErrorDescriptor Abandon = Error.Failure("The job gave up and is not tried again.");

    /// <summary>
    /// The error of a job id that names no job the caller's context can see. Code <c>core.jobs.not_found</c>, kind
    /// <see cref="ErrorKind.NotFound"/>.
    /// </summary>
    [ErrorCode("core.jobs.not_found")]
    public static readonly ErrorDescriptor NotFound = Error.NotFound("The job was not found.");

    /// <summary>
    /// The error of a job that is not parked, so it cannot be requeued. Code <c>core.jobs.not_parked</c>, kind
    /// <see cref="ErrorKind.Conflict"/>.
    /// </summary>
    [ErrorCode("core.jobs.not_parked")]
    public static readonly ErrorDescriptor NotParked = Error.Conflict("The job is not parked.");

    /// <summary>
    /// The error of a job that is running, succeeded or failed, so it cannot be cancelled. Code <c>core.jobs.not_open</c>, kind
    /// <see cref="ErrorKind.Conflict"/>.
    /// </summary>
    [ErrorCode("core.jobs.not_open")]
    public static readonly ErrorDescriptor NotOpen = Error.Conflict("The job is no longer waiting to run.");

    /// <summary>
    /// The error of a parked job whose deduplication key a pending or running job holds, so it cannot be requeued: the open job does the
    /// work. Code <c>core.jobs.duplicate_open</c>, kind <see cref="ErrorKind.Conflict"/>.
    /// </summary>
    [ErrorCode("core.jobs.duplicate_open")]
    public static readonly ErrorDescriptor DuplicateOpen = Error.Conflict("Another job with the same deduplication key is pending or running.");

    // The descriptor behind Retry; the runner reads the delay from the error's argument "After".
    [ErrorCode("core.jobs.retry")]
    internal static readonly ErrorDescriptor RetryRequested = Error.Failure("The job asked to run again after {After}.");

    private JobErrors()
    {
    }

    /// <summary>
    /// Creates the error with which a handler asks for its job to run again later: the runner sets it back to pending, due after
    /// <paramref name="after"/>. It counts no attempt, so a job is never parked for asking to continue. Code <c>core.jobs.retry</c>, kind
    /// <see cref="ErrorKind.Failure"/>; the delay is the argument <c>After</c>.
    /// </summary>
    /// <param name="after">How long from now the job runs again; zero or more.</param>
    /// <returns>The error, which converts to a failed <see cref="Result"/>.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="after"/> is negative.</exception>
    public static Error Retry(TimeSpan after)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(after, TimeSpan.Zero);
        return RetryRequested.With(("After", after));
    }
}
