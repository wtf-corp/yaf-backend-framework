using YAF.Application.Jobs;
using YAF.Application.Registration;
using YAF.Core.Classification;
using YAF.Core.Results;

namespace Infrastructure.Tests.Jobs.Fixtures;

// Job types of the registry's tests (07 §1). The handlers that are only listed, never run, are abstract, so that the generated registry of
// this assembly does not list them: AddHandlersFrom on it would otherwise meet the refused types below.
internal static class SampleJobs
{
    // Takes an instance, so that the analyzers see each job type used (CA1812).
    public static JobHandlerRegistration Listed<TJob>(TJob job)
        where TJob : IJob
    {
        ArgumentNullException.ThrowIfNull(job);
        return JobHandlerRegistration.Create<TJob, ListedHandler<TJob>>();
    }
}

[Job("tests.close-session")]
internal sealed record CloseSession(SessionId SessionId) : IJob;

[Job("tests.close-session")]
internal sealed record CloseHall(HallId HallId) : IJob;

internal sealed record Unnamed(SessionId SessionId) : IJob;

[Job("tests.open-door")]
internal sealed record OpenDoor([property: SecretData] string DoorCode) : IJob;

[Job("tests.remind-speaker")]
internal sealed record RemindSpeaker([property: PersonalData(PersonalDataCategory.Contact)] string Email) : IJob;

internal sealed class CloseSessionHandler : IJobHandler<CloseSession>
{
    public ValueTask<Result> HandleAsync(CloseSession job, JobContext context, CancellationToken ct) => ValueTask.FromResult(Result.Success());
}

internal abstract class ListedHandler<TJob> : IJobHandler<TJob>
    where TJob : IJob
{
    public abstract ValueTask<Result> HandleAsync(TJob job, JobContext context, CancellationToken ct);
}

internal abstract class OtherHandler<TJob> : ListedHandler<TJob>
    where TJob : IJob;
