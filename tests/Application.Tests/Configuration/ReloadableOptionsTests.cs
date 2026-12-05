using System.ComponentModel.DataAnnotations;
using System.Globalization;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using YAF.Application.Configuration;
using YAF.Testing;

namespace Application.Tests.Configuration;

// 10 §1 rule 6, §5 item 2; plan 0020, T8. Only the helper's reflection and the container create the fixtures below, which CA1812 does not
// see; the tests create them, which shows the analyzer that they are used.
public sealed class ReloadableOptionsTests
{
    private const string Section = "Reloadable";
    private const string InvalidPort = "70000";
    private const string UnconvertiblePort = "not-a-port-0001";

    [Fact]
    public async Task Reload_InvalidValue_KeepsThePreviousValueAndLogs()
    {
        new ReloadableOptionsValidator().Validate(null, new ReloadableOptions { Port = int.Parse(InvalidPort, CultureInfo.InvariantCulture) })
            .Failed.Should().BeTrue();
        using var host = await StartAsync(reloadable: true);
        var monitor = host.Services.GetRequiredService<IOptionsMonitor<ReloadableOptions>>();

        Reload(host, InvalidPort);

        monitor.CurrentValue.Port.Should().Be(StartPort);
        var logs = host.Services.GetFakeLogCollector();
        logs.GetSnapshot().Should().ContainSingle(record => record.Id.Name == "OptionsReloadRejected")
            .Which.GetStructuredStateValue("ConfigurationKey").Should().Be(Section + ":Port");
        LogAssert.ContainsNo(logs, InvalidPort);
    }

    // The monitor is created while the host starts, so a reload before anything asks for it is not missed.
    [Fact]
    public async Task Reload_InvalidValueBeforeTheMonitorIsFirstResolved_KeepsTheStartValue()
    {
        using var host = await StartAsync(reloadable: true);

        Reload(host, InvalidPort);

        host.Services.GetRequiredService<IOptionsMonitor<ReloadableOptions>>().CurrentValue.Port.Should().Be(StartPort);
        host.Services.GetFakeLogCollector().GetSnapshot().Should().ContainSingle(record => record.Id.Name == "OptionsReloadRejected");
    }

    [Fact]
    public async Task Start_InvalidReloadableValue_IsReportedOnce()
    {
        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings());
        builder.Configuration.AddInMemoryCollection([new KeyValuePair<string, string?>(Section + ":Port", InvalidPort)]);
        builder.Services.AddYafOptions<ReloadableOptions>(Section, reloadable: true);
        using var host = builder.Build();

        var start = () => host.StartAsync(TestContext.Current.CancellationToken);

        (await start.Should().ThrowExactlyAsync<OptionsValidationException>()).Which.Failures.Should().ContainSingle()
            .Which.Should().StartWith(Section + ":Port: ");
    }

    // The binder's message quotes the value it could not convert; the log must not carry it (12 §2).
    [Fact]
    public async Task Reload_ValueThatDoesNotConvert_KeepsThePreviousValueAndLogsNoValue()
    {
        using var host = await StartAsync(reloadable: true);
        var monitor = host.Services.GetRequiredService<IOptionsMonitor<ReloadableOptions>>();

        Reload(host, UnconvertiblePort);

        monitor.CurrentValue.Port.Should().Be(StartPort);
        var logs = host.Services.GetFakeLogCollector();
        logs.GetSnapshot().Should().ContainSingle(record => record.Id.Name == "OptionsReloadRejected");
        LogAssert.ContainsNo(logs, UnconvertiblePort);
    }

    [Fact]
    public async Task Reload_ValidValue_IsTaken()
    {
        using var host = await StartAsync(reloadable: true);
        var monitor = host.Services.GetRequiredService<IOptionsMonitor<ReloadableOptions>>();
        var notified = new List<int>();
        using var subscription = monitor.OnChange((options, _) => notified.Add(options.Port));

        Reload(host, (StartPort + 1).ToString(CultureInfo.InvariantCulture));

        monitor.CurrentValue.Port.Should().Be(StartPort + 1);
        notified.Should().Equal(StartPort + 1);
        host.Services.GetFakeLogCollector().GetSnapshot().Should().NotContain(record => record.Id.Name == "OptionsReloadRejected");
    }

    [Fact]
    public async Task NotReloadable_ReloadIsNotObserved()
    {
        using var host = await StartAsync(reloadable: false);
        var monitor = host.Services.GetRequiredService<IOptionsMonitor<ReloadableOptions>>();
        _ = monitor.CurrentValue;

        Reload(host, (StartPort + 1).ToString(CultureInfo.InvariantCulture));

        monitor.CurrentValue.Port.Should().Be(StartPort);
    }

    private static int StartPort => new ReloadableOptions().Port + 1;

    private static async Task<IHost> StartAsync(bool reloadable)
    {
        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings());
        builder.Configuration.AddInMemoryCollection(
            [new KeyValuePair<string, string?>(Section + ":Port", StartPort.ToString(CultureInfo.InvariantCulture))]);
        builder.Logging.AddFakeLogging();
        builder.Services.AddYafOptions<ReloadableOptions>(Section, reloadable);
        var host = builder.Build();
        await host.StartAsync(TestContext.Current.CancellationToken).ConfigureAwait(false);
        return host;
    }

    // The in-memory provider keeps the value set here when the root reloads; the reload raises the configuration's change token.
    private static void Reload(IHost host, string port)
    {
        var configuration = (IConfigurationRoot)host.Services.GetRequiredService<IConfiguration>();
        configuration[Section + ":Port"] = port;
        configuration.Reload();
    }
}

internal sealed class ReloadableOptions
{
    [Range(1, 65535)]
    public int Port { get; set; } = 8080;
}

[OptionsValidator]
internal sealed partial class ReloadableOptionsValidator : IValidateOptions<ReloadableOptions>;
