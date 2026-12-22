using IntegrationTestApp.Notes;
using YAF.Application;
using YAF.Application.Jobs;
using YAF.Core.Results;

namespace IntegrationTestApp.Jobs;

// Runs as the app's system principal in the tenant of the job and dispatches the system-only StoreNoteCommand, as the app's consumer does.
internal sealed class StoreNoteLaterHandler(IDispatcher dispatcher) : IJobHandler<StoreNoteLater>
{
    public async ValueTask<Result> HandleAsync(StoreNoteLater job, JobContext context, CancellationToken ct) =>
        await dispatcher.SendAsync(new StoreNoteCommand(job.NoteId.Value), ct).ConfigureAwait(false);
}
