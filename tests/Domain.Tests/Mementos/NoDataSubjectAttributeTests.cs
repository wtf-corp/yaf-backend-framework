using System.Reflection;
using YAF.Domain.Mementos;

namespace Domain.Tests.Mementos;

// 02 §11, row "Data subject": a memento with personal data that names no data subject says why, with [NoDataSubject("reason")].
public sealed class NoDataSubjectAttributeTests
{
    [Fact]
    public void Constructor_KeepsTheReason()
    {
        var attribute = new NoDataSubjectAttribute("contact of a company, not of a person");

        attribute.Reason.Should().Be("contact of a company, not of a person");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Constructor_BlankReason_Throws(string? reason)
    {
        var act = () => new NoDataSubjectAttribute(reason!);

        act.Should().Throw<ArgumentException>().Which.ParamName.Should().Be("reason");
    }

    [Fact]
    public void Usage_IsInterfacesOnly()
    {
        var usage = typeof(NoDataSubjectAttribute).GetCustomAttribute<AttributeUsageAttribute>()!;

        usage.ValidOn.Should().Be(AttributeTargets.Interface);
        usage.AllowMultiple.Should().BeFalse();
    }
}
