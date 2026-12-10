using System.Reflection;
using YAF.Application;
using YAF.Application.Authorization;
using YAF.Samples.Conference.Registrations.Application.Attendees.RegisterAttendee;

namespace YAF.Samples.Conference.Registrations.Application.Tests.Authorization;

public sealed class RequestMarkerTests
{
    private static readonly Type[] s_markers =
        [typeof(RequiresPermissionAttribute), typeof(UserScopedAttribute), typeof(AllowAnonymousRequestAttribute), typeof(SystemOnlyAttribute)];

    [Fact]
    public void EveryRequest_HasOneMarker()
    {
        var requests = typeof(RegisterAttendeeCommand).Assembly.GetTypes()
            .Where(type => type.GetInterfaces().Any(contract => contract.IsGenericType && contract.GetGenericTypeDefinition() == typeof(IRequest<>)));

        requests.Should().NotBeEmpty()
            .And.OnlyContain(request => s_markers.Count(marker => request.IsDefined(marker, false)) == 1);
    }

    [Fact]
    public void RegisterAttendee_RequiresAttendeesManage()
    {
        var marker = typeof(RegisterAttendeeCommand).GetCustomAttribute<RequiresPermissionAttribute>();

        marker.Should().NotBeNull();
        (marker!.Feature, marker.Permission).Should().Be(("attendees", "manage"));
    }
}
