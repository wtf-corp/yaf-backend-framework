using YAF.Infrastructure.Messaging.Transports;

namespace YAF.Infrastructure.Messaging.InMemory;

// One topic of the in-memory transport (06 §6.1), created by EnsureTopologyAsync in Provision. A message published to it goes to every
// subscription bound to it whose types include the message's type, as a broker filtering by type would.
internal sealed class InMemoryTopic(string name)
{
    public string Name { get; } = name;

    public IEnumerable<InMemorySubscription> Takers(OutgoingMessage message, IEnumerable<InMemorySubscription> subscriptions) =>
        subscriptions.Where(subscription => subscription.Spec.Topics.Contains(Name) && subscription.Takes(message.Type));
}
