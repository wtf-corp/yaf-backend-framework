using System.Reflection;
using Microsoft.Extensions.Compliance.Classification;
using YAF.Core.Classification;
using YAF.Domain.Mementos;
using YAF.Domain.ValueObjects;
using YAF.Samples.Conference.Registrations.Domain.Attendees;
using YAF.Testing;

namespace YAF.Samples.Conference.Registrations.Domain.Tests.Attendees;

public sealed class AttendeeTests
{
    private static readonly EmailAddress s_email = EmailAddress.Create("attendee-0001@example.test").Value;

    [Fact]
    public void Register_WithValidInput_CreatesAnAttendee()
    {
        var id = AttendeeId.New();

        var attendee = Attendee.Register(id, s_email, "Given-0001", "Family-0001", "Diet-0001").ShouldSucceed();

        attendee.Id.Should().Be(id);
        attendee.Email.Should().Be(s_email);
        attendee.GivenName.Should().Be("Given-0001");
        attendee.FamilyName.Should().Be("Family-0001");
        attendee.DietaryNote.Should().Be("Diet-0001");
        AggregateAssert.InvariantsHold(attendee);
    }

    [Fact]
    public void Register_BlankGivenName_Fails()
    {
        var result = Attendee.Register(AttendeeId.New(), s_email, " ", "Family-0001");

        result.ShouldFailWith(Attendee.Errors.GivenNameRequired);
    }

    [Fact]
    public void Register_BlankFamilyName_Fails()
    {
        var result = Attendee.Register(AttendeeId.New(), s_email, "Given-0001", " ");

        result.ShouldFailWith(Attendee.Errors.FamilyNameRequired);
    }

    [Fact]
    public void Register_WithoutDietaryNote_HasNone()
    {
        var attendee = Attendee.Register(AttendeeId.New(), s_email, "Given-0001", "Family-0001").ShouldSucceed();

        attendee.DietaryNote.Should().BeNull();
    }

    [Fact]
    public void Memento_RoundTrips()
    {
        var attendee = Attendee.Register(AttendeeId.New(), s_email, "Given-0001", "Family-0001", "Diet-0001").ShouldSucceed();

        MementoAssert.RoundTrips(attendee, () => new AttendeeMemento());
    }

    [Fact]
    public void Memento_ClassifiesEveryMember()
    {
        var classifications = typeof(Attendee.IMemento)
            .GetProperties()
            .ToDictionary(property => property.Name, property => ClassificationOf(property)?.GetType());

        classifications.Should().BeEquivalentTo(new Dictionary<string, Type?>
        {
            [nameof(Attendee.IMemento.Email)] = typeof(PersonalDataAttribute),
            [nameof(Attendee.IMemento.GivenName)] = typeof(PersonalDataAttribute),
            [nameof(Attendee.IMemento.FamilyName)] = typeof(PersonalDataAttribute),
            [nameof(Attendee.IMemento.DietaryNote)] = typeof(SensitivePersonalDataAttribute),
        });
    }

    [Fact]
    public void Memento_SearchesTheEmailAndKeepsOnlyTheFamilyNameInClear()
    {
        var email = typeof(Attendee.IMemento).GetProperty(nameof(Attendee.IMemento.Email))!;
        var familyName = typeof(Attendee.IMemento).GetProperty(nameof(Attendee.IMemento.FamilyName))!;
        var givenName = typeof(Attendee.IMemento).GetProperty(nameof(Attendee.IMemento.GivenName))!;
        var dietaryNote = typeof(Attendee.IMemento).GetProperty(nameof(Attendee.IMemento.DietaryNote))!;

        email.GetCustomAttribute<SearchableAttribute>().Should().NotBeNull();
        familyName.GetCustomAttribute<StoredInClearAttribute>()!.Reason.Should().Be("sorted attendee list");
        givenName.GetCustomAttribute<StoredInClearAttribute>().Should().BeNull();
        dietaryNote.GetCustomAttribute<StoredInClearAttribute>().Should().BeNull();
        dietaryNote.GetCustomAttribute<SensitivePersonalDataAttribute>()!.Category.Should().Be(PersonalDataCategory.Health);
    }

    [Fact]
    public void Attendee_IsItsOwnDataSubject()
    {
        var attendee = Attendee.Register(AttendeeId.New(), s_email, "Given-0001", "Family-0001").ShouldSucceed();
        var memento = new AttendeeMemento();

        attendee.Snapshot(memento);

        typeof(IDataSubjectOwnedMemento).IsAssignableFrom(typeof(Attendee.IMemento)).Should().BeTrue();
        memento.DataSubjectId.Should().Be(attendee.Id.Value);
    }

    // A member's own classification, or the one its type brings with it (EmailAddress is personal contact data).
    private static DataClassificationAttribute? ClassificationOf(PropertyInfo property) =>
        property.GetCustomAttribute<DataClassificationAttribute>() ?? property.PropertyType.GetCustomAttribute<DataClassificationAttribute>();
}
