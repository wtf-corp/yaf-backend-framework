using System.Reflection;
using YAF.Testing;

namespace Testing.Tests;

public sealed class ControlAttributeTests
{
    [Fact]
    public void Control_KeepsItsId()
    {
        var control = new ControlAttribute("C-AC-1");

        control.Id.Should().Be("C-AC-1");
    }

    [Fact]
    public void Control_AllowsSeveralOnOneTest()
    {
        var method = typeof(ControlAttributeTests).GetMethod(nameof(Tagged), BindingFlags.NonPublic | BindingFlags.Static)!;

        var ids = method.GetCustomAttributes<ControlAttribute>().Select(control => control.Id);

        ids.Should().BeEquivalentTo("S1", "S3");
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    public void EmptyId_Throws(string id)
    {
        var act = () => new ControlAttribute(id);

        act.Should().Throw<ArgumentException>();
    }

    [Control("S1")]
    [Control("S3")]
    private static void Tagged()
    {
    }
}
