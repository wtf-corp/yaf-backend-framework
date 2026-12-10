using YAF.Infrastructure.Messaging.Transports;

namespace YAF.Testing.Integration.Conformance;

// One case of the transport conformance suite: its transport, the topic it publishes to, the queue the case subscribes with, and the
// test's cancellation token.
internal sealed record ConformanceRun(IMessageTransport Transport, string Topic, string Queue, CancellationToken Ct)
{
    // Subscribes the case's queue to its topic for the suite's one event type, up to maxConcurrency messages at once.
    public IAsyncDisposable Subscribe(MessageHandler handler, bool ordered, int maxConcurrency = 4) =>
        Transport.Subscribe(new SubscriptionSpec(Queue, [Topic], ["conformance.probed.v1"], maxConcurrency, ordered), handler);
}
