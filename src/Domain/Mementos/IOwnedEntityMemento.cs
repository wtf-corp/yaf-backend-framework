namespace YAF.Domain.Mementos;

/// <summary>
/// The base contract of a child entity's memento: its id and the stamps of its creation and last modification. It declares no tenant
/// member and no version: its row carries the aggregate's tenant, which persistence fills, and the aggregate's version covers it.
/// </summary>
/// <remarks>The domain fills <see cref="IEntityMemento.Id"/>; persistence fills the stamps.</remarks>
public interface IOwnedEntityMemento : IEntityMemento, IStampedMemento;
