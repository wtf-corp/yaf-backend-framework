using YAF.Application.Context;
using YAF.Core.Ids;

namespace YAF.Infrastructure.Jobs;

/// <summary>One row of <c>yaf_jobs</c> (07 §1): the job, the context it was scheduled in and the claim it was returned under. The scheduler
/// hands it to <see cref="IJobStore.TryAdd"/>; <see cref="IJobStore.ClaimAsync"/> returns it with <see cref="ClaimedBy"/> and
/// <see cref="ClaimNumber"/> set, which every settling call of the store takes back.</summary>
/// <param name="Id">The job's id, the row's key; ids of one scope increase.</param>
/// <param name="Tenant">The tenant the job runs in, or <see langword="null"/> for a job without one, such as a cron occurrence.</param>
/// <param name="Name">The job's name (<c>JobAttribute</c>).</param>
/// <param name="Queue">The queue the job runs on.</param>
/// <param name="Payload">The job as JSON, protected when its type has classified members.</param>
/// <param name="CorrelationId">The id of the flow of work that scheduled the job.</param>
/// <param name="MaxAttempts">After how many attempts the job is parked.</param>
/// <param name="CreatedAt">When the job was scheduled.</param>
public sealed record StoredJob(JobId Id, TenantId? Tenant, string Name, string Queue, string Payload, CorrelationId CorrelationId,
                               int MaxAttempts, DateTimeOffset CreatedAt)
{
    /// <summary>Gets the job's name.</summary>
    /// <exception cref="ArgumentException">The value is <see langword="null"/> or empty.</exception>
    public string Name { get; } = string.IsNullOrEmpty(Name) ? throw new ArgumentException("A job has a name.", nameof(Name)) : Name;

    /// <summary>Gets the queue the job runs on.</summary>
    /// <exception cref="ArgumentException">The value is <see langword="null"/> or empty.</exception>
    public string Queue { get; } = string.IsNullOrEmpty(Queue) ? throw new ArgumentException("A job has a queue.", nameof(Queue)) : Queue;

    /// <summary>Gets the job as JSON.</summary>
    /// <exception cref="ArgumentException">The value is <see langword="null"/> or empty.</exception>
    public string Payload { get; } = string.IsNullOrEmpty(Payload) ? throw new ArgumentException("A job has a payload.", nameof(Payload)) : Payload;

    /// <summary>Gets after how many attempts the job is parked.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is not positive.</exception>
    public int MaxAttempts { get; } = MaxAttempts > 0 ? MaxAttempts : throw new ArgumentOutOfRangeException(nameof(MaxAttempts));

    /// <summary>Gets the user who started the work that scheduled the job, for audit; it grants nothing. <see langword="null"/> for none.</summary>
    public PrincipalRef? Initiator { get; init; }

    /// <summary>Gets the W3C trace context of the scheduling operation; <see langword="null"/> for none.</summary>
    public string? TraceParent { get; init; }

    /// <summary>Gets the key that makes a second schedule a no-op while this job is pending or running; <see langword="null"/> for none.</summary>
    public string? DeduplicationKey { get; init; }

    /// <summary>Gets how long one attempt may run; <see langword="null"/> for the handler's own limit.</summary>
    public TimeSpan? Timeout { get; init; }

    /// <summary>Gets the time before which the row is not claimed; <see cref="CreatedAt"/> unless the job was scheduled for later.</summary>
    public DateTimeOffset NotBefore { get; init; } = CreatedAt;

    /// <summary>Gets how many attempts have failed or lost their claim; 0 for a new row.</summary>
    public int Attempts { get; init; }

    /// <summary>Gets the holder of the claim the row was returned under, <c>job-runner:&lt;queue&gt;:&lt;instance&gt;</c>;
    /// <see langword="null"/> for a row that was not claimed.</summary>
    public string? ClaimedBy { get; init; }

    /// <summary>Gets the number of the claim the row was returned under, one more with every claim, 0 before the first. It counts nothing
    /// toward <see cref="MaxAttempts"/>.</summary>
    public int ClaimNumber { get; init; }
}
