using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using YAF.Infrastructure.Messaging.Transports;

namespace YAF.Infrastructure.Messaging.Consuming;

// The host's one subscription (06 §6, topology model), opened when the host starts: queue <app>.<service>, bound to the topic of each event
// type its handlers name, <app>.<context>.events from the first two segments of the wire name, with those types as the filter. Each message
// goes to MessageDispatcher. A migrator host and a host without handlers subscribe nothing and resolve no transport.
internal sealed class MessageConsumer(IServiceProvider services, IntegrationEventRegistry registry, bool isMigrator) : IHostedService
{
    private IAsyncDisposable? _subscription;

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
        var spec = new SubscriptionSpec($"{options.App}.{options.Service}", topics, types, options.MaxConcurrency, ordered: false);
        _subscription = services.GetRequiredService<IMessageTransport>().Subscribe(spec, services.GetRequiredService<MessageDispatcher>().HandleAsync);
        return Task.CompletedTask;
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        if (Interlocked.Exchange(ref _subscription, null) is { } subscription)
        {
            await subscription.DisposeAsync().ConfigureAwait(false);
        }
    }
}
