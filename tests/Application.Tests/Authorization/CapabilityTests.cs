using Microsoft.Extensions.DependencyInjection;
using YAF.Application;
using YAF.Application.Authorization;

namespace Application.Tests.Authorization;

public sealed class CapabilityTests
{
    [Fact]
    public void AddCapabilities_ListsTheCataloguesFeatures()
    {
        var capabilities = Build(app => app.AddCapabilities<TestCatalog>());

        capabilities.Features.Select(feature => feature.Name).Should().Equal("yaf", "sessions", "rooms");
    }

    [Fact]
    public void AddCapabilities_SameCatalogueTwice_ListsItOnce()
    {
        var capabilities = Build(app => app.AddCapabilities<TestCatalog>().AddCapabilities<TestCatalog>());

        capabilities.Features.Select(feature => feature.Name).Should().Equal("yaf", "sessions", "rooms");
    }

    [Fact]
    public void Find_KnownPair_ReturnsThePermission()
    {
        var capabilities = Build(app => app.AddCapabilities<TestCatalog>());

        var permission = capabilities.Find("sessions", "manage");

        permission.Should().BeSameAs(TestCatalog.Sessions["manage"]);
        permission!.Feature.Should().Be("sessions");
    }

    [Fact]
    public void Find_UnknownPair_ReturnsNull()
    {
        var capabilities = Build(app => app.AddCapabilities<TestCatalog>());

        capabilities.Find("rooms", "manage").Should().BeNull();
    }

    [Fact]
    public void Find_Privileged_IsFlagged()
    {
        var capabilities = Build(app => app.AddCapabilities<TestCatalog>());

        capabilities.Find("sessions", "publish")!.Privileged.Should().BeTrue();
        capabilities.Find("sessions", "view")!.Privileged.Should().BeFalse();
    }

    [Fact]
    public void DuplicateFeature_FailsAtStartup()
    {
        var add = () => new ServiceCollection().AddYafApplication(app => app.AddCapabilities<DuplicateCatalog>());

        add.Should().Throw<InvalidOperationException>().WithMessage("*sessions*rooms*view*");
    }

    [Fact]
    public void DuplicateFeature_AcrossCatalogues_FailsAtStartup()
    {
        var add = () => new ServiceCollection().AddYafApplication(app => app.AddCapabilities<TestCatalog>().AddCapabilities<SecondCatalog>());

        add.Should().Throw<InvalidOperationException>().WithMessage($"*{nameof(SecondCatalog)}*sessions*");
    }

    [Fact]
    public void InvalidName_FailsAtStartup()
    {
        var add = () => new ServiceCollection().AddYafApplication(app => app.AddCapabilities<InvalidNameCatalog>());

        add.Should().Throw<InvalidOperationException>().WithMessage("*Sessions*view!*");
    }

    [Fact]
    public void CrossTenant_IsAlwaysRegistered()
    {
        var capabilities = Build(_ => { });

        var crossTenant = capabilities.Find("yaf", "cross-tenant");

        crossTenant.Should().NotBeNull();
        crossTenant!.Privileged.Should().BeTrue();
    }

    private static ICapabilityProvider Build(Action<YafApplicationBuilder> configure)
    {
        var provider = new ServiceCollection().AddYafApplication(configure).BuildServiceProvider();
        return provider.GetRequiredService<ICapabilityProvider>();
    }

    private abstract class TestCatalog : ICapabilityCatalog
    {
        public static readonly Feature Sessions = Feature.Define("sessions",
            Permission.Define("view"), Permission.Define("manage"), Permission.Define("publish", privileged: true));

        public static readonly Feature Rooms = Feature.Define("rooms", Permission.Define("view.all"));
    }

    private abstract class SecondCatalog : ICapabilityCatalog
    {
        public static readonly Feature Sessions = Feature.Define("sessions", Permission.Define("view"));
    }

    private abstract class DuplicateCatalog : ICapabilityCatalog
    {
        public static readonly Feature Sessions = Feature.Define("sessions", Permission.Define("view"));

        public static readonly Feature SessionsAgain = Feature.Define("sessions", Permission.Define("manage"));

        public static readonly Feature Rooms = Feature.Define("rooms", Permission.Define("view"), Permission.Define("view"));
    }

    private abstract class InvalidNameCatalog : ICapabilityCatalog
    {
        public static readonly Feature Sessions = Feature.Define("Sessions", Permission.Define("view"));

        public static readonly Feature Rooms = Feature.Define("rooms", Permission.Define("view!"));
    }
}
