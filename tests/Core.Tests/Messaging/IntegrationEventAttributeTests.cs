using System.Reflection;
using YAF.Core.Messaging;

namespace Core.Tests.Messaging;

public sealed class IntegrationEventAttributeTests
{
    [Fact]
    public void WireName_IsNameAndVersion()
    {
        var attribute = new IntegrationEventAttribute("conference.catalog.session-published", version: 1);

        attribute.Name.Should().Be("conference.catalog.session-published");
        attribute.Version.Should().Be(1);
        attribute.WireName.Should().Be("conference.catalog.session-published.v1");
    }

    [Theory]
    [InlineData("Conference.Catalog.SessionPublished")]
    [InlineData("conference")]
    [InlineData("conference..session-published")]
    [InlineData(".conference.session-published")]
    [InlineData("conference.session-published.")]
    [InlineData("conference.session_published")]
    [InlineData("conference.-session")]
    [InlineData("conference.session-")]
    [InlineData("conference catalog.session")]
    [InlineData("")]
    public void Constructor_NameNotLowerCaseDotted_Throws(string name)
    {
        var create = () => new IntegrationEventAttribute(name, version: 1);

        create.Should().Throw<ArgumentException>().Which.ParamName.Should().Be("name");
    }

    [Fact]
    public void Constructor_NameNull_Throws()
    {
        var create = () => new IntegrationEventAttribute(null!, version: 1);

        create.Should().Throw<ArgumentNullException>().Which.ParamName.Should().Be("name");
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void Constructor_VersionBelowOne_Throws(int version)
    {
        var create = () => new IntegrationEventAttribute("conference.catalog.session-published", version);

        create.Should().Throw<ArgumentOutOfRangeException>().Which.ParamName.Should().Be("version");
    }

    [Fact]
    public void OnParked_DefaultsToBlock()
    {
        var attribute = new IntegrationEventAttribute("conference.catalog.session-published", version: 1);

        attribute.OnParked.Should().Be(OnParked.Block);
        default(OnParked).Should().Be(OnParked.Block);
    }

    [Fact]
    public void OnParked_NamedArgument_IsKept()
    {
        var attribute = new SkippingEventV2().GetType().GetCustomAttribute<IntegrationEventAttribute>()!;

        attribute.OnParked.Should().Be(OnParked.SkipAndContinue);
        attribute.WireName.Should().Be("tests.core.skipping.v2");
    }

    [Fact]
    public void Usage_IsClassesNotInherited()
    {
        var usage = typeof(IntegrationEventAttribute).GetCustomAttribute<AttributeUsageAttribute>()!;

        usage.ValidOn.Should().Be(AttributeTargets.Class);
        usage.Inherited.Should().BeFalse();
        usage.AllowMultiple.Should().BeFalse();
        new DerivedEvent().GetType().GetCustomAttribute<IntegrationEventAttribute>().Should().BeNull();
    }

    [IntegrationEvent("tests.core.skipping", version: 2, OnParked = OnParked.SkipAndContinue)]
    private sealed record SkippingEventV2 : IIntegrationEvent;

    [IntegrationEvent("tests.core.base", version: 1)]
    private record BaseEvent : IIntegrationEvent;

    private sealed record DerivedEvent : BaseEvent;
}
