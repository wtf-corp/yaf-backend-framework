using YAF.Core.Classification;
using YAF.Domain;
using YAF.Domain.Mementos;

namespace Persistence.EfCore.Tests.Repositories;

// The smallest aggregate the repository base stores: one member, no children.
internal sealed class Note : AggregateRoot<NoteId, Note, Note.IMemento>, IOriginator<Note, Note.IMemento>
{
    private string _body = string.Empty;

    private Note(NoteId id)
        : base(id)
    {
    }

    internal interface IMemento : IAggregateMemento
    {
        [PublicData]
        string Body { get; set; }
    }

    public static Note Create(NoteId id, string body) => new(id) { _body = body };

    public static Note Restore(IMemento memento)
    {
        var note = new Note(NoteId.From(memento.Id));
        note.RestoreFrom(memento);
        return note;
    }

    protected override void SnapshotCore(IMemento memento) => memento.Body = _body;

    protected override void RestoreCore(IMemento memento) => _body = memento.Body;
}
