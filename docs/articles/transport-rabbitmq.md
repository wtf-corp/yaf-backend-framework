# The RabbitMQ transport

The RabbitMQ transport carries integration events between services through a RabbitMQ broker. It implements the transport contract, <xref:YAF.Infrastructure.Messaging.Transports.IMessageTransport>, in the package `YAF.Messaging.RabbitMq`, over `RabbitMQ.Client` 7.3.0, which no other YAF package references. It is tested against RabbitMQ 4.4.

## Setting it up

1. Reference `YAF.Messaging.RabbitMq` from the project that registers messaging.
2. Call `AddRabbitMq()` on the messaging builder, before `UseTransportFromConfiguration()`. Registrations does it in `Infrastructure/Messaging/MessagingModule.cs`:

[!code-csharp[](../../samples/conference/src/Services/Registrations/Infrastructure/Messaging/MessagingModule.cs)]

3. Set `Messaging:Transport` to `RabbitMq`, and give the broker's AMQP URI as the connection string `ConnectionStrings:rabbit`. `Messaging:RabbitMq:ConnectionName` names another connection string.

`AddRabbitMq()` registers the transport under the key `RabbitMq`, its options and its start check. It opens no connection on another transport, so a host can register it and stay on `InMemory`, as the sample's services do in Development. Calling it twice registers nothing twice.

In an Aspire AppHost, `AddYafRabbitMq(name)` of `YAF.Aspire.Hosting` adds a RabbitMQ container with the image tag fixed at `4.4`. A project that references the resource with `WithReference` receives its URI as `ConnectionStrings:<name>`: call it `rabbit`, or set `Messaging:RabbitMq:ConnectionName`. The sample's AppHost, `samples/conference/src/AppHost/Program.cs`, runs both services on it with `Messaging__Transport=RabbitMq`.

**The start fails**, naming the key and never its value, when the selected transport has:

- no connection string, or one that is not an `amqp://` or `amqps://` URI;
- an `amqp://` URI outside Development: the broker's URI must use TLS, `amqps://`;
- a value of `Messaging:RabbitMq` out of range;
- `Inbox:Retention` not longer than `Messaging:RabbitMq:MaxDeliveries` × `Messaging:RabbitMq:RetryDelay`.

A migrator host is not checked. With `Messaging:Topology` `Provision` or `Validate` the connection is opened at the start's topology check, so a broker that cannot be reached fails the start too. With `None` that check asks the broker nothing: a host that only publishes starts, and fails readiness (`yaf.messaging.transport`) while the broker cannot be reached.

## Topology by convention

Every name is derived from `Messaging:App`, `Messaging:Service` and the wire names; none is configured:

| What | Name | Created by |
|---|---|---|
| The host's topic exchange, durable | `<App>.<Service>.events` | The start's topology check, as `Messaging:Topology` says |
| The service's queue, a durable quorum queue | `<App>.<Service>` | The consumer, when it subscribes at start |
| The dead-letter queue, a quorum queue | `<App>.<Service>.dead` | The consumer, when it subscribes |
| The exchange of each producer the service consumes from | `<app>.<context>.events`, the first two segments of each wire name | The consumer, when it subscribes |
| One binding per wire name the handlers take, from each of those exchanges to the queue | routing key: the wire name | The consumer, when it subscribes |

The service's queue is declared with `x-queue-type=quorum`, `x-single-active-consumer=true`, `x-delivery-limit` set to `MaxDeliveries`, `x-dead-letter-exchange` empty with `x-dead-letter-routing-key` `<queue>.dead`, `x-dead-letter-strategy=at-least-once` and `x-overflow=reject-publish`.

With `Provision`, the default in every environment, the host declares all of them, and declaring what exists already changes nothing. A queue that exists with other arguments fails the start, naming it. Use `Validate` where the broker account may not create exchanges and queues, or where the broker is managed elsewhere. Then the host only checks that the exchanges and queues exist; it does not check the bindings or the queue's arguments, so whoever creates the queue also creates its bindings, with the arguments above. A missing exchange or queue fails the start, naming it. With `None` the host asks the broker nothing, and something missing shows only when it is first used.

**Messages published before a consuming service ever started are not kept.** Until its first start the service's queue does not exist, and the broker drops a message no queue is bound for: the transport publishes with `mandatory` false, so a publish never fails because nobody listens yet. From then on the queue keeps its messages while the service is stopped. The binding is made before the host's start completes, so a message published after that reaches the queue even when no handler runs yet.

## How it behaves

The transport's name is `rabbitmq`. It declares the capabilities `Ordering` and `DeadLetter` of <xref:YAF.Infrastructure.Messaging.Transports.TransportCapabilities>. It has no `Batching`, no `Deduplication`, no `NativeDelay`, no `LongDelay` and no `Sessions`.

| Concern | What the RabbitMQ transport does |
|---|---|
| Connection | One per host, opened on first use, with the client's automatic recovery of the connection and its topology. Log events `BrokerConnectionLost` (6001) and `BrokerConnectionRecovered` (6002) name the reason's type, never the URI. A settlement that fails, such as an acknowledgement on a channel the broker closed, logs `BrokerSettlementFailed` (6003) with the exception's type and the queue; the message returns to the queue |
| Publish | To the host's exchange, routing key the wire name, persistent, with `message_id`, `type`, `content_type` and the header `yaf-partition`. It returns once the broker has confirmed the message; a nack or a broken channel throws, and the relay counts a failed attempt |
| Envelope | Structured mode: the CloudEvents envelope is the body, content type `application/cloudevents+json` |
| Batch | `PublishBatchAsync` sends every message on one channel, then awaits every confirmation |
| Partition key | Honoured, by single active consumer: see [Order](#order-and-its-cost) |
| Deduplication id | Not honoured: the inbox drops a second delivery |
| Delay | None at the broker: the relay holds a row until its not-before time |
| Retry | In place, see [Retries and dead letters](#retries-and-dead-letters) |
| Message size | At most `Messaging:RabbitMq:MaxMessageBytes`, 16 MiB by default |
| Health | Healthy while the connection is open and the broker does not block it; readiness check `yaf.messaging.transport` |

### Order and its cost

Every subscription on RabbitMQ is ordered, since the transport declares `Ordering`. The service's queue has a single active consumer: when several instances of the service run, one consumes and the others stand by, and one of them takes over when it goes. **A service consumes on one instance at a time.** Its other instances still serve requests and publish.

That consumer handles up to `Messaging:MaxConcurrency` messages at once, and at most one of a partition key (`<tenant id>:<key>`), in the order they came. A message without a key waits for no other.

Its prefetch window is four times `Messaging:MaxConcurrency`, 32 by default. A message held for a retry holds back only the later messages of its own key, as long as the window has room. When more messages of that key arrive than the window holds, the window fills, and the other keys wait until the retry ends, at most `RetryDelay` per attempt. That is the price of order on one queue without buffering the queue in memory.

### Retries and dead letters

A handler that fails, throws or asks for a retry gets the same message again after `Messaging:RabbitMq:RetryDelay`. The transport holds the delivery meanwhile, so no later message of its key passes it. The delivery count is the broker's `x-delivery-count` plus one, raised by each retry.

At `Messaging:RabbitMq:MaxDeliveries`, or at once when the runtime dead-letters a message (a poison message, an unreadable envelope), the transport publishes a copy to `<queue>.dead` with the header `yaf-dead-letter-reason`, awaits the broker's confirmation, then acknowledges the original. The reason of a message that reached the limit is `Messaging:RabbitMq:MaxDeliveries`. If the copy is not confirmed, the message goes back to the queue, and the queue's `x-delivery-limit` makes the broker dead-letter it to `<queue>.dead` itself, without a reason. Its key is freed meanwhile, so a later message of the same key may be handled before it. `Inbox:MaxDeliveries` does not apply on this transport. Dead letters stay in `<queue>.dead`; the transport does not read them.

Each retry holds an unacknowledged delivery. RabbitMQ's `consumer_timeout`, 30 minutes by default, closes the channel of a delivery not acknowledged in time and returns its messages. Keep `MaxDeliveries` × `RetryDelay`, with the handler's own time, far below it: by default 10 × 5 seconds.

### Size

The transport refuses a message above `Messaging:RabbitMq:MaxMessageBytes` before it sends anything. The relay counts a failed attempt, and the row is parked after `Outbox:MaxAttempts`. The default, 16 MiB, is RabbitMQ 4's own `max_message_size`; raising it needs the broker's limit raised too. There is no claim check for large payloads yet: send ids, not documents.

### Stopping

When the host stops, the transport cancels its consumer, so that no new delivery starts, and ends any retry's wait. It waits until each handler in flight has returned and its settlement is recorded, then closes the channel, which returns every unsettled delivery to the queue. The consumer runtime gives handlers `Messaging:ShutdownGrace` before it cancels them. A handler that ignores cancellation holds the stop until the host's shutdown timeout; the process then ends, and the broker returns the unacknowledged message.

## Rules

1. Use `amqps://` everywhere but Development. Keep the URI, with its password, out of committed files.
2. Leave `Messaging:Topology` at `Provision` unless the broker account may not create exchanges and queues; with `Validate`, create the bindings and the queue arguments yourself.
3. Start a consuming service once before relying on its queue: what is published before its first start is not kept.
4. Expect one consuming instance per service. Scale a slow consumer with `Messaging:MaxConcurrency` and partition keys, not with instances.
5. Keep `MaxDeliveries` × `RetryDelay` far below the broker's `consumer_timeout`. `Inbox:Retention` must be longer than that product.
6. Keep messages small; a message above `MaxMessageBytes` parks its row.
7. Watch `<queue>.dead`: nothing reads it for you.

## Configuration

| Key | Default | Meaning |
|---|---|---|
| `Messaging:Transport` | none | `RabbitMq` selects this transport |
| `Messaging:Topology` | `Provision` | `Provision` creates the exchanges, queues and bindings; `Validate` checks that the exchanges and queues exist; `None` asks nothing |
| `ConnectionStrings:rabbit` | none | The broker's AMQP URI; `amqps://` outside Development |
| `Messaging:RabbitMq:ConnectionName` | `rabbit` | The name of the connection string that holds the URI |
| `Messaging:RabbitMq:MaxDeliveries` | `10` | After how many deliveries a message is dead-lettered; at least 1. Also the queue's `x-delivery-limit` |
| `Messaging:RabbitMq:RetryDelay` | `00:00:05` | How long the transport waits before it hands a retried message to the handler again |
| `Messaging:RabbitMq:MaxMessageBytes` | `16777216` | The largest message the transport publishes, in bytes |
| `Messaging:MaxConcurrency` | `8` | How many messages are handled at once; the prefetch window is four times this |
| `Messaging:ShutdownGrace` | `00:00:20` | How long handlers in flight may run on once the host stops |

The options class is <xref:YAF.Messaging.RabbitMq.RabbitMqTransportOptions>; a value out of range fails the start. Every key is in the [configuration reference](../reference/configuration-reference.md).

## Testing it

The transport passes the transport conformance suite, <xref:YAF.Testing.Integration.TransportConformance>, in `tests/Conformance.RabbitMq.Tests`. Each case builds a host as an app does and resolves the transport by its key; the broker is a container of <xref:YAF.Testing.Integration.YafRabbitMqFixture>:

[!code-csharp[](../../tests/Conformance.RabbitMq.Tests/RabbitMqTransportConformance.cs)]

Its own behaviour is tested in `tests/Messaging.RabbitMq.Tests`: the start checks, publishing, subscribing and topology, settling, order, stopping and registration. The sample runs both services over one broker in `samples/conference/tests/Messaging.IntegrationTests`, and end to end under its AppHost in `samples/conference/tests/EndToEnd`. [Testing](testing.md#a-broker-in-a-container) describes the fixture, a factory on this transport and the sample's tests. Every test that starts a broker needs Docker and carries `Category=Docker`; the conformance class also carries `Category=Broker:RabbitMq`, and the end-to-end tests `Category=E2E`.
