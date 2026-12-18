using System.Reflection;
using YAF.Application.Authorization;
using YAF.Samples.Conference.Registrations.Application.Registrations.GetRegistration;
using YAF.Samples.Conference.Registrations.Domain.Attendees;
using YAF.Samples.Conference.Registrations.Domain.Registrations;
using YAF.Testing;

namespace YAF.Samples.Conference.Registrations.Application.Tests.Registrations.GetRegistration;

public sealed class GetRegistrationHandlerTests
{
    private readonly InMemoryRegistrationReadModel _registrations = new();
    private readonly GetRegistrationHandler _handler;

    public GetRegistrationHandlerTests() => _handler = new GetRegistrationHandler(_registrations);

    [Fact]
    public async Task Handle_Unknown_IsNotFoundAsync()
    {
        var result = await _handler.HandleAsync(new GetRegistrationQuery(RegistrationId.New()), TestContext.Current.CancellationToken);

        result.ShouldFailWith(Registration.Errors.NotFound);
    }

    [Fact]
    public async Task Handle_Known_ReturnsTheRegistrationAsync()
    {
        var known = new GetRegistrationResponse(
            RegistrationId.New(), AttendeeId.New(), SessionId.New(), RegistrationStatus.Rejected, "catalog.session.seat_limit_reached");
        _registrations.Add(known);

        var response = (await _handler.HandleAsync(new GetRegistrationQuery(known.Id), TestContext.Current.CancellationToken)).ShouldSucceed();

        response.Should().Be(known);
    }

    [Fact]
    public void Query_RequiresRegistrationsView()
    {
        var marker = typeof(GetRegistrationQuery).GetCustomAttribute<RequiresPermissionAttribute>();

        marker.Should().NotBeNull();
        (marker!.Feature, marker.Permission).Should().Be(("registrations", "view"));
    }
}
