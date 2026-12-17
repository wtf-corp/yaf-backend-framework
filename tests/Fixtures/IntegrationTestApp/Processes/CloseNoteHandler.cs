using IntegrationTestApp.Notes;
using Microsoft.EntityFrameworkCore;
using YAF.Application;
using YAF.Core.Results;

namespace IntegrationTestApp.Processes;

// Closing a note removes its row in the tenant of the request. The aggregate has no such change, so the handler works on the row, as
// StoreNoteHandler does.
internal sealed class CloseNoteHandler(TestAppContext db) : IRequestHandler<CloseNoteCommand, Result>
{
    public async ValueTask<Result> HandleAsync(CloseNoteCommand request, CancellationToken ct)
    {
        var note = await db.Set<NoteData>().SingleOrDefaultAsync(note => note.Id == request.NoteId, ct).ConfigureAwait(false);
        if (note is null)
        {
            return NoteErrors.NotFound.ToError();
        }

        db.Remove(note);
        return Result.Success();
    }
}
