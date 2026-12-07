using System.Reflection;
using YAF.Core.Classification;
using YAF.Domain.Mementos;
using YAF.Domain.ValueObjects;
using YAF.Samples.Conference.Catalog.Domain.Sessions;
using YAF.Testing;

namespace YAF.Samples.Conference.Catalog.Domain.Tests.Sessions;

public sealed class SpeakerTests
{
    private static readonly EmailAddress s_email = EmailAddress.Create("speaker-0001@example.test").Value;

    [Fact]
    public void Create_KeepsEmailAndNames()
    {
        var id = SpeakerId.New();

        var speaker = Speaker.Create(id, s_email, "Given-0001", "Family-0001");

        speaker.Id.Should().Be(id);
        speaker.Email.Should().Be(s_email);
        speaker.GivenName.Should().Be("Given-0001");
        speaker.FamilyName.Should().Be("Family-0001");
    }

    [Fact]
    public void Memento_RoundTrips()
    {
        var speaker = Speaker.Create(SpeakerId.New(), s_email, "Given-0001", "Family-0001");

        MementoAssert.RoundTrips(speaker, () => new SpeakerMemento());
    }

    [Fact]
    public void Memento_IsDataSubjectOwnedWithTheSpeakerAsSubject()
    {
        var speaker = Speaker.Create(SpeakerId.New(), s_email, "Given-0001", "Family-0001");
        var memento = new SpeakerMemento();

        speaker.Snapshot(memento);

        typeof(IDataSubjectOwnedMemento).IsAssignableFrom(typeof(Speaker.IMemento)).Should().BeTrue();
        memento.DataSubjectId.Should().Be(speaker.Id.Value);
    }

    [Fact]
    public void Memento_SearchesTheEmailAndKeepsTheFamilyNameInClear()
    {
        var email = typeof(Speaker.IMemento).GetProperty(nameof(Speaker.IMemento.Email))!;
        var familyName = typeof(Speaker.IMemento).GetProperty(nameof(Speaker.IMemento.FamilyName))!;
        var givenName = typeof(Speaker.IMemento).GetProperty(nameof(Speaker.IMemento.GivenName))!;

        email.GetCustomAttribute<SearchableAttribute>().Should().NotBeNull();
        familyName.GetCustomAttribute<PersonalDataAttribute>().Should().NotBeNull();
        familyName.GetCustomAttribute<StoredInClearAttribute>()!.Reason.Should().Be("sorted speaker list");
        givenName.GetCustomAttribute<PersonalDataAttribute>().Should().NotBeNull();
        givenName.GetCustomAttribute<StoredInClearAttribute>().Should().BeNull();
    }
}
