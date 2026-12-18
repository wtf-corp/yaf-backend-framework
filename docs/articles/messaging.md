# Messaging

Services tell each other what happened with integration events. A service publishes an event in the transaction of the change it reports. The event is stored in the service's outbox, sent to the broker after the commit, and handled by every service that subscribes to it. Delivery is at least once, and the inbox of the consuming service drops a message it has handled already.

| Kind of event | Reaches | Delivered |
|---|---|---|
| Domain event | The same service | In the command's transaction (see [The unit of work and domain events](application-pipeline.md#the-unit-of-work-and-domain-events)) |
| Integration event | Other services | Through the outbox, the broker and the inbox, at least once |

In the sample, Catalog publishes `SessionPublishedV1` when a session is published, and Registrations keeps a summary of each such session. Catalog has only an outbox and Registrations only an inbox; a service that does both has both.

The types live in `YAF.Core` (`YAF.Core.Messaging`, the contracts), `YAF.Application` (`YAF.Application.Messaging`, publishing and handling), `YAF.Infrastructure` (`YAF.Infrastructure.Messaging`, the engines and the options) and `YAF.Persistence.EfCore` (`YAF.Persistence.EfCore.Messaging`, the tables).

There are two transports: the [in-memory transport](transport-in-memory.md), which does not leave the process, and the [RabbitMQ transport](transport-rabbitmq.md). Not built yet: the claim check for large payloads, the jobs that delete old outbox and inbox rows, and an endpoint or command line for parked rows.

## Setting it up

1. Let the service's unit-of-work context implement <xref:YAF.Persistence.EfCore.Messaging.IOutboxDbContext> to publish, <xref:YAF.Persistence.EfCore.Messaging.IInboxDbContext> to consume, or both.
2. Add a migration. It creates `yaf_outbox`, or `yaf_inbox` and `yaf_inbox_dead`. Their rows belong to tenants, so the migration calls `EnableYafRowLevelSecurity` for each table (see [The second layer](tenancy.md#the-second-layer-row-level-security)). Catalog's migration `CatalogOutbox` is an example.
3. Register the context first, with `AddYafPostgres`, and then messaging, with `AddYafMessaging`. Registrations does it in `Infrastructure/Messaging/MessagingModule.cs`:

[!code-csharp[](../../samples/conference/src/Services/Registrations/Infrastructure/Messaging/MessagingModule.cs)]

| Call | What it does |
|---|---|
| `UseOutbox<TContext>()` | Keeps the outbox in the context. A host that publishes needs it |
| `UseInbox<TContext>()` | Keeps the inbox in the context. A host with handlers does not start without it |
| `PublishEventsFrom(assembly)` | Registers the event types of a contracts assembly. Publishing an unregistered type throws |
| `AddHandlersFrom<TMarker>()` | Registers the integration event handlers of the marker's assembly, and the event types they handle |
| `AddRabbitMq()` | Registers the [RabbitMQ transport](transport-rabbitmq.md) under the key `RabbitMq`, from the package `YAF.Messaging.RabbitMq`. The in-memory transport needs no call |
| `UseTransportFromConfiguration()` | Uses the transport that `Messaging:Transport` names |

A host has one outbox and one inbox, both in the context its unit of work runs on; `UseOutbox` and `UseInbox` refuse another context.

`UseOutbox` also decides whether the host has an <xref:YAF.Application.Messaging.IIntegrationEventPublisher>. Call it inside the callback of `AddYafMessaging`: a host without an outbox has no publisher. A service that asks for one there is refused at startup only where the container is validated when it is built, which is in Development or with `ValidateOnBuild`. Elsewhere it fails when the service is first resolved.

Every host that calls `AddYafMessaging` needs `Messaging:App`, `Messaging:Service` and `Messaging:Transport`, except a migrator host, which neither publishes nor consumes. Catalog's `appsettings.json` holds the first two; its `appsettings.Development.json` sets `Messaging:Transport` to `InMemory`, so outside Development the host needs that key from another source:

[!code-json[](../../samples/conference/src/Services/Catalog/Api/appsettings.json)]

## Contracts

A contract is a record that implements <xref:YAF.Core.Messaging.IIntegrationEvent> and carries <xref:YAF.Core.Messaging.IntegrationEventAttribute>. It lives in a contracts project, `<App>.Contracts.<Context>`, that depends on `YAF.Core` only and that producer and consumers share. Catalog's is in `Contracts/Conference.Contracts.Catalog/SessionPublishedV1.cs`:

[!code-csharp[](../../samples/conference/src/Contracts/Conference.Contracts.Catalog/SessionPublishedV1.cs)]

**Ids** in a contract are `Guid`s: typed ids belong to the domains, and a contracts project declares none. The consumer turns each id into its own context's typed id with `From` before anything reaches its domain, as Registrations' `KeepSessionSummary` does with `SessionId.From(e.SessionId)`. What a service publishes carries its typed ids' `Value`s.

**The name on the wire** is the attribute's name and version, `conference.catalog.session-published.v1`. The class name is never sent, so the class can be renamed or moved. Start the name with the producer's `Messaging:App` and `Messaging:Service`: the producer sends to the topic `<App>.<Service>.events`, and a consumer subscribes to the topic made of the first two segments of the name. If they differ, the event is never delivered. A host with an outbox logs the warning `PublishedEventOffTopic` (5013) at start for each event type it registers and does not handle itself whose name is under another service, naming the wire name and both topics. The start does not fail.

**The JSON** is written with the source-generated context of the contracts project. Add each new event to it, or the first publish throws:

[!code-csharp[](../../samples/conference/src/Contracts/Conference.Contracts.Catalog/CatalogContractsContext.cs)]

- Names are camelCase, enums are strings, times are UTC with milliseconds.
- A typed id is written as a string. A typed id as the key of a dictionary is not supported.
- A member of a nullable type may be missing. Every other member is required and never null.
- A reader ignores members it does not know.

**Changing a contract.** A new nullable member is safe. Any other change is a new type, `…V2`, beside the old one; publish both until every consumer has moved. `contracts.approved.txt` shows such a change in review (see [Integration event contracts](testing.md#integration-event-contracts)).

**Personal data.** Prefer an id to a name or an address: every subscriber stores what you send. Where a contract must carry personal data:

- Mark the member `[PersonalData]` or `[SensitivePersonalData]`. The outbox then stores the event's `data` encrypted under the key ring `messaging` (see [Key rings](data-protection.md#key-rings)), so the host needs a key of that purpose. The relay decrypts it just before it publishes: the message itself is not encrypted.
- Mark the event's own members. The runtime reads only those: a classification inside a nested type is not seen, and the payload is then stored in clear.
- A `[SecretData]` member is refused when the host starts.

## Publishing

Publish with `IIntegrationEventPublisher`, usually from a domain event handler. Catalog's is `Application/Sessions/EventHandlers/PublishSessionPublished.cs`:

[!code-csharp[](../../samples/conference/src/Services/Catalog/Application/Sessions/EventHandlers/PublishSessionPublished.cs#domain-event-handler)]

`Publish` adds a row to the table `yaf_outbox` in the open unit of work. The row commits with the change, and a rollback leaves none, so a failed command publishes nothing. It throws outside a unit of work, and when the execution context has no tenant.

<xref:YAF.Application.Messaging.PublishOptions> has three values, all optional:

| Option | Effect |
|---|---|
| `PartitionKey` | Events of one key are sent in order (see [Order](#order)). At most 200 characters |
| `NotBefore` | The relay does not send the event earlier |
| `DeduplicationId` | Has no effect today: the outbox does not store it |

## The relay and parked rows

The outbox relay runs in every host with an outbox, except a migrator host. It wakes every `Outbox:PollInterval`, at once after a commit in its own process that wrote a row and, with a direct connection, after such a commit in another instance (see [Waking the other instances](#waking-the-other-instances)). Each time it claims due rows, sends them one by one and marks each published once the broker has confirmed it. Several instances of a service may run: a claimed row is skipped by the others until the claim ends. If an instance stops between sending and marking, the row is sent again.

The relay reads the rows of every tenant, so it runs as the system principal `outbox-relay` under one standing [elevation](authorization.md#elevation), recorded when the host starts.

**When sending fails,** the row is tried again after a random delay. Its upper limit is 1 second after the first failure and doubles with each one, up to 5 minutes. `last_error` keeps the type and the message of the exception, with the envelope taken out.

**After `Outbox:MaxAttempts` failures the row is parked.** The relay leaves it alone, records the security event `outbox.parked`, and readiness is degraded until an operator decides. <xref:YAF.Application.Messaging.IOutboxAdmin> has the two decisions:

| Call | Effect |
|---|---|
| `ReleaseAsync(messageId, ct)` | The relay tries the row again, from attempt 0 |
| `DiscardAsync(messageId, reason, ct)` | The row is never sent. It stays as evidence with `discarded_at` set, and the security event `outbox.discarded` records who and why |

Both work on the rows the caller may see: an operator who works across tenants opens an elevation first. They fail with `core.outbox.not_found` or `core.outbox.not_parked`. YAF maps no endpoint for them; a service that wants one writes a command with a permission.

By default a parked row holds back the later rows of its partition key, so that their order is kept. Where order does not matter for an event type, set `OnParked = OnParked.SkipAndContinue` in its `[IntegrationEvent]`, or `Outbox:OnParked:<wire name>` in the configuration. A row without a partition key holds back nothing.

### Waking the other instances

A commit wakes the relay of its own instance only. The others find the row at their next poll, unless the service has a direct connection to PostgreSQL: the connection string `ConnectionStrings:<name>-direct`, beside the `ConnectionStrings:<name>` that `AddYafPostgres<TContext>(name)` reads, pointing at the server itself and never through a transaction-mode pooler.

- For a context that implements `IOutboxDbContext`, `AddYafPostgres` registers a listener. With the direct connection it holds one connection open with `LISTEN yaf_outbox`, and wakes the relay on each notification. It does not run in a migrator host.
- After a commit that wrote an outbox row, the host wakes its own relay, then sends `NOTIFY yaf_outbox` in the background on a short-lived connection from the direct connection string. A notification that fails is dropped and fails no command; the other instances find the row at their next poll.
- Without the direct connection the relay only polls. The listener uses no other connection string, because `LISTEN` needs a session of its own, which a transaction-mode pooler does not give, and no connection string shows whether a pooler is in between.
- At start the log event `OutboxWakeUpMode` (2013) says which mode is active and names the key. When the listener's connection fails, `OutboxListenerFailed` (2014) names the exception's type; it listens again after a poll interval, and the relay polls meanwhile.
- Outside Development the direct connection string must set `SSL Mode=VerifyFull`, as the main one must; otherwise the start fails, naming the key.

So the mode depends only on whether the direct connection string is set, with a pooler or without one. YAF's tests of the wake-up run without a pooler.

## Consuming

A consumer implements <xref:YAF.Application.Messaging.IIntegrationEventHandler%601>. Registrations' is `Application/Sessions/IntegrationEvents/KeepSessionSummary.cs`:

[!code-csharp[](../../samples/conference/src/Services/Registrations/Application/Sessions/IntegrationEvents/KeepSessionSummary.cs)]

`[Consumer]` gives it a stable name. Without it the name is the handler's type name, and renaming the class would make every old message look new.

A service has one queue, `<App>.<Service>`. For each message the runtime:

1. Reads the envelope. A type that no handler here takes is acknowledged and counted. A message that cannot be read, has no valid tenant, or holds a string with control characters or invalid Unicode is dead-lettered, unchanged.
2. Runs each handler of the type in a scope and a unit of work of its own.
3. Writes `(consumer, message id)` to the table `yaf_inbox` first, in that unit of work. If the row exists, the handler is skipped.
4. Settles the message from what the handlers returned:

| Handlers | Message |
|---|---|
| All succeeded, or were skipped | Acknowledged |
| One failed or threw | Its changes and its inbox row roll back, and the message is delivered again. The handlers that succeeded are then skipped |
| One returned `MessagingErrors.Poison` | Dead-lettered at once |

How often a message is delivered before it is dead-lettered is the transport's limit. `yaf_inbox_dead` and `Inbox:MaxDeliveries` are for a transport that keeps no dead letters of its own; the in-memory and the RabbitMQ transport do.

The inbox removes a second delivery of the *same* message. Two different messages may still tell the same fact, so a handler is safe to run for both. The unit of work may also run a handler again after a transient database failure, so a handler has no effect outside it: no HTTP call, no email.

### Who a handler runs as

A handler runs as the service's own system principal, `consumer:<consumer name>`, in the tenant of the message. It never runs as the user who caused the event. That user is the *initiator*: it stamps the changes and the audit trail, and it grants nothing. So a forged message cannot gain a user's permissions. The tenant is taken from the message, so whoever may write to the broker is trusted for it.

A handler may work on repositories directly, or send a request through the dispatcher, as the one above does. The request must be `[SystemOnly]` (see [Actor and initiator](authorization.md#actor-and-initiator)), as in `Application/Sessions/RefreshSessionSummary/RefreshSessionSummaryCommand.cs`:

[!code-csharp[](../../samples/conference/src/Services/Registrations/Application/Sessions/RefreshSessionSummary/RefreshSessionSummaryCommand.cs)]

The request joins the handler's transaction. Return its result: a failure you drop is a message acknowledged with half its work done. [Entry points that are not requests](application-pipeline.md#entry-points-that-are-not-requests) describes the steps around a handler.

## Topology

The names of topics and queues come from the configuration and the contracts; none is configured, and nothing has to exist on the broker before a host starts:

- A host publishes to its topic, `<App>.<Service>.events`.
- A host with handlers has one queue, `<App>.<Service>`, bound to the topic of each event type its handlers take, `<app>.<context>.events` from the first two segments of the wire name, with those types as the filter.

A transport creates or checks them at two moments, both before the host has started:

1. The start check `messaging-topology` runs before any hosted service starts. It asks the transport for the publishing side, `EnsureTopologyAsync`: the host's own topic.
2. The consumer subscribes when it starts. The transport creates or checks the consuming side then, in `Subscribe`: the queue, the topics it is bound to and the bindings. A failure throws, naming what failed, and the host's start fails.

`Messaging:Topology` says what both do. `Provision`, the default in every environment, creates what is missing. `Validate` creates nothing and fails the start when something is missing, for a broker managed elsewhere or an account that may not create anything; what a transport checks in `Validate` is on its page. `None` asks the broker nothing.

On a broker a queue exists from the consuming service's first start. A message published before then reaches no queue and is not kept; from then on the queue keeps messages while the service is stopped.

## The envelope

A message is a CloudEvents 1.0 event in JSON. The outbox stores it whole, built when the event is published:

```json
{
  "specversion": "1.0",
  "id": "0193b2c4-7a51-7c3e-9d10-2f6b8e4a1c55",
  "source": "urn:yaf:conference:catalog",
  "type": "conference.catalog.session-published.v1",
  "time": "2026-11-18T10:15:30.123Z",
  "datacontenttype": "application/json",
  "traceparent": "00-4bf92f3577b34da6a3ce929d0e0e4736-00f067aa0ba902b7-01",
  "yaftenant": "0192f0aa-5b1e-7d42-8c33-6a7e90b1d2f4",
  "yafinitiator": "user:0192f0ab-1c2d-7e3f-9a4b-5c6d7e8f9012",
  "yafcorrelation": "0193b2c4-79f0-7b11-8e22-3d4c5b6a7988",
  "yafpartition": "0193a1b2-3c4d-7e5f-8a6b-7c8d9e0f1a2b",
  "data": { "sessionId": "0193a1b2-3c4d-7e5f-8a6b-7c8d9e0f1a2b", "title": "Domain modelling", "startsAt": "2027-05-12T09:00:00.000Z", "capacity": 30 }
}
```

| Attribute | Content |
|---|---|
| `id` | The message id: the outbox row's id, and what the inbox records |
| `source` | The producer's `Messaging:App` and `Messaging:Service` |
| `traceparent`, `tracestate` | The trace of the operation that published, so that the consumer's span links to it |
| `yaftenant` | The tenant of that operation. Always present |
| `yafinitiator` | The user who started it. Absent when no user did. It identifies a person by an id, so treat a stored envelope as personal data |
| `yafcorrelation` | The correlation id, which the consumer carries on |
| `yafpartition` | The partition key, when there is one |

## Order

Events are in order only within one tenant and partition key, and only on a transport that keeps order, as the in-memory and the RabbitMQ transport do. Use the aggregate's id as the key, as Catalog does. The relay compares the keys of one tenant, across event types, so one tenant's open or parked event does not hold back another tenant's, but a key such as `"default"` would make all of one tenant's events wait for each other. The transport gets `<tenant id>:<key>` as the message's partition key; the envelope's `yafpartition` and `MessageContext.PartitionKey` keep the key you gave.

- The relay sends an event only when every earlier event of its key is published or discarded. A failing event holds back the rest of its key.
- It claims at most one event of a key at a time, and claims again at once after a batch that was full or sent or parked an event, so a burst under one key leaves without waiting for the poll interval. A batch that settled nothing, because its events failed, waits for the poll interval or the next commit.

**The limit.** "Earlier" goes by the message id, which is made from the clock of the host when `Publish` is called, not when the transaction commits. If two transactions publish to one key at the same time, the one with the later id may commit first, and its event is sent first. An aggregate's id avoids this: the [aggregate's version](persistence.md#the-unit-of-work-and-the-query-transaction) lets only one of two concurrent changes commit. With another key, or with instances whose clocks differ, order can break. A handler that must not go backwards compares a version or a time carried in the event.

## Operating it

Readiness is unhealthy when the broker is, and degraded while a row is parked or the oldest open row is older than `Outbox:LagThreshold`. The spans, metrics and log events are in [Observability](observability.md#messaging).

When the host stops, the relay gives its claims back and the subscription takes no new message. Handlers in flight have `Messaging:ShutdownGrace` to finish; after that they are cancelled, and their messages are delivered again. A transport never abandons a handler: the subscription closes only once the last handler has returned and its settlement is recorded. A handler that ignores cancellation holds the stop until the host's shutdown timeout, and a broker then returns its message.

## Rules

1. Publish through `IIntegrationEventPublisher`, in a unit of work. Using `IMessageTransport` in application code is an error ([`YAF6001`](analyzers.md#yaf6001)).
2. Never change a published wire name, or a contract except by adding a nullable member. Make a `…V2`.
3. A contracts project depends on `YAF.Core` only and holds primitives and ids, no domain types.
4. Put no secret in an event, and prefer ids to personal data.
5. Give every handler a `[Consumer]` name and never change it.
6. A handler returns a result, has no effect outside its unit of work, and sends only `[SystemOnly]` requests.
7. Never decide access on the initiator.
8. Use the aggregate's id as the partition key where order matters.
9. Return `MessagingErrors.Poison` for a message that can never succeed, instead of failing until the limit.

## Configuration

| Key | Default | Meaning |
|---|---|---|
| `Messaging:App` | none, required | The application, the first part of topic and queue names |
| `Messaging:Service` | none, required | This service, the second part |
| `Messaging:Transport` | none, required | The transport: `InMemory`, or `RabbitMq` with `AddRabbitMq()` |
| `Messaging:Topology` | `Provision` | Whether the start creates missing topics and queues (`Provision`), fails on one (`Validate`) or does not look (`None`) |
| `Messaging:MaxConcurrency` | `8` | How many messages are handled at once |
| `Messaging:ShutdownGrace` | `00:00:20` | How long handlers in flight may run on at a stop |
| `Outbox:PollInterval` | `00:00:02` | How long the relay waits between two polls |
| `Outbox:BatchSize` | `100` | How many rows the relay claims at a time |
| `Outbox:ClaimDuration` | `00:01:00` | How long a claim holds |
| `Outbox:MaxAttempts` | `20` | After how many failures a row is parked |
| `Outbox:LagThreshold` | `00:01:00` | The age of the oldest open row at which readiness is degraded |
| `Outbox:OnParked:<wire name>` | the event type's own | `Block` or `SkipAndContinue` |
| `Outbox:Retention` | `7.00:00:00` | How long a published row is kept. Nothing deletes rows yet |
| `Inbox:Retention` | `14.00:00:00` | How long an inbox row is kept. Nothing deletes rows yet |
| `Inbox:MaxDeliveries` | `10` | The delivery limit on a transport without dead letters |
| `ConnectionStrings:<name>-direct` | none | A connection to PostgreSQL that bypasses any pooler. When set, instances wake each other's relay; when not, the relay polls |

The options classes are <xref:YAF.Infrastructure.Messaging.MessagingOptions>, <xref:YAF.Infrastructure.Messaging.Outbox.OutboxOptions> and <xref:YAF.Infrastructure.Messaging.Consuming.InboxOptions>. A value out of range fails the start. The RabbitMQ transport's keys are on [its page](transport-rabbitmq.md#configuration). Every key is in the [configuration reference](../reference/configuration-reference.md).

## Testing it

- **The publisher**, without a host: give the domain event handler a `RecordingIntegrationEventPublisher` (see [Application fakes](testing.md#application-fakes)) and check the event and its partition key.
- **The consumer**, without a host: call `HandleAsync` with the event and a `MessageContext`, as the sample's `KeepSessionSummaryTests` does.
- **Each side over a running app**: `factory.Messaging` publishes, delivers, redelivers and waits, as [Messages](testing.md#messages) describes. Catalog's `SessionPublishedTests` checks that a refused command publishes nothing; Registrations' `SessionSummaryTests` checks that a message delivered twice changes state once, and that a failing one leaves no inbox row.
- **Both sides over a broker**: the sample's `SessionSummaryAcrossServicesTests` starts Catalog and Registrations in process, on the transport `CONFERENCE_TEST_TRANSPORT` names, and its end-to-end tests run both under the AppHost on RabbitMQ (see [The sample across services](testing.md#the-sample-across-services)).
- **The contracts**: one approval test per contracts project (see [Integration event contracts](testing.md#integration-event-contracts)).
- **Who a consumer runs as**: derive the [`AsyncIdentity`](testing.md#the-security-test-pack) suite of the security test pack.
- Wait with `factory.Messaging.WaitForIdleAsync()`, never with a fixed delay.
