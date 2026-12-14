using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using YAF.Application.Configuration;
using YAF.Application.Telemetry;
using YAF.Infrastructure.Messaging.Outbox;

namespace YAF.Infrastructure.Messaging;

// 06 §6 (topology model); 18 §2 item (i); plan 0028, deviation 7 (Q9). The relay publishes every event to <Messaging:App>.<Messaging:Service>
// .events, and a consumer binds to the topic of the first two segments of the wire name. So at start a host with an outbox logs 5013 for each
// type it publishes whose wire name is under another service, naming the wire name and both topics; nothing is refused, as the test hosts of
// tests/ publish tests.* names under other services. A type the host's handlers handle is one it consumes and is left out. A migrator host and
// a host without an outbox publish nothing. Missing or invalid messaging options are reported by their own validation.
internal sealed partial class PublishedEventNames(IServiceProvider services, bool migrator) : IStartupCheck
{
    public string Name => "messaging-published-event-names";

    public ValueTask<StartupCheckResult> RunAsync(CancellationToken ct)
    {
        if (migrator || !services.GetRequiredService<IServiceProviderIsService>().IsService(typeof(IOutboxStore)))
        {
            return ValueTask.FromResult(StartupCheckResult.Ok());
        }

        MessagingOptions options;
        try
        {
            options = new OptionsFactory<MessagingOptions>(
                services.GetServices<IConfigureOptions<MessagingOptions>>(), services.GetServices<IPostConfigureOptions<MessagingOptions>>(), [])
                .Create(Options.DefaultName);
        }
        catch (InvalidOperationException)
        {
            // A value the binder cannot convert; the binder's message quotes it, and the validation of the section reports it by key.
            return ValueTask.FromResult(StartupCheckResult.Ok());
        }

        if (string.IsNullOrWhiteSpace(options.App) || string.IsNullOrWhiteSpace(options.Service))
        {
            return ValueTask.FromResult(StartupCheckResult.Ok());
        }

        var registry = services.GetRequiredService<IntegrationEventRegistry>();
        var handled = registry.Handlers.Select(handler => handler.EventType).ToHashSet();
        var published = $"{options.App}.{options.Service}.events";
        var logger = (services.GetService<ILoggerFactory>() ?? NullLoggerFactory.Instance).CreateLogger<PublishedEventNames>();
        foreach (var entry in registry.EventTypes.Where(entry => !handled.Contains(entry.Type)))
        {
            var bound = string.Join('.', entry.WireName.Split('.')[..2]) + ".events";
            if (!string.Equals(bound, published, StringComparison.Ordinal))
            {
                Log.OffTopic(logger, entry.WireName, published, bound);
            }
        }

        return ValueTask.FromResult(StartupCheckResult.Ok());
    }

    private static partial class Log
    {
        [LoggerMessage(EventId = TelemetryCatalog.PublishedEventOffTopic, EventName = nameof(TelemetryCatalog.PublishedEventOffTopic),
            Level = LogLevel.Warning,
            Message = "Integration event {WireName} is published to {PublishedTopic}, but its consumers bind to {BoundTopic}: name it under this service")]
        public static partial void OffTopic(ILogger logger, string wireName, string publishedTopic, string boundTopic);
    }
}
