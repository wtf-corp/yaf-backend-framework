using YAF.Core;
using YAF.Core.Classification;
using YAF.Domain.Mementos;
using YAF.Domain.ValueObjects;

namespace YAF.Samples.Conference.Catalog.Domain.Sessions;

public sealed partial class Speaker
{
    /// <summary>
    /// The stored state of a speaker, implemented by the data class of the service's infrastructure. The speaker is the data subject of
    /// its personal members, which are encrypted with the speaker's key unless a member is stored in clear.
    /// </summary>
    public interface IMemento : IOwnedEntityMemento, IDataSubjectOwnedMemento
    {
        /// <summary>Gets or sets the email address: personal contact data by its type, found by equality through its keyed hash.</summary>
        [Searchable]
        EmailAddress Email { get; set; }

        /// <summary>Gets or sets the given name.</summary>
        [PersonalData(PersonalDataCategory.Identity)]
        string GivenName { get; set; }

        /// <summary>Gets or sets the family name, kept in clear because the store sorts the speakers of a session by it.</summary>
        [PersonalData(PersonalDataCategory.Identity)]
        [StoredInClear("sorted speaker list")]
        string FamilyName { get; set; }
    }

    /// <inheritdoc />
    protected override void SnapshotCore(IMemento memento)
    {
        Guard.NotNull(memento);
        memento.DataSubjectId = Id.Value;
        memento.Email = Email;
        memento.GivenName = GivenName;
        memento.FamilyName = FamilyName;
    }

    /// <inheritdoc />
    protected override void RestoreCore(IMemento memento)
    {
        Guard.NotNull(memento);
        Email = memento.Email;
        GivenName = memento.GivenName;
        FamilyName = memento.FamilyName;
    }
}
