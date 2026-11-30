using System.Reflection;
using YAF.Domain.ValueObjects;
using YAF.Testing;

namespace Persistence.EfCore.PostgreSql.Tests.Fixtures;

// The test model covers every member type of 02 §5, each also in its nullable form, so the store tests exercise every mapping of 05 §1.
public sealed class CourseTests
{
    [Fact]
    public void TestModel_HasEveryAllowedMemberType()
    {
        var nullability = new NullabilityInfoContext();

        var members = typeof(Course.IMemento).GetProperties().Select(member => (
            Type: Nullable.GetUnderlyingType(member.PropertyType) ?? member.PropertyType,
            Nullable: nullability.Create(member).ReadState == NullabilityState.Nullable));

        members.Should().Contain(
        [
            (typeof(string), false), (typeof(int), false), (typeof(int), true), (typeof(TrackId), false), (typeof(TrackId), true),
            (typeof(CourseStatus), false), (typeof(CourseStatus), true), (typeof(CourseFormat), false), (typeof(CourseFormat), true),
            (typeof(Currency), false), (typeof(Currency), true), (typeof(EmailAddress), false), (typeof(EmailAddress), true),
            (typeof(Percentage), false), (typeof(Percentage), true), (typeof(Money), false), (typeof(Money), true),
            (typeof(Period), false), (typeof(Period), true), (typeof(DateRange), false), (typeof(DateRange), true),
            (typeof(IList<Lesson.IMemento>), false),
        ]);
    }

    [Fact]
    public void Memento_RoundTripsThroughTheDataClass() => MementoAssert.RoundTrips<CourseData>();
}
