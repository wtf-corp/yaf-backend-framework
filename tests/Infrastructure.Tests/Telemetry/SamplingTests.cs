using System.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;
using Microsoft.Extensions.Options;
using YAF.Application;
using YAF.Infrastructure.Telemetry;

namespace Infrastructure.Tests.Telemetry;

// 12 §2 rule 8; plan 0020, T56. Trace-based sampling of Information and below, off by default; Warning and above are never dropped.
public sealed partial class SamplingTests
{
    [Fact]
    public void Sampling_On_UnsampledTraceDropsInformation()
    {
        using var provider = Build(samplingEnabled: "true");
        var logger = Logger(provider);

        InTrace(ActivityTraceFlags.None, () => First(logger, LogLevel.Information));
        InTrace(ActivityTraceFlags.Recorded, () => Second(logger, LogLevel.Information));

        Third(logger, LogLevel.Information);

        provider.GetFakeLogCollector().GetSnapshot().Select(record => record.Id.Id).Should().Equal(9202, 9203);
    }

    [Fact]
    public void Sampling_OffByDefault_KeepsEveryRecord()
    {
        using var provider = Build(samplingEnabled: null);
        var logger = Logger(provider);

        InTrace(ActivityTraceFlags.None, () => First(logger, LogLevel.Information));

        provider.GetRequiredService<IOptions<TelemetryOptions>>().Value.Sampling.Enabled.Should().BeFalse();
        provider.GetFakeLogCollector().GetSnapshot().Select(record => record.Id.Id).Should().Equal(9201);
    }

    [Fact]
    public void Sampling_On_WarningIsNeverDropped()
    {
        using var provider = Build(samplingEnabled: "true");
        var logger = Logger(provider);

        InTrace(ActivityTraceFlags.None, () =>
        {
            First(logger, LogLevel.Warning);
            Second(logger, LogLevel.Error);
            Third(logger, LogLevel.Critical);
        });

        provider.GetFakeLogCollector().GetSnapshot().Select(record => record.Id.Id).Should().Equal(9201, 9202, 9203);
    }

    [Fact]
    public void TelemetryOptions_Defaults_AreValid()
    {
        var options = new TelemetryOptions();

        new TelemetryOptionsValidator().Validate(Options.DefaultName, options).Succeeded.Should().BeTrue();
        options.Sampling.Enabled.Should().BeFalse();
    }

    [LoggerMessage(EventId = 9201, Message = "First record")]
    private static partial void First(ILogger logger, LogLevel level);

    [LoggerMessage(EventId = 9202, Message = "Second record")]
    private static partial void Second(ILogger logger, LogLevel level);

    [LoggerMessage(EventId = 9203, Message = "Third record")]
    private static partial void Third(ILogger logger, LogLevel level);

    // Writes inside a started trace whose sampling decision is flags: Recorded is a sampled trace, None an unsampled one.
    private static void InTrace(ActivityTraceFlags flags, Action write)
    {
        using var trace = new Activity("trace") { ActivityTraceFlags = flags };
        trace.Start();
        trace.Recorded.Should().Be(flags == ActivityTraceFlags.Recorded);
        write();
    }

    private static ServiceProvider Build(string? samplingEnabled)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(samplingEnabled is null ? [] : [KeyValuePair.Create("Telemetry:Sampling:Enabled", (string?)samplingEnabled)])
            .Build();
        return new ServiceCollection()
            .AddSingleton<IConfiguration>(configuration)
            .AddLogging(logging => logging.AddFakeLogging())
            .AddYafApplication(_ => { })
            .AddYafTelemetry()
            .BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
    }

    private static ILogger Logger(IServiceProvider provider)
        => provider.GetRequiredService<ILoggerFactory>().CreateLogger("Infrastructure.Tests.Telemetry");
}
