using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using YAF.Application;
using YAF.Application.Authorization;
using YAF.Application.Configuration;

namespace Application.Tests.Authorization;

public sealed class PrivilegeCacheOptionsTests
{
    [Fact]
    public void Options_AreReadFromConfigurationByKey()
    {
        var options = Options(new()
        {
            ["Authorization:PrivilegeCache:Lifetime"] = "00:02:00",
            ["Authorization:PrivilegeCache:StaleOnError"] = "00:00:10",
            ["Authorization:PrivilegeCache:MaxEntries"] = "500",
        });

        (options.Lifetime, options.StaleOnError, options.MaxEntries).Should().Be((TimeSpan.FromMinutes(2), TimeSpan.FromSeconds(10), 500));
    }

    [Fact]
    public void Options_WithoutConfiguration_KeepDefaults()
    {
        var options = Options(configuration: null);

        (options.Lifetime, options.StaleOnError, options.MaxEntries).Should().Be((TimeSpan.FromSeconds(60), TimeSpan.FromSeconds(30), 10_000));
    }

    [Fact]
    public async Task Defaults_AreValid()
    {
        var builder = Host.CreateEmptyApplicationBuilder(settings: null);
        builder.Services.AddYafApplication(_ => { });
        using var host = builder.Build();

        var start = () => host.StartAsync(TestContext.Current.CancellationToken);

        await start.Should().NotThrowAsync();
        host.Services.GetServices<YafOptionsSection>().Should().Contain(
        [
            new YafOptionsSection(typeof(PrivilegeCacheOptions), "Authorization:PrivilegeCache", Reloadable: false),
            new YafOptionsSection(typeof(StepUpOptions), "Auth:StepUp", Reloadable: false),
        ]);
        await host.StopAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Lifetime_ThatDoesNotParse_FailsStartupNamingTheKey()
    {
        var builder = Host.CreateEmptyApplicationBuilder(settings: null);
        builder.Configuration.AddInMemoryCollection([KeyValuePair.Create<string, string?>("Authorization:PrivilegeCache:Lifetime", "soon")]);
        builder.Services.AddYafApplication(_ => { });
        using var host = builder.Build();

        var start = () => host.StartAsync(TestContext.Current.CancellationToken);

        (await start.Should().ThrowAsync<OptionsValidationException>()).WithMessage("*Authorization:PrivilegeCache:Lifetime*");
    }

    private static PrivilegeCacheOptions Options(Dictionary<string, string?>? configuration)
    {
        var services = new ServiceCollection();
        if (configuration is not null)
        {
            services.AddSingleton<IConfiguration>(new ConfigurationBuilder().AddInMemoryCollection(configuration).Build());
        }

        services.AddYafApplication(_ => { });
        using var provider = services.BuildServiceProvider();
        return provider.GetRequiredService<IOptions<PrivilegeCacheOptions>>().Value;
    }
}
