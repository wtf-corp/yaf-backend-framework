using Microsoft.Extensions.DependencyInjection;
using YAF.Application.Authorization;
using YAF.Samples.Conference.Catalog.Application.Authorization;

namespace YAF.Samples.Conference.Catalog.Application.Tests.Authorization;

public sealed class CapabilitiesTests
{
    [Fact]
    public void Catalogue_DeclaresSessionsWithAPrivilegedPublish()
    {
        Capabilities.Sessions.Name.Should().Be("sessions");
        Capabilities.Sessions.All.Select(permission => (permission.Name, permission.Privileged))
            .Should().Equal(("view", false), ("manage", false), ("publish", true), ("cancel", false));
    }

    [Fact]
    public void Module_RegistersTheCatalogue()
    {
        var builder = new FakeHostApplicationBuilder();

        builder.AddCatalogApplication();

        var capabilities = builder.Services.Should()
            .ContainSingle(descriptor => descriptor.ServiceType == typeof(ICapabilityProvider))
            .Which.ImplementationInstance.Should().BeAssignableTo<ICapabilityProvider>().Subject;
        capabilities.Features.Should().Contain(Capabilities.Sessions);
        capabilities.Find("sessions", "publish").Should().BeSameAs(Capabilities.Sessions["publish"]);
    }
}
