using YAF.Domain.Mementos;

namespace Testing.Tests.Fixtures;

// Declares a memento with a member of a type that MementoValueFiller does not fill.
internal static class Unfillable
{
    internal interface IMemento : IAggregateMemento
    {
        Uri Website { get; set; }
    }
}
