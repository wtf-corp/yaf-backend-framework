using System.Text.Json.Serialization;
using YAF.Application.Jobs;
using YAF.Core.Results;

namespace YAF.Persistence.EfCore.Protection;

// One pass of re-encryption as a job without a tenant (05 §6, ReEncryptionJob; plan 0032, Q7, T56), which ReEncryptionCron schedules.
[Job(ReEncryptionCron.Name)]
internal sealed record ReEncryptionJob : IJob;

// The job scheduler writes a payload with the metadata of a JsonSerializerContext of the job type's assembly.
[JsonSerializable(typeof(ReEncryptionJob))]
internal sealed partial class ReEncryptionJobContext : JsonSerializerContext;

// A pass that leaves values, such as ones an instance still on the old key wrote meanwhile, is followed by another after the delay, under the
// same deduplication key. JobErrors.Retry counts no attempt, so a job is never parked for passes that leave values; a pass that throws does.
// Re-encryption runs in a scope, an elevation and transactions of its own (ReEncryption), so the unit of work the retry rolls back holds
// nothing of it.
internal sealed class ReEncryptionJobHandler(IReEncryption reEncryption) : IJobHandler<ReEncryptionJob>
{
    private static readonly TimeSpan s_untilNextPass = TimeSpan.FromMinutes(5);

    public async ValueTask<Result> HandleAsync(ReEncryptionJob job, JobContext context, CancellationToken ct) =>
        await reEncryption.RunAsync(ct).ConfigureAwait(false) == 0 ? Result.Success() : JobErrors.Retry(s_untilNextPass);
}
