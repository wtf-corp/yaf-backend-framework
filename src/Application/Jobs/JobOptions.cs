namespace YAF.Application.Jobs;

/// <summary>How a job is scheduled (<see cref="IJobScheduler"/>). Every value is optional; an unset one takes the runner's default.</summary>
/// <param name="NotBefore">The earliest time the job runs.</param>
/// <param name="MaxAttempts">How many times the job is tried before it is parked; at least 1. By default 10.</param>
/// <param name="Queue">The queue the job runs on. By default <c>default</c>.</param>
/// <param name="DeduplicationKey">
/// The key that makes a second schedule a no-op while a job with the same key is pending or running.
/// </param>
/// <param name="Timeout">How long one attempt may run; zero or more.</param>
public sealed record JobOptions(DateTimeOffset? NotBefore = null, int? MaxAttempts = null, string? Queue = null,
                                string? DeduplicationKey = null, TimeSpan? Timeout = null)
{
    /// <summary>Gets how many times the job is tried before it is parked, if set.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is zero or negative.</exception>
    public int? MaxAttempts { get; init => field = Positive(value, nameof(MaxAttempts)); } = Positive(MaxAttempts, nameof(MaxAttempts));

    /// <summary>Gets how long one attempt may run, if set.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is negative.</exception>
    public TimeSpan? Timeout { get; init => field = NotNegative(value, nameof(Timeout)); } = NotNegative(Timeout, nameof(Timeout));

    private static int? Positive(int? value, string paramName) =>
        value is < 1 ? throw new ArgumentOutOfRangeException(paramName, value, "A job is tried at least once.") : value;

    private static TimeSpan? NotNegative(TimeSpan? value, string paramName) =>
        value < TimeSpan.Zero ? throw new ArgumentOutOfRangeException(paramName, value, "A job's timeout is zero or more.") : value;
}
