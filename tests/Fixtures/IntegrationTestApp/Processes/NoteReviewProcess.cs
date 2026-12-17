using IntegrationTestApp.Notes;
using YAF.Application.Processes;
using YAF.Core.Results;

namespace IntegrationTestApp.Processes;

// The process manager of the test app: an archived note waits for a review. A review that accepts it ends the process; one that rejects it is
// counted, and the note waits for another. A note not accepted in time is closed. Its state holds no classified value.
internal sealed class NoteReviewProcess : ProcessManager<NoteReviewProcess.State>,
    IStartedBy<NoteArchived>, IHandles<NoteReviewed>, IHandles<NoteReviewRejected>, IHandlesTimeout<NoteReviewTimedOut>
{
    public static readonly TimeSpan ReviewTime = TimeSpan.FromDays(7);

    public ValueTask<Result> HandleAsync(NoteArchived message, IProcessContext context, CancellationToken ct)
    {
        context.RequestTimeout(new NoteReviewTimedOut(message.NoteId.Value), ReviewTime);
        return ValueTask.FromResult(Result.Success());
    }

    public ValueTask<Result> HandleAsync(NoteReviewed message, IProcessContext context, CancellationToken ct)
    {
        context.Complete();
        return ValueTask.FromResult(Result.Success());
    }

    public ValueTask<Result> HandleAsync(NoteReviewRejected message, IProcessContext context, CancellationToken ct)
    {
        Data.Rejections++;
        return ValueTask.FromResult(Result.Success());
    }

    public ValueTask<Result> HandleAsync(NoteReviewTimedOut timeout, IProcessContext context, CancellationToken ct)
    {
        context.Send(new CloseNoteCommand(timeout.NoteId));
        context.Complete();
        return ValueTask.FromResult(Result.Success());
    }

    protected override void Correlate(ICorrelationBuilder c) => c
        .On<NoteArchived>(e => e.NoteId)
        .On<NoteReviewed>(e => e.NoteId)
        .On<NoteReviewRejected>(e => e.NoteId);

    internal sealed class State : ProcessState
    {
        public int Rejections { get; set; }
    }
}
