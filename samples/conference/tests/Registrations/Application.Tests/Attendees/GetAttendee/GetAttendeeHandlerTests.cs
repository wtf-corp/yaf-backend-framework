using System.Reflection;
using YAF.Application.Authorization;
using YAF.Samples.Conference.Registrations.Application.Attendees.GetAttendee;
using YAF.Samples.Conference.Registrations.Domain.Attendees;
using YAF.Testing;

namespace YAF.Samples.Conference.Registrations.Application.Tests.Attendees.GetAttendee;

public sealed class GetAttendeeHandlerTests
{
    private readonly InMemoryAttendeeReadModel _attendees = new();
    private readonly GetAttendeeHandler _handler;

    public GetAttendeeHandlerTests() => _handler = new GetAttendeeHandler(_attendees);

    [Fact]
    public async Task Handle_Unknown_IsNotFoundAsync()
    {
        var result = await _handler.HandleAsync(new GetAttendeeQuery(AttendeeId.New()), TestContext.Current.CancellationToken);

        result.ShouldFailWith(Attendee.Errors.NotFound);
    }

    [Fact]
    public async Task Handle_Known_ReturnsTheAttendeeAsync()
    {
        var known = new GetAttendeeResponse(AttendeeId.New(), SyntheticData.Email(1), "Given-0001", "Family-0001", "Diet-0001");
        _attendees.Add(known);

        var response = (await _handler.HandleAsync(new GetAttendeeQuery(known.Id), TestContext.Current.CancellationToken)).ShouldSucceed();

        response.Should().Be(known);
    }

    [Fact]
    public void Query_RequiresAttendeesView()
    {
        var marker = typeof(GetAttendeeQuery).GetCustomAttribute<RequiresPermissionAttribute>();

        marker.Should().NotBeNull();
        (marker!.Feature, marker.Permission).Should().Be(("attendees", "view"));
    }
}
