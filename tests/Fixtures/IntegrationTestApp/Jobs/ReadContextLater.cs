using System.Text.Json.Serialization;
using IntegrationTestApp.Notes;
using YAF.Application;
using YAF.Application.Jobs;
using YAF.Core.Results;

namespace IntegrationTestApp.Jobs;

// The job the async identity suite runs (15 §5; plan 0032, T60): it records the execution context it ran in and needs nothing but its tenant.
[Job("testapp.read-context-later")]
internal sealed record ReadContextLater : IJob;

// Dispatches the system-only StoreNoteCommand. The records the pipeline logs for it carry the context's log scope (12 §1 rule 6), with the
// principal and the initiator, and those are what the suite reads.
internal sealed class ReadContextLaterHandler(IDispatcher dispatcher) : IJobHandler<ReadContextLater>
{
    public async ValueTask<Result> HandleAsync(ReadContextLater job, JobContext context, CancellationToken ct) =>
        await dispatcher.SendAsync(new StoreNoteCommand(context.JobId.Value), ct).ConfigureAwait(false);
}

[JsonSerializable(typeof(ReadContextLater))]
internal sealed partial class ReadContextLaterJsonContext : JsonSerializerContext;
