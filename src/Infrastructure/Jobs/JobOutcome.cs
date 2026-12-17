using YAF.Application.Jobs;
using YAF.Core.Results;

namespace YAF.Infrastructure.Jobs;

// What one run of a job came to (07 §1.1; plan 0032, "Outcomes"), for the runner to settle its row (T25): Completed in the handler's unit of
// work; Succeeded, a job without a tenant that the runner completes after the commit (Q2); Retry and Abandoned, as the handler asked
// (JobErrors); InvalidPayload, a payload string the input guard refused, parked at once (04 §6), which the pipeline tells apart from the same
// code returned by the handler; Failed, any other failure or exception;
// ClaimLost, the completion found the claim taken by another run, so the handler's changes rolled back. LastError holds the exception's
// type or the error codes, never a message or a value (12 §2 rule 3); the exception is kept for the runner's log, which writes its type only.
internal sealed record JobOutcome(JobOutcomeKind Kind)
{
    public static readonly JobOutcome Completed = new(JobOutcomeKind.Completed);

    public static readonly JobOutcome Succeeded = new(JobOutcomeKind.Succeeded);

    public static readonly JobOutcome ClaimLost = new(JobOutcomeKind.ClaimLost);

    // For Retry: how long from now the job runs again.
    public TimeSpan RetryAfter { get; init; }

    public string? LastError { get; init; }

    public Exception? Exception { get; init; }

    public static JobOutcome Failed(Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        return new JobOutcome(JobOutcomeKind.Failed) { LastError = exception.GetType().ToString(), Exception = exception };
    }

    // The refusal of a payload string by the pipeline's input guard; the handler did not run.
    public static JobOutcome Refused(IReadOnlyList<Error> errors)
    {
        ArgumentNullException.ThrowIfNull(errors);
        return new JobOutcome(JobOutcomeKind.InvalidPayload) { LastError = string.Join(", ", errors.Select(error => error.Code).Distinct()) };
    }

    // The outcome of a failed result: Retry and Abandon as the handler asked, or any other failure, a handler's invalid-characters code included.
    public static JobOutcome Of(IReadOnlyList<Error> errors)
    {
        ArgumentNullException.ThrowIfNull(errors);
        if (errors.FirstOrDefault(error => error.Code == JobErrors.RetryRequested.Code) is { } retry)
        {
            return new JobOutcome(JobOutcomeKind.Retry) { RetryAfter = retry.Arguments.TryGetValue("After", out var after) ? (TimeSpan)after! : TimeSpan.Zero };
        }

        var codes = string.Join(", ", errors.Select(error => error.Code).Distinct());
        var kind = errors.Any(error => error.Code == JobErrors.Abandon.Code) ? JobOutcomeKind.Abandoned : JobOutcomeKind.Failed;
        return new JobOutcome(kind) { LastError = codes };
    }
}

internal enum JobOutcomeKind
{
    Completed,
    Succeeded,
    Retry,
    Abandoned,
    InvalidPayload,
    Failed,
    ClaimLost,
}
