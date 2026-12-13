using Aspire.Hosting;
using Aspire.Hosting.ApplicationModel;
using YAF.Aspire.Hosting;

namespace Aspire.Hosting.Tests;

// 14 §1 (AddYafRabbitMq); ADR-0019 decision 8; plan 0028, T11. The app model is read from the builder, never built or run, so no
// orchestrator, container or AppHost metadata is needed (research §3).
public sealed class YafRabbitMqBuilderExtensionsTests
{
    [Fact]
    public void AddYafRabbitMq_AddsARabbitMqServerOfThatName()
    {
        var builder = DistributedApplication.CreateBuilder();

        builder.AddYafRabbitMq("rabbit");

        builder.Resources.OfType<RabbitMQServerResource>().Should().ContainSingle()
            .Which.Name.Should().Be("rabbit");
    }

    [Fact]
    public void AddYafRabbitMq_FixesTheImageTag()
    {
        var builder = DistributedApplication.CreateBuilder();

        var rabbit = builder.AddYafRabbitMq("rabbit");

        rabbit.Resource.Annotations.OfType<ContainerImageAnnotation>().Should().ContainSingle()
            .Which.Tag.Should().Be("4.4");
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    public void AddYafRabbitMq_BlankName_Throws(string name)
    {
        var builder = DistributedApplication.CreateBuilder();

        var act = () => builder.AddYafRabbitMq(name);

        act.Should().Throw<ArgumentException>().WithParameterName(nameof(name));
    }
}
