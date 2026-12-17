using YAF.Application.UnitOfWork;
using YAF.Persistence.EfCore;

namespace IntegrationTestApp.Notes;

internal sealed class NoteRepository(TestAppContext db, IAggregateTracker tracker)
    : AggregateRepository<Note, NoteId, NoteData, Note.IMemento>(db, tracker), INoteRepository
{
    protected override IQueryable<NoteData> WithChildren(IQueryable<NoteData> source) => source;
}
