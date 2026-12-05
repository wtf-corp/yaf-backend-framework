using System.ComponentModel.DataAnnotations;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using YAF.Application.Configuration;

namespace Application.Tests.Configuration;

// ADR-0038; plan 0020, T5. Only the helper's reflection and the container create the fixtures below, which CA1812 does not see; the tests
// create them, which shows the analyzer that they are used.
public sealed class YafOptionsTests
{
    private const string Section = "Sample";

    // The default port is valid, so the start can fail only on the value the section binds.
    [Fact]
    public async Task AddYafOptions_BindsTheSectionAndValidatesOnStart()
    {
        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings());
        builder.Configuration.AddInMemoryCollection([new KeyValuePair<string, string?>("Sample:Port", "0")]);
        builder.Services.AddYafOptions<SampleOptions>(Section);
        using var host = builder.Build();

        var start = () => host.StartAsync(TestContext.Current.CancellationToken);

        (await start.Should().ThrowAsync<OptionsValidationException>()).Which.OptionsType.Should().Be<SampleOptions>();
    }

    [Fact]
    public void AddYafOptions_NoGeneratedValidator_ThrowsNamingTheType()
    {
        var services = new ServiceCollection();
        var options = new UnvalidatedOptions().GetType();

        var add = () => services.AddYafOptions<UnvalidatedOptions>(Section);

        add.Should().Throw<InvalidOperationException>().WithMessage($"*{options.FullName}*");
    }

    [Fact]
    public void AddYafOptions_TwoGeneratedValidators_Throws()
    {
        var services = new ServiceCollection();
        Type[] types =
            [new TwiceValidatedOptions().GetType(), new TwiceValidatedOptionsOtherValidator().GetType(), new TwiceValidatedOptionsValidator().GetType()];

        var add = () => services.AddYafOptions<TwiceValidatedOptions>(Section);

        add.Should().Throw<InvalidOperationException>().WithMessage($"*{types[0].FullName}*{types[1].FullName}*{types[2].FullName}*");
    }

    [Fact]
    public void AddYafOptions_Twice_RegistersOnce()
    {
        var services = new ServiceCollection();

        services.AddYafOptions<SampleOptions>(Section);
        services.AddYafOptions<SampleOptions>(Section);

        services.Count(descriptor => descriptor.ServiceType == typeof(YafOptionsSection)).Should().Be(1);
        services.Where(descriptor => descriptor.ServiceType == typeof(IValidateOptions<SampleOptions>))
            .Select(descriptor => descriptor.ImplementationType).Should().Equal(new SampleOptionsValidator().GetType());
    }

    [Fact]
    public void AddYafOptions_RecordsTheSection()
    {
        using var provider = new ServiceCollection().AddYafOptions<SampleOptions>(Section).Services.BuildServiceProvider();

        var sections = provider.GetServices<YafOptionsSection>();

        sections.Should().Equal(new YafOptionsSection(typeof(SampleOptions), Section, Reloadable: false));
    }

    [Fact]
    public void AddYafOptions_NoConfigurationRegistered_DefaultsStand()
    {
        using var provider = new ServiceCollection().AddYafOptions<SampleOptions>(Section).Services.BuildServiceProvider();

        var options = provider.GetRequiredService<IOptions<SampleOptions>>().Value;

        options.Port.Should().Be(new SampleOptions().Port);
    }

    [Fact]
    public void AddYafOptions_Reloadable_IsRecordedInTheSection()
    {
        using var provider = new ServiceCollection().AddYafOptions<SampleOptions>(Section, reloadable: true).Services.BuildServiceProvider();

        var sections = provider.GetServices<YafOptionsSection>();

        sections.Should().Equal(new YafOptionsSection(typeof(SampleOptions), Section, Reloadable: true));
    }
}

internal sealed class SampleOptions
{
    [Range(1, 65535)]
    public int Port { get; set; } = 8080;
}

[OptionsValidator]
internal sealed partial class SampleOptionsValidator : IValidateOptions<SampleOptions>;

internal sealed class UnvalidatedOptions
{
    public int Port { get; set; }
}

internal sealed class TwiceValidatedOptions
{
    [Range(1, 65535)]
    public int Port { get; set; } = 1;
}

[OptionsValidator]
internal sealed partial class TwiceValidatedOptionsValidator : IValidateOptions<TwiceValidatedOptions>;

[OptionsValidator]
internal sealed partial class TwiceValidatedOptionsOtherValidator : IValidateOptions<TwiceValidatedOptions>;
