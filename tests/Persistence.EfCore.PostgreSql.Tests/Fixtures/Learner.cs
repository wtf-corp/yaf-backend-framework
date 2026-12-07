using YAF.Core.Classification;
using YAF.Domain;
using YAF.Domain.Mementos;
using YAF.Domain.ValueObjects;

namespace Persistence.EfCore.PostgreSql.Tests.Fixtures;

// The aggregate of the test model with protected members (05 §6). The learner is the data subject of its personal data: the email and the
// accommodation are encrypted with the learner's key, the recovery code with the key ring, and the family name is stored in clear.
internal sealed class Learner : AggregateRoot<LearnerId, Learner, Learner.IMemento>, IOriginator<Learner, Learner.IMemento>
{
    private EmailAddress _email = null!;
    private string _familyName = string.Empty;
    private string? _accommodation;
    private string _recoveryCode = string.Empty;

    private Learner(LearnerId id)
        : base(id)
    {
    }

    internal interface IMemento : IAggregateMemento, IDataSubjectOwnedMemento
    {
        [Searchable]
        EmailAddress Email { get; set; }

        [PersonalData(PersonalDataCategory.Identity)]
        [StoredInClear("the test model sorts and filters learners by family name")]
        string FamilyName { get; set; }

        [SensitivePersonalData(PersonalDataCategory.Health)]
        string? Accommodation { get; set; }

        [SecretData]
        string RecoveryCode { get; set; }
    }

    public static Learner Create(LearnerId id, EmailAddress email, string familyName, string? accommodation, string recoveryCode)
        => new(id) { _email = email, _familyName = familyName, _accommodation = accommodation, _recoveryCode = recoveryCode };

    public static Learner Restore(IMemento memento)
    {
        var learner = new Learner(LearnerId.From(memento.Id));
        learner.RestoreFrom(memento);
        return learner;
    }

    protected override void SnapshotCore(IMemento memento)
    {
        memento.DataSubjectId = Id.Value;
        memento.Email = _email;
        memento.FamilyName = _familyName;
        memento.Accommodation = _accommodation;
        memento.RecoveryCode = _recoveryCode;
    }

    protected override void RestoreCore(IMemento memento)
    {
        _email = memento.Email;
        _familyName = memento.FamilyName;
        _accommodation = memento.Accommodation;
        _recoveryCode = memento.RecoveryCode;
    }
}
