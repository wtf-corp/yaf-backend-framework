using System.Reflection;
using YAF.Application.Authorization;
using YAF.Samples.Conference.Catalog.Application.Sessions.CreateSession;
using YAF.Samples.Conference.Catalog.Application.Sessions.GetSession;

namespace YAF.Samples.Conference.Catalog.Application.Tests.Authorization;

public sealed class RequestMarkerTests
{
    [Fact]
    public void CreateSession_RequiresSessionsManage()
    {
        var marker = typeof(CreateSessionCommand).GetCustomAttribute<RequiresPermissionAttribute>();

        marker.Should().NotBeNull();
        (marker!.Feature, marker.Permission).Should().Be(("sessions", "manage"));
    }

    [Fact]
    public void GetSession_RequiresSessionsView()
    {
        var marker = typeof(GetSessionQuery).GetCustomAttribute<RequiresPermissionAttribute>();

        marker.Should().NotBeNull();
        (marker!.Feature, marker.Permission).Should().Be(("sessions", "view"));
    }
}
