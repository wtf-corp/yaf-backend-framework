using Domain.Tests.Fixtures;
using YAF.Core.Classification;
using YAF.Domain;
using YAF.Domain.Mementos;

namespace Domain.Tests.Aggregates;

public sealed class ErasedAggregateTests
{
    [Fact]
    public void Restore_MementoMarkedErased_IsErased()
    {
        var data = new OrderData { Id = OrderId.New().Value, IsErased = true };

        var order = Order.Restore(data);

        order.IsErased.Should().BeTrue();
    }

    [Fact]
    public void Restore_MementoNotErased_IsNotErased()
    {
        var data = new OrderData { Id = OrderId.New().Value };

        var order = Order.Restore(data);

        order.IsErased.Should().BeFalse();
    }

    [Fact]
    public void Restore_MementoWithoutDataSubject_IsNotErased()
    {
        var data = new NoteData { Id = OrderId.New().Value, Text = "Call back" };

        var note = Note.Restore(data);

        note.IsErased.Should().BeFalse();
    }

    // An aggregate whose memento names no data subject.
    private sealed class Note : AggregateRoot<OrderId, Note, Note.IMemento>, IOriginator<Note, Note.IMemento>
    {
        private Note(OrderId id)
            : base(id)
        {
        }

        internal interface IMemento : IAggregateMemento
        {
            [PublicData]
            string Text { get; set; }
        }

        public string Text { get; private set; } = string.Empty;

        public static Note Restore(IMemento memento)
        {
            var note = new Note(OrderId.From(memento.Id));
            note.RestoreFrom(memento);
            return note;
        }

        protected override void SnapshotCore(IMemento memento) => memento.Text = Text;

        protected override void RestoreCore(IMemento memento) => Text = memento.Text;
    }

    private sealed class NoteData : Note.IMemento
    {
        public Guid Id { get; set; }

        public Guid Version { get; set; }

        public Guid TenantId { get; set; }

        public DateTimeOffset CreatedAt { get; set; }

        public Guid CreatedBy { get; set; }

        public DateTimeOffset ModifiedAt { get; set; }

        public Guid ModifiedBy { get; set; }

        public string Text { get; set; } = string.Empty;
    }
}
