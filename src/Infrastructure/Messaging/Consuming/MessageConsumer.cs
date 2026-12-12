using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using YAF.Infrastructure.Messaging.Transports;

namespace YAF.Infrastructure.Messaging.Consuming;

// The host's one subscription (06 §6, topology model), opened when the host starts: queue <app>.<service>, bound to the topic of each event
// type its handlers name, <app>.<context>.events from the first two segments of the wire name, with those types as the filter. Each message
// goes to MessageDispatcher. The subscription carries Messaging:Topology, so that the transport creates or checks the queue and its bindings
// as it subscribes (plan 0028, deviation 10). A migrator host and a host without handlers subscribe nothing and resolve no transport.
// Back-pressure and shutdown (06 §7): the transport handles at most Messaging:MaxConcurrency messages at once, one per partition key when it
// has Ordering. On stop the subscription takes no new message, and the handlers in flight run on for Messaging:ShutdownGrace, by the host's
// TimeProvider, or until the host's stop times out; then their token is cancelled and the transport returns their messages for redelivery.
// The handlers get the consumer's token, not the transport's, which a transport cancels as soon as its subscription stops.
internal sealed class MessageConsumer(IServiceProvider services, IntegrationEventRegistry registry, bool isMigrator) : IHostedService
{
    private Subscription? _subscription;

    public Task StartAsync(CancellationToken cancellationToken)
    {
        var types = registry.EventTypes.Where(entry => registry.Handlers.Any(handler => handler.EventType == entry.Type))
            .Select(entry => entry.WireName).Order(StringComparer.Ordinal).ToList();
        if (isMigrator || types.Count == 0)
        {
            return Task.CompletedTask;
        }

        var options = services.GetRequiredService<IOptions<MessagingOptions>>().Value;
        var topics = types.Select(type => string.Join('.', type.Split('.')[..2]) + ".events").Distinct(StringComparer.Ordinal).ToList();
        var transport = services.GetRequiredService<IMessageTransport>();
        var ordered = transport.Capabilities.HasFlag(TransportCapabilities.Ordering);
        var spec = new SubscriptionSpec($"{options.App}.{options.Service}", topics, types, options.MaxConcurrency, ordered)
        {
            Topology = options.Topology,
        };
        var subscription = new Subscription(options.ShutdownGrace, services.GetRequiredService<TimeProvider>());
        subscription.Open(transport, spec, services.GetRequiredService<MessageDispatcher>());
        _subscription = subscription;
        return Task.CompletedTask;
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        if (Interlocked.Exchange(ref _subscription, null) is { } subscription)
        {
            using (cancellationToken.Register(subscription.CancelHandlers))
            {
                await subscription.DisposeAsync().ConfigureAwait(false);
            }
        }
    }

    // The transport's subscription and the source of its handlers' token, which lives as long as the subscription.
    private sealed class Subscription(TimeSpan grace, TimeProvider time) : IAsyncDisposable
    {
        private readonly CancellationTokenSource _handlers = new();
        private IAsyncDisposable? _transport;

        public void Open(IMessageTransport transport, SubscriptionSpec spec, MessageDispatcher dispatcher) =>
            _transport = transport.Subscribe(spec, (message, _) => dispatcher.HandleAsync(message, _handlers.Token));

        public void CancelHandlers()
        {
            try
            {
                _handlers.Cancel();
            }
            catch (ObjectDisposedException)
            {
                // The subscription has stopped: no handler is left in flight.
            }
        }

        // Takes no new message; returns once the handlers in flight are settled, cancelled when the grace has passed.
        public async ValueTask DisposeAsync()
        {
            using (time.CreateTimer(_ => CancelHandlers(), null, grace, Timeout.InfiniteTimeSpan))
            {
                await _transport!.DisposeAsync().ConfigureAwait(false);
            }

            _handlers.Dispose();
        }
    }
}
