using System.Reflection;
using YAF.Application.Authorization;

namespace Application.Tests.Authorization;

public sealed class MarkerTests
{
    private static readonly Type[] s_markers =
    [
        typeof(RequiresPermissionAttribute),
        typeof(UserScopedAttribute),
        typeof(AllowAnonymousRequestAttribute),
        typeof(SystemOnlyAttribute),
    ];

    [Fact]
    public void RequiresPermission_KeepsFeatureAndPermission()
    {
        var marker = typeof(ManageSessions).GetCustomAttribute<RequiresPermissionAttribute>();

        marker.Should().NotBeNull();
        marker!.Feature.Should().Be("sessions");
        marker.Permission.Should().Be("manage");
    }

    [Fact]
    public void Markers_ApplyToClassesOnly()
    {
        foreach (var marker in s_markers)
        {
            var usage = marker.GetCustomAttribute<AttributeUsageAttribute>();

            marker.IsSealed.Should().BeTrue(marker.Name);
            usage.Should().NotBeNull(marker.Name);
            usage!.ValidOn.Should().Be(AttributeTargets.Class, marker.Name);
            usage.AllowMultiple.Should().BeFalse(marker.Name);
        }
    }

    [Fact]
    public void Markers_AreNotInherited()
    {
        foreach (var marker in s_markers)
        {
            marker.GetCustomAttribute<AttributeUsageAttribute>()!.Inherited.Should().BeFalse(marker.Name);
        }

        typeof(DerivedFromManageSessions).GetCustomAttribute<RequiresPermissionAttribute>(inherit: true).Should().BeNull();
    }

    [RequiresPermission("sessions", "manage")]
    private abstract class ManageSessions;

    private abstract class DerivedFromManageSessions : ManageSessions;
}
