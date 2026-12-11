# The in-memory transport

The in-memory transport carries a host's integration events inside its own process. It is a full implementation of the transport contract, <xref:YAF.Infrastructure.Messaging.Transports.IMessageTransport>, with delivery counts, retries, dead letters, order per partition key and delay, so the outbox relay, the consumer runtime and the inbox run on it as they do on a broker. It is built into `YAF.Infrastructure`; no package is added.

Each host has an instance of its own, and nothing leaves it: two hosts on the in-memory transport, two test hosts included, do not see each other's messages. It suits tests and a service that runs alone. Services that exchange events across processes need a broker transport.

## Setting it up

A host that calls `AddYafMessaging` with `UseTransportFromConfiguration()` uses the transport whose key `Messaging:Transport` names. The key of this one is `InMemory`:

```json
{
  "Messaging": {
    "App": "conference",
    "Service": "catalog",
    "Transport": "InMemory",
    "Topology": "Provision"
  }
}
```

The transport starts empty. A host publishes to its topic `<App>.<Service>.events` and subscribes with the queue `<App>.<Service>`, bound to the topics of the event types its handlers take. Topics exist only once the host provisions them at start, so the host sets `Messaging:Topology` to `Provision`:

- A host in Development that does not set the key provisions.
- In `Validate`, the default elsewhere, the transport reports its own topic missing and the start fails, naming `Messaging:Topology`.
- In `None` the start checks nothing, and the first publish throws an `InvalidOperationException` that names the missing topic.

`YafWebApplicationFactory` sets `Messaging:Transport` to `InMemory` and `Messaging:Topology` to `Provision` for the app it starts.

## How it behaves

The transport's name is `inmemory`. It declares the capabilities `Ordering`, `Deduplication`, `NativeDelay`, `LongDelay`, `Batching` and `DeadLetter` of <xref:YAF.Infrastructure.Messaging.Transports.TransportCapabilities>; it has no `Sessions`.

| Concern | What the in-memory transport does |
|---|---|
| Topic | A list of the subscriptions bound to it. A published message goes to each subscription bound to its topic whose types include the message's type |
| Consumer queue | One per subscription, kept in memory. A subscription handles at most `Messaging:MaxConcurrency` messages at once |
| Partition key | Honoured: messages of one key are handled one at a time, in the order they were published |
| Deduplication id | Honoured: a message whose deduplication id the transport has seen before is dropped, for as long as the transport lives |
| Delay | Honoured: a message is not handled before its not-before time, read from the host's `TimeProvider` |
| Retry | Immediate. A `Retry` settlement, or an exception of the handler, puts the message back at the head of its queue with its delivery count raised |
| Dead letter | After `Messaging:InMemory:MaxDeliveries` deliveries, or at once on a `DeadLetter` settlement, the message goes to the transport's list of dead letters |
| Batch | `PublishBatchAsync` publishes the messages one after the other |
| Publish confirm | None: a publish completes when the message is queued |
| Message size | No limit |
| Health | Always healthy |

Since the transport dead-letters itself, `Inbox:MaxDeliveries` does not apply on it: the limit is `Messaging:InMemory:MaxDeliveries`. A dead letter's reason is the one its settlement gave, or `Messaging:InMemory:MaxDeliveries` when the limit was reached.

When the host stops, its subscription takes no new message. The handlers in flight run on for up to `Messaging:ShutdownGrace`; one still running then is cancelled, and its message goes back to the queue. What is left in the queue stays with the transport, delivery counts unchanged, for the next subscription of the same queue in the same host.

## The test hooks

The transport has hooks for tests: wait until it is idle (`WaitForIdleAsync`), read what the host published, read the dead letters, hand an event to the host as another service would, and deliver a message again. They are internal to `YAF.Infrastructure`, so application code cannot call them. A test reaches them through `factory.Messaging`, or `MessagingOperations.For(services)` for a host built without the factory; [Messages](testing.md#messages) in the testing article describes them.

## Rules

1. Use the in-memory transport for tests and for a service that runs alone, never for services that exchange events between processes: nothing leaves the host.
2. Set `Messaging:Topology` to `Provision` in every environment but Development, where it is the default when the key is not set.
3. Test a consumer with `factory.Messaging`, not with a mock of `IMessageTransport`: the in-memory transport runs the envelope, the retries and the inbox as a broker transport does.
4. Wait for messages with `factory.Messaging.WaitForIdleAsync()`, never with a fixed delay.

## Configuration

| Key | Default | Meaning |
|---|---|---|
| `Messaging:Transport` | none | `InMemory` selects this transport |
| `Messaging:Topology` | `Validate`; `Provision` in Development when not set | `Provision` creates the host's topics at start |
| `Messaging:InMemory:MaxDeliveries` | `5` | How often a message is delivered before it is dead-lettered; at least 1 |
| `Messaging:MaxConcurrency` | `8` | How many messages of the subscription are handled at once |
| `Messaging:ShutdownGrace` | `00:00:20` | How long handlers in flight may run on once the host stops |

The options classes are <xref:YAF.Infrastructure.Messaging.MessagingOptions> and <xref:YAF.Infrastructure.Messaging.InMemoryTransportOptions>; a value out of range fails the start.

## Testing it

The transport passes the transport conformance suite, <xref:YAF.Testing.Integration.TransportConformance>, in `tests/Conformance.InMemory.Tests`; [The transport conformance suite](testing.md#the-transport-conformance-suite) shows that test class. Its own behaviour, the order per key and the test hooks are tested in `tests/Infrastructure.Tests/Messaging/` (`InMemoryTransportTests`, `InMemoryTransportOrderTests`, `InMemoryTransportHooksTests`), and `factory.Messaging` over a running app in `tests/Testing.Integration.Tests/FactoryMessagingTests.cs`.
