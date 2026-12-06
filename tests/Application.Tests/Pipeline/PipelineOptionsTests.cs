using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using YAF.Application;
using YAF.Application.Configuration;
using YAF.Application.Pipeline;

namespace Application.Tests.Pipeline;

public sealed class PipelineOptionsTests
{
    [Fact]
    public async Task Defaults_AreValidAndHaveNoDefaultTimeout()
    {
        using var host = Build(configuration: []);

        await host.StartAsync(TestContext.Current.CancellationToken);

        host.Services.GetRequiredService<IOptions<PipelineOptions>>().Value.DefaultTimeout.Should().BeNull();
        host.Services.GetServices<YafOptionsSection>().Should().Contain(new YafOptionsSection(typeof(PipelineOptions), "Yaf:Pipeline", Reloadable: false));
        await host.StopAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public void DefaultTimeout_IsReadFromItsKey()
    {
        using var host = Build(configuration: [KeyValuePair.Create<string, string?>("Yaf:Pipeline:DefaultTimeout", "00:00:30")]);

        host.Services.GetRequiredService<IOptions<PipelineOptions>>().Value.DefaultTimeout.Should().Be(TimeSpan.FromSeconds(30));
    }

    [Theory]
    [InlineData("00:00:00")]
    [InlineData("-00:00:05")]
    [InlineData("50.00:00:00")]
    public async Task DefaultTimeoutNotPositive_FailsNamingTheKey(string value)
    {
        using var host = Build(configuration: [KeyValuePair.Create<string, string?>("Yaf:Pipeline:DefaultTimeout", value)]);

        var start = () => host.StartAsync(TestContext.Current.CancellationToken);

        (await start.Should().ThrowAsync<OptionsValidationException>()).WithMessage("*Yaf:Pipeline:DefaultTimeout*");
    }

    private static IHost Build(KeyValuePair<string, string?>[] configuration)
    {
        var builder = Host.CreateEmptyApplicationBuilder(settings: null);
        builder.Configuration.AddInMemoryCollection(configuration);
        builder.Services.AddYafApplication(_ => { });
        return builder.Build();
    }
}
