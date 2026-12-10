using YAF.Application;
using YAF.Core.Results;

namespace IntegrationTestApp.Notes;

// Adds the note in the tenant of the request; the unit of work saves it and stamps it with the initiator of a consumed message.
internal sealed class StoreNoteHandler(TestAppContext db) : IRequestHandler<StoreNoteCommand, Result>
{
    public ValueTask<Result> HandleAsync(StoreNoteCommand request, CancellationToken ct)
    {
        db.Add(new NoteData { Id = request.Id });
        return ValueTask.FromResult(Result.Success());
    }
}
