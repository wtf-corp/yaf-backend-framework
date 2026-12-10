using System.Reflection;
using YAF.Application.Authorization;
using YAF.Samples.Conference.Registrations.Application.Attendees.GetAttendee;
using YAF.Samples.Conference.Registrations.Application.Attendees.ListAttendees;
using YAF.Samples.Conference.Registrations.Domain.Attendees;
using YAF.Testing;

namespace YAF.Samples.Conference.Registrations.Application.Tests.Attendees.ListAttendees;

public sealed class ListAttendeesHandlerTests
{
    private readonly InMemoryAttendeeReadModel _attendees = new();
    private readonly ListAttendeesHandler _handler;

    public ListAttendeesHandlerTests() => _handler = new ListAttendeesHandler(_attendees);

    [Fact]
    public async Task Handle_ReturnsAPageSortedByFamilyNameAsync()
    {
        AddAttendees("Lovelace", "Babbage", "Hopper");

        var first = (await _handler.HandleAsync(new ListAttendeesQuery(0, 2), TestContext.Current.CancellationToken)).ShouldSucceed();
        var last = (await _handler.HandleAsync(new ListAttendeesQuery(2, 2), TestContext.Current.CancellationToken)).ShouldSucceed();

        first.Items.Select(attendee => attendee.FamilyName).Should().Equal("Babbage", "Hopper");
        first.HasMore.Should().BeTrue();
        last.Items.Select(attendee => attendee.FamilyName).Should().Equal("Lovelace");
        last.HasMore.Should().BeFalse();
    }

    [Theory]
    [InlineData(-5, 0, 0, 1)]
    [InlineData(0, 1000, 0, ListAttendeesQuery.MaxLimit)]
    public async Task Handle_OutOfRangePaging_IsClampedAsync(int offset, int limit, int expectedFirst, int expectedCount)
    {
        AddAttendees([.. Enumerable.Range(0, ListAttendeesQuery.MaxLimit + 1).Select(index => $"Family{index:D3}")]);

        var response = (await _handler.HandleAsync(new ListAttendeesQuery(offset, limit), TestContext.Current.CancellationToken))
            .ShouldSucceed();

        response.Items.Should().HaveCount(expectedCount);
        response.Items[0].FamilyName.Should().Be($"Family{expectedFirst:D3}");
        response.HasMore.Should().BeTrue();
    }

    [Fact]
    public void Query_RequiresAttendeesView()
    {
        var marker = typeof(ListAttendeesQuery).GetCustomAttribute<RequiresPermissionAttribute>();

        marker.Should().NotBeNull();
        (marker!.Feature, marker.Permission).Should().Be(("attendees", "view"));
    }

    private void AddAttendees(params string[] familyNames)
    {
        for (var index = 0; index < familyNames.Length; index++)
        {
            _attendees.Add(new GetAttendeeResponse(AttendeeId.New(), SyntheticData.Email(index + 1), $"Given-{index:D4}", familyNames[index], null));
        }
    }
}
