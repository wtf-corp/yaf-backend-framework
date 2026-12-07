using YAF.Core.Classification;
using YAF.Domain.Mementos;
using YAF.Domain.ValueObjects;
using YAF.Persistence.EfCore;

namespace Persistence.EfCore.Tests.Protection;

// A data-subject-owned memento with a protected member of each type the protector stores; its data class gets the storage shape of 05 §6.
internal interface IContactMemento : IAggregateMemento, IDataSubjectOwnedMemento
{
    [Searchable]
    EmailAddress Email { get; set; }

    [SensitivePersonalData(PersonalDataCategory.Health)]
    string Note { get; set; }

    [PersonalData(PersonalDataCategory.Identity)]
    byte[]? Photo { get; set; }

    [PersonalData(PersonalDataCategory.Financial)]
    Currency? Currency { get; set; }

    [PersonalData(PersonalDataCategory.Financial)]
    Percentage? Share { get; set; }
}

[MementoData]
internal sealed partial class ContactData : IContactMemento;
