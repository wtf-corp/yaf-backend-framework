using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using YAF.Application.Configuration;
using YAF.Http;

namespace Http.Tests;

public sealed class HttpOptionsTests
{
    [Fact]
    public async Task Defaults_AreValid()
    {
        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings());
        builder.AddYafHttp();
        using var host = builder.Build();

        var start = () => host.StartAsync(TestContext.Current.CancellationToken);

        await start.Should().NotThrowAsync();
        host.Services.GetServices<YafOptionsSection>().Should().Contain(
        [
            new YafOptionsSection(typeof(HttpOptions), "Http", Reloadable: false),
            new YafOptionsSection(typeof(ProblemDetailsOptions), "Http:ProblemDetails", Reloadable: false),
        ]);
        await host.StopAsync(TestContext.Current.CancellationToken);
    }
}
