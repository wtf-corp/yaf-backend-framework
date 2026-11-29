using YAF.Domain.Mementos;

namespace Testing.Tests.Fixtures;

// Declares the memento of the child entities of a Showcase.
internal static class Exhibit
{
    internal interface IMemento : IOwnedEntityMemento
    {
        int Number { get; set; }
    }
}
