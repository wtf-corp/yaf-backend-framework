using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using YAF.Application.Configuration;
using YAF.Application.Telemetry;
using YAF.Infrastructure.Messaging.Transports;

namespace YAF.Infrastructure.Messaging.Health;

// 06 §6 (TopologyMode); 12 §6: before any hosted service starts, so before the relay publishes or the consumer subscribes, the transport
// checks or creates the topics, queues and bindings the host needs, as Messaging:Topology says; a host in Development that does not set the
// key provisions. In Validate a missing one fails the start, naming it. None asks the broker nothing. Each check is logged (5012) with what
// is missing. A migrator host and a host without a transport check nothing; invalid messaging options and an unknown transport key are
// reported by their own checks.
internal sealed partial class TopologyStartup(IServiceProvider services, bool migrator) : IStartupCheck
{
    private const string TopologyKey = "Messaging:Topology";

    private int _complete;

    public string Name => "messaging-topology";

    // Whether the start checked or provisioned the topology with nothing missing, or had nothing to check.
    internal bool IsComplete => Volatile.Read(ref _complete) == 1;

    public async ValueTask<StartupCheckResult> RunAsync(CancellationToken ct)
    {
        if (migrator || !services.GetRequiredService<IServiceProviderIsService>().IsService(typeof(IMessageTransport)))
        {
            return Complete();
        }

        IMessageTransport transport;
        TopologyMode mode;
        try
        {
            mode = Mode(services.GetRequiredService<IOptions<MessagingOptions>>().Value);
            transport = services.GetRequiredService<IMessageTransport>();
        }
        catch (Exception exception) when (exception is OptionsValidationException or InvalidOperationException)
        {
            return StartupCheckResult.Ok();
        }

        if (mode == TopologyMode.None)
        {
            return Complete();
        }

        var report = await transport.EnsureTopologyAsync(mode, ct).ConfigureAwait(false);
        var missing = string.Join(", ", report.Missing);
        var logger = (services.GetService<ILoggerFactory>() ?? NullLoggerFactory.Instance).CreateLogger<TopologyStartup>();
        Log.Checked(logger, transport.Name, mode, missing);
        return report.IsComplete
            ? Complete()
            : StartupCheckResult.Failed(
                $"The broker of transport {transport.Name} lacks {missing}: create them, or set {TopologyKey} to Provision where the service may.",
                TopologyKey);
    }

    private TopologyMode Mode(MessagingOptions options) =>
        services.GetService<IHostEnvironment>()?.IsDevelopment() == true && services.GetService<IConfiguration>()?[TopologyKey] is null
            ? TopologyMode.Provision
            : options.Topology;

    private StartupCheckResult Complete()
    {
        Volatile.Write(ref _complete, 1);
        return StartupCheckResult.Ok();
    }

    private static partial class Log
    {
        [LoggerMessage(EventId = TelemetryCatalog.TopologyChecked, EventName = nameof(TelemetryCatalog.TopologyChecked), Level = LogLevel.Information,
            Message = "The topology of transport {Transport} was ensured in mode {Mode}; missing: {Missing}")]
        public static partial void Checked(ILogger logger, string transport, TopologyMode mode, string missing);
    }
}
