using Microsoft.EntityFrameworkCore;
using YAF.Application;
using YAF.Core.Results;

namespace IntegrationTestApp.Notes;

// Reads as the runtime role, so a note of another tenant is not there to find.
internal sealed class GetNoteHandler(TestAppContext db) : IRequestHandler<GetNoteQuery, Result<Guid>>
{
    public async ValueTask<Result<Guid>> HandleAsync(GetNoteQuery request, CancellationToken ct) =>
        await db.Set<NoteData>().AnyAsync(note => note.Id == request.Id, ct).ConfigureAwait(false) ? request.Id : NoteErrors.NotFound;
}
