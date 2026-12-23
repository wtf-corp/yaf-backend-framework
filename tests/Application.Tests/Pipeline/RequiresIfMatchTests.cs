using System.Reflection;
using YAF.Application.Pipeline;

namespace Application.Tests.Pipeline;

public sealed class RequiresIfMatchTests
{
    [Fact]
    public void Attribute_TargetsRequestTypesOnly()
    {
        var usage = typeof(RequiresIfMatchAttribute).GetCustomAttribute<AttributeUsageAttribute>();

        usage.Should().NotBeNull();
        usage!.ValidOn.Should().Be(AttributeTargets.Class);
        usage.AllowMultiple.Should().BeFalse();
        usage.Inherited.Should().BeFalse();
    }
}
