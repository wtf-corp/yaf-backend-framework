using YAF.Core.Classification;
using YAF.Domain.Mementos;

namespace Testing.Tests.Fixtures;

// Declares a memento with protected members for FieldIdAssertTests and fields.approved.txt (05 §6): a searchable one with its default id,
// one renamed from Phone whose recorded id is pinned, and a secret one declared last, so that the order of the members is not the order of
// the ids.
internal static class ProtectedExhibit
{
    [NoDataSubject("the contact belongs to the exhibiting company")]
    internal interface IMemento : IAggregateMemento
    {
        string Title { get; set; }

        [PersonalData(PersonalDataCategory.Contact)]
        [Searchable]
        string Email { get; set; }

        [PersonalData(PersonalDataCategory.Contact)]
        [FieldId("ProtectedExhibit.IMemento.Phone")]
        string? Telephone { get; set; }

        [SecretData]
        string? AccessCode { get; set; }
    }
}
