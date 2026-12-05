using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using YAF.Application.Configuration;

namespace Application.Tests.Configuration;

// 10 §3 and §5 item 2 ("--yaf-check exit codes"); plan 0020, T9. The options fixtures are those of StartupChecksTests.
public sealed class YafCheckTests
{
    [Fact]
    public async Task RunYafChecksAndExit_AllPass_Returns0()
    {
        var builder = NewBuilder(("Ports:Port", "8081"));
        builder.Services.AddYafOptions<PortOptions>("Ports");
        builder.Services.AddSingleton<IStartupCheck>(new Check("passing", StartupCheckResult.Ok));
        using var host = builder.Build();

        var exitCode = await host.RunYafChecksAndExitAsync(TestContext.Current.CancellationToken);

        exitCode.Should().Be(0);
    }

    [Fact]
    public async Task RunYafChecksAndExit_AFailure_Returns1AndLogsIt()
    {
        using var capture = new LogCapture();
        var builder = NewBuilder(("Ports:Port", "0"));
        builder.Logging.AddProvider(capture);
        builder.Services.AddYafOptions<PortOptions>("Ports");
        builder.Services.AddSingleton<IStartupCheck>(
            new Check("failing", () => StartupCheckResult.Failed("The venue system is unreachable.", "Venue:Url")));
        using var host = builder.Build();

        var exitCode = await host.RunYafChecksAndExitAsync(TestContext.Current.CancellationToken);

        exitCode.Should().Be(1);
        capture.Keys.Should().Equal("Ports", "Venue:Url");
    }

    // A plain ValidateOnStart() outside the helper is validated by the host's own validator; the check runs it too.
    [Fact]
    public async Task RunYafChecksAndExit_PlainValidateOnStartFails_Returns1()
    {
        var builder = NewBuilder();
        builder.Services.AddOptions<NameOptions>().Validate(static _ => false, "Plain is invalid.").ValidateOnStart();
        builder.Services.AddYafOptions<PortOptions>("Ports");
        using var host = builder.Build();

        var exitCode = await host.RunYafChecksAndExitAsync(TestContext.Current.CancellationToken);

        exitCode.Should().Be(1);
    }

    [Fact]
    public async Task RunYafChecksAndExit_StartsNoHostedService()
    {
        var hosted = new RecordingHostedService();
        var builder = NewBuilder();
        builder.Services.AddYafOptions<PortOptions>("Ports");
        builder.Services.AddSingleton<IHostedService>(hosted);
        using var host = builder.Build();

        var exitCode = await host.RunYafChecksAndExitAsync(TestContext.Current.CancellationToken);

        exitCode.Should().Be(0);
        hosted.Calls.Should().BeEmpty();
    }

    private static HostApplicationBuilder NewBuilder(params (string Key, string Value)[] settings)
    {
        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings());
        builder.Configuration.AddInMemoryCollection(settings.Select(setting => new KeyValuePair<string, string?>(setting.Key, setting.Value)));
        return builder;
    }

    private sealed class Check(string name, Func<StartupCheckResult> run) : IStartupCheck
    {
        public string Name => name;

        public ValueTask<StartupCheckResult> RunAsync(CancellationToken ct) => ValueTask.FromResult(run());
    }

    private sealed class RecordingHostedService : IHostedLifecycleService
    {
        public List<string> Calls { get; } = [];

        public Task StartingAsync(CancellationToken cancellationToken) => Record(nameof(StartingAsync));

        public Task StartAsync(CancellationToken cancellationToken) => Record(nameof(StartAsync));

        public Task StartedAsync(CancellationToken cancellationToken) => Record(nameof(StartedAsync));

        public Task StoppingAsync(CancellationToken cancellationToken) => Record(nameof(StoppingAsync));

        public Task StopAsync(CancellationToken cancellationToken) => Record(nameof(StopAsync));

        public Task StoppedAsync(CancellationToken cancellationToken) => Record(nameof(StoppedAsync));

        private Task Record(string call)
        {
            Calls.Add(call);
            return Task.CompletedTask;
        }
    }

    // Keeps the ConfigurationKey of each error record of the runner.
    private sealed class LogCapture : ILoggerProvider
    {
        public List<string?> Keys { get; } = [];

        public ILogger CreateLogger(string categoryName) => new Logger(categoryName == "YAF.Application.Configuration.StartupChecks" ? Keys : []);

        public void Dispose() => Keys.Clear();

        private sealed class Logger(List<string?> keys) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            {
                if (logLevel == LogLevel.Error)
                {
                    keys.Add((state as IReadOnlyList<KeyValuePair<string, object?>>)?.FirstOrDefault(pair => pair.Key == "ConfigurationKey").Value as string);
                }
            }
        }
    }
}
