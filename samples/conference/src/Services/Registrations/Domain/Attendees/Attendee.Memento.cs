using YAF.Core;
using YAF.Core.Classification;
using YAF.Domain.Mementos;
using YAF.Domain.ValueObjects;

namespace YAF.Samples.Conference.Registrations.Domain.Attendees;

public sealed partial class Attendee
{
    /// <summary>
    /// The stored state of an attendee, implemented by the data class of the service's infrastructure. The attendee is the data subject
    /// of its personal members, which are encrypted with the attendee's key unless a member is stored in clear.
    /// </summary>
    public interface IMemento : IAggregateMemento, IDataSubjectOwnedMemento
    {
        /// <summary>Gets or sets the email address: personal contact data by its type, found by equality through its keyed hash.</summary>
        [Searchable]
        EmailAddress Email { get; set; }

        /// <summary>Gets or sets the given name.</summary>
        [PersonalData(PersonalDataCategory.Identity)]
        string GivenName { get; set; }

        /// <summary>Gets or sets the family name, kept in clear because the store sorts the list of attendees by it.</summary>
        [PersonalData(PersonalDataCategory.Identity)]
        [StoredInClear("sorted attendee list")]
        string FamilyName { get; set; }

        /// <summary>Gets or sets what the attendee says about their diet, or <see langword="null"/>: it may reveal health data.</summary>
        [SensitivePersonalData(PersonalDataCategory.Health)]
        string? DietaryNote { get; set; }
    }

    /// <inheritdoc />
    protected override void SnapshotCore(IMemento memento)
    {
        Guard.NotNull(memento);
        memento.DataSubjectId = Id.Value;
        memento.Email = Email;
        memento.GivenName = GivenName;
        memento.FamilyName = FamilyName;
        memento.DietaryNote = DietaryNote;
    }

    /// <inheritdoc />
    protected override void RestoreCore(IMemento memento)
    {
        Guard.NotNull(memento);
        Email = memento.Email;
        GivenName = memento.GivenName;
        FamilyName = memento.FamilyName;
        DietaryNote = memento.DietaryNote;
    }
}
