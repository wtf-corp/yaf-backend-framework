using YAF.Core.Classification;
using YAF.Domain;
using YAF.Domain.Mementos;

namespace Persistence.EfCore.PostgreSql.Tests.Fixtures;

// The child entity of a course.
internal sealed class Lesson : Entity<LessonId, Lesson, Lesson.IMemento>, IOriginator<Lesson, Lesson.IMemento>
{
    private string _topic = string.Empty;

    private Lesson(LessonId id)
        : base(id)
    {
    }

    internal interface IMemento : IOwnedEntityMemento
    {
        [PublicData]
        string Topic { get; set; }
    }

    public static Lesson Create(LessonId id, string topic) => new(id) { _topic = topic };

    public static Lesson Restore(IMemento memento)
    {
        var lesson = new Lesson(LessonId.From(memento.Id));
        lesson.RestoreFrom(memento);
        return lesson;
    }

    public void Rename(string topic) => _topic = topic;

    protected override void SnapshotCore(IMemento memento) => memento.Topic = _topic;

    protected override void RestoreCore(IMemento memento) => _topic = memento.Topic;
}
