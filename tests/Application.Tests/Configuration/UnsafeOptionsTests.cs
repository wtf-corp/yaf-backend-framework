using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;
using Microsoft.Extensions.Options;
using YAF.Application;
using YAF.Application.Configuration;
using YAF.Application.Security;
using YAF.Testing;

namespace Application.Tests.Configuration;

// 09 §9; ADR-0004 (unsafe options); ADR-0017 rule 9; plan 0020, T19.
public sealed class UnsafeOptionsTests
{
    private const string Switch = "Venue:DisableSeatCheck";
    private const string Acknowledged = "Security:AcknowledgedUnsafe:0";

    private readonly List<SecurityEvent> _events = [];

    [Fact]
    [Control("S7")]
    public async Task Production_SwitchOnAndNotAcknowledged_FailsStartupNamingTheKey()
    {
        using var host = Build(Environments.Production, services => services.AddYafApplication(_ => { }), (Switch, "true"));

        var start = () => host.StartAsync(TestContext.Current.CancellationToken);

        (await start.Should().ThrowExactlyAsync<OptionsValidationException>()).Which.Failures.Should().ContainSingle()
            .Which.Should().StartWith("unsafe-options: ").And.Contain(Switch).And.Contain("Security:AcknowledgedUnsafe");
        _events.Should().BeEmpty();
    }

    [Fact]
    [Control("S7")]
    public async Task Production_SwitchOnAndAcknowledged_StartsAndRecordsConfigInsecureFlag()
    {
        using var host = Build(Environments.Production, services => services.AddYafApplication(_ => { }), (Switch, "true"), (Acknowledged, Switch));

        await host.StartAsync(TestContext.Current.CancellationToken);

        _events.Should().ContainSingle().Which.Should().Match<SecurityEvent>(securityEvent =>
            securityEvent.Type == SecurityEventTypes.ConfigInsecureFlag
            && securityEvent.Severity == SecurityEventSeverity.Warning
            && securityEvent.Resource == Switch);
        WarningsOf(host).Should().ContainSingle().Which.GetStructuredStateValue("ConfigurationKey").Should().Be(Switch);
    }

    [Fact]
    [Control("S7")]
    public async Task Development_SwitchOn_StartsWithAWarning()
    {
        using var host = Build(Environments.Development, _ => { }, (Switch, "true"));

        await host.StartAsync(TestContext.Current.CancellationToken);

        WarningsOf(host).Should().ContainSingle().Which.GetStructuredStateValue("ConfigurationKey").Should().Be(Switch);
        _events.Should().ContainSingle().Which.Type.Should().Be(SecurityEventTypes.ConfigInsecureFlag);
    }

    // #1073: in Development a missing recorder does not fail startup; the warning is the only trace.
    [Fact]
    [Control("S7")]
    public async Task Development_SwitchOnNoRecorder_StartsWithTheWarningOnly()
    {
        var builder = NewBuilder(Environments.Development, (Switch, "true"));
        builder.Services.AddYafUnsafeOption(Switch, "Lets a local run skip the venue system.");
        using var host = builder.Build();

        await host.StartAsync(TestContext.Current.CancellationToken);

        host.Services.GetService<ISecurityEventRecorder>().Should().BeNull();
        WarningsOf(host).Should().ContainSingle().Which.GetStructuredStateValue("ConfigurationKey").Should().Be(Switch);
    }

    [Theory]
    [InlineData("Venue:SeatCheckOff")]
    [InlineData("AllowVenue:SeatCheck")]
    [InlineData("Venue:allowSeatCheck")]
    public void Register_NameWithoutAllowOrDisable_Throws(string name)
    {
        var registry = new UnsafeOptionsRegistry();

        var register = () => registry.Register(name, "Lets a local run skip the venue system.");

        register.Should().ThrowExactly<ArgumentException>().WithParameterName("key");
        registry.Entries.Should().BeEmpty();
    }

    [Fact]
    public async Task SwitchOff_RecordsNothing()
    {
        using var host = Build(Environments.Production, services => services.AddYafApplication(_ => { }), (Switch, "false"), (Acknowledged, Switch));

        await host.StartAsync(TestContext.Current.CancellationToken);

        _events.Should().BeEmpty();
        WarningsOf(host).Should().BeEmpty();
    }

    // AddYafUnsafeOption registers its check and the startup runner itself: a host of a package that does not call AddYafApplication.
    [Fact]
    [Control("S7")]
    public async Task Production_SwitchOnNotAcknowledged_WithoutAddYafApplication_Fails()
    {
        var builder = NewBuilder(Environments.Production, (Switch, "true"));
        builder.Services.AddYafUnsafeOption(Switch, "Lets a local run skip the venue system.");
        using var host = builder.Build();

        var start = () => host.StartAsync(TestContext.Current.CancellationToken);

        (await start.Should().ThrowExactlyAsync<OptionsValidationException>()).Which.Failures.Should().ContainSingle()
            .Which.Should().StartWith("unsafe-options: ").And.Contain(Switch);
    }

    [Fact]
    [Control("S7")]
    public async Task Production_SwitchOnAcknowledged_NoRecorder_FailsNamingAddYafApplication()
    {
        var builder = NewBuilder(Environments.Production, (Switch, "true"), (Acknowledged, Switch));
        builder.Services.AddYafUnsafeOption(Switch, "Lets a local run skip the venue system.");
        using var host = builder.Build();

        var start = () => host.StartAsync(TestContext.Current.CancellationToken);

        (await start.Should().ThrowExactlyAsync<OptionsValidationException>()).Which.Failures.Should().ContainSingle()
            .Which.Should().StartWith("unsafe-options: ").And.Contain(Switch).And.Contain("AddYafApplication");
    }

    [Fact]
    [Control("S7")]
    public async Task Production_SwitchNotABoolean_FailsNamingTheKey()
    {
        using var host = Build(Environments.Production, services => services.AddYafApplication(_ => { }), (Switch, "maybe-0001"));

        var start = () => host.StartAsync(TestContext.Current.CancellationToken);

        (await start.Should().ThrowExactlyAsync<OptionsValidationException>()).Which.Failures.Should().ContainSingle()
            .Which.Should().Contain(Switch).And.NotContain("maybe-0001");
    }

    [Fact]
    public void SecurityOptions_Defaults_AreValid()
    {
        var options = new SecurityOptions();

        new SecurityOptionsValidator().Validate(null, options).Succeeded.Should().BeTrue();
        options.AcknowledgedUnsafe.Should().BeEmpty();
    }

    [Fact]
    public void AddYafUnsafeOption_Twice_RegistersTheCheckOnce()
    {
        var services = new ServiceCollection();

        services.AddYafUnsafeOption(Switch, "Lets a local run skip the venue system.").AddYafUnsafeOption("Venue:AllowLateSeats", "Lets a test seat late.");

        services.Where(descriptor => descriptor.ServiceType == typeof(IStartupCheck)).Should().ContainSingle();
        using var provider = services.BuildServiceProvider();
        provider.GetRequiredService<UnsafeOptionsRegistry>().Entries.Keys.Should().Equal(Switch, "Venue:AllowLateSeats");
    }

    private static HostApplicationBuilder NewBuilder(string environment, params (string Key, string Value)[] settings)
    {
        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings { EnvironmentName = environment });
        builder.Configuration.AddInMemoryCollection(settings.Select(setting => new KeyValuePair<string, string?>(setting.Key, setting.Value)));
        builder.Logging.AddFakeLogging();
        return builder;
    }

    private static IEnumerable<FakeLogRecord> WarningsOf(IHost host) =>
        host.Services.GetFakeLogCollector().GetSnapshot().Where(record => record.Id.Name == "UnsafeOptionActive" && record.Level == LogLevel.Warning);

    // The test's recorder is registered first, so that AddYafApplication keeps it.
    private IHost Build(string environment, Action<IServiceCollection> arrange, params (string Key, string Value)[] settings)
    {
        var builder = NewBuilder(environment, settings);
        builder.Services.AddSingleton<ISecurityEventRecorder>(new Recorder(_events));
        arrange(builder.Services);
        builder.Services.AddYafUnsafeOption(Switch, "Lets a local run skip the venue system.");
        return builder.Build();
    }

    private sealed class Recorder(List<SecurityEvent> events) : ISecurityEventRecorder
    {
        public void Record(SecurityEvent securityEvent) => events.Add(securityEvent);
    }
}
