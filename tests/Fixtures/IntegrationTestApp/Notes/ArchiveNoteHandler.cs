using YAF.Application;
using YAF.Core.Results;

namespace IntegrationTestApp.Notes;

// Load, change, update; the unit of work saves and dispatches NoteArchived. A note of another tenant is not there to find.
internal sealed class ArchiveNoteHandler(INoteRepository notes) : IRequestHandler<ArchiveNoteCommand, Result>
{
    public async ValueTask<Result> HandleAsync(ArchiveNoteCommand request, CancellationToken ct)
    {
        var note = await notes.FindAsync(request.Id, ct).ConfigureAwait(false);
        if (note is null)
        {
            return NoteErrors.NotFound.ToError();
        }

        note.Archive();
        await notes.UpdateAsync(note, ct).ConfigureAwait(false);
        return Result.Success();
    }
}
