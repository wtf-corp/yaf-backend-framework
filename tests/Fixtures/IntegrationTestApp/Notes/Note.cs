using YAF.Domain;
using YAF.Domain.Mementos;

namespace IntegrationTestApp.Notes;

// The aggregate of the test app. It has no factory method: a note is stored by StoreNoteCommand, and this aggregate only archives it.
internal sealed class Note : AggregateRoot<NoteId, Note, Note.IMemento>, IOriginator<Note, Note.IMemento>
{
    private bool _isArchived;

    private Note(NoteId id)
        : base(id)
    {
    }

    internal interface IMemento : IAggregateMemento
    {
        bool IsArchived { get; set; }
    }

    public static Note Restore(IMemento memento)
    {
        var note = new Note(NoteId.From(memento.Id));
        note.RestoreFrom(memento);
        return note;
    }

    // Archiving an archived note changes nothing and raises no second event.
    public void Archive()
    {
        if (_isArchived)
        {
            return;
        }

        _isArchived = true;
        Raise(new NoteArchived(Id));
    }

    protected override void SnapshotCore(IMemento memento) => memento.IsArchived = _isArchived;

    protected override void RestoreCore(IMemento memento) => _isArchived = memento.IsArchived;
}
