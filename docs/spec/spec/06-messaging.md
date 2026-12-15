# 06 — Messaging: integration events, outbox, inbox, transports

## 1. Concepts

| Kind | Scope | Delivery | Defined in |
|---|---|---|---|
| Domain event | One bounded context | In-process, in the command's transaction | The service's domain |
| Integration event | Across contexts | Outbox → broker → inbox, at least once | A contracts project shared by producer and consumers |
| Job | One bounded context | Jobs store, at least once (`07-jobs-and-scheduling.md`) | The service's application layer |
| Business event | Analytics / timeline | Stored | The service |

Nothing is published to a broker directly from a handler. An analyzer (`YAF6001`) flags any use of `IMessageTransport` outside `YAF.Infrastructure` and adapters.

## 2. Integration event contracts

```csharp
[IntegrationEvent("conference.catalog.session-published", version: 1)]
public sealed record SessionPublishedV1(Guid SessionId, string Title, DateTimeOffset StartsAt, int Capacity)
    : IIntegrationEvent;
```

- The **type name on the wire** is the attribute's string plus version (`conference.catalog.session-published.v1`), never the CLR name, so renaming or moving the class changes nothing.
- A changed contract is a new type (`…V2`) next to the old one; the producer publishes both until consumers have moved. Additive optional members do not need a new version.
- Contracts live in `<App>.Contracts.<Context>` projects with no dependency other than `YAF.Core`. They contain primitives and ids, no domain types.
- Personal data in an integration event needs `[PersonalData]` on the member plus `[AllowPersonalData("reason")]` on the type; otherwise analyzer `YAF2003` fails the build. Prefer ids.
- A contracts project has an approval test of its JSON schema per event (`contracts.approved/…json`), so a breaking change is visible in review.

> **Amended 2026-12-09**, by the owner's decisions of 2026-12-09 (`specs/0027-messaging-core/plan.md`, Q6, confirmed in the owner's approving review of the plan; deviations 10 and 14). The approval is one text file per contracts project, `contracts.approved.txt`, written by `ContractAssert.MatchesApproved(assemblies)` of `YAF.Testing` through `Approvals.Verify`: one ordered line per member, `<wire name> | <json name> | <json type> | required or optional | classification`. No JSON schema file per event. In the sample, `SessionPublishedV1.StartsAt` is `DateTimeOffset?`, since a session can be published without a schedule; the record above is an illustration.

## 3. Publishing: the outbox

```csharp
public interface IIntegrationEventPublisher
{
    void Publish<T>(T integrationEvent, PublishOptions? options = null) where T : IIntegrationEvent;
}
public sealed record PublishOptions(string? PartitionKey = null, DateTimeOffset? NotBefore = null, string? DeduplicationId = null);
```

- `Publish` adds a row to `yaf_outbox` through the current unit of work; it throws outside one. It is typically called from a domain event handler in the application layer (`SessionPublished` → `SessionPublishedV1`). No base class or per-service writer type is needed.
- The row holds the **fully formed envelope** (§5), built at write time from the execution context: tenant, initiator (the user who started the operation, when there is one), correlation id, trace context of the causing request.

`yaf_outbox`: `id` (UUIDv7 = message id), `tenant_id`, `type`, `partition_key`, `envelope` (`jsonb`), `created_at`, `not_before`, `attempts`, `last_error`, `claimed_by`, `claimed_until`, `published_at`, `parked_at`. The outbox does not carry `PublishOptions.DeduplicationId`: there is no column for it (§6.1, amendment of 2026-12-11).

- `yaf_outbox` and `yaf_inbox` carry `tenant_id` and are under row-level security like any tenant-owned table (`05-persistence.md` §4). The relay works under the service's system principal with an audited standing elevation, because it reads rows of every tenant.
- When the event type has classified members, the envelope's `data` is encrypted at rest in the row with key-ring purpose `messaging` and decrypted by the relay just before publishing. Published rows are removed after their retention (§3.1).

> **Amended 2026-12-09**, by the owner's decisions of 2026-12-09 (`specs/0027-messaging-core/plan.md`, Q5, confirmed in the owner's approving review of the plan; deviation 8): `yaf_outbox` also has the column `discarded_at`. Discarding a parked row through `IOutboxAdmin` sets it, and the audit entry of §3.1 is the security event `outbox.discarded` (`09-security.md` §8). A discarded row stays as evidence until its retention, is never published, no longer blocks its partition key and no longer degrades readiness.

### 3.1 The relay

`OutboxRelay` (hosted service, one per context):

1. Claim a batch: `UPDATE yaf_outbox SET claimed_by, claimed_until WHERE id IN (SELECT id … WHERE published_at IS NULL AND not_before <= now AND (claimed_until IS NULL OR claimed_until < now) ORDER BY id FOR UPDATE SKIP LOCKED LIMIT @batch)`. Rows that share a `partition_key` with an earlier unpublished row are skipped, so order per key is kept across instances.
2. Publish each through `IMessageTransport.PublishAsync`, awaiting the broker's confirmation.
3. Mark `published_at` (retention job deletes rows older than `Outbox:Retention`, default 7 days) or record the failure: `attempts + 1`, `not_before = now + backoff(attempts)` (exponential with jitter, capped), keep `last_error` (message only, no payload).
4. After `Outbox:MaxAttempts` (default 20) the row is parked (`parked_at` set), a security-relevant operational event `yaf.outbox.parked` is raised and the health check reports degraded.

**Parked rows and order.** By default a parked row keeps blocking later rows of the same `partition_key`, because publishing them would break the order the publisher asked for. Readiness stays degraded until an operator releases the row (it is retried from attempt 0) or discards it (it is marked as never published, with an audit entry), through `IOutboxAdmin`, the framework's admin endpoint or the `yaf` CLI. Where order does not matter, an event type opts out with `[IntegrationEvent(..., OnParked = OnParked.SkipAndContinue)]` or `Outbox:OnParked:<type>`; later rows of the key are then published past the parked one. Rows without a partition key never block anything.

Wake-up: polling every `Outbox:PollInterval` (default 2 s), plus an immediate signal after a local commit, plus optional PostgreSQL `LISTEN/NOTIFY` (`yaf_outbox`) so other instances wake too. `LISTEN/NOTIFY` needs a session-mode connection: when the app's main connection string goes through a transaction-mode pooler, the relay listens on the direct one (`ConnectionStrings:<name>-direct`); without it the relay relies on polling alone, and says so in a startup log event. Change-data-capture is an extension point (`IOutboxSource`), not shipped.

Metrics: `yaf.outbox.pending` (gauge), `yaf.outbox.lag` (age of the oldest unpublished row, seconds), `yaf.outbox.published`, `yaf.outbox.failed`, `yaf.outbox.parked`.

> **Amended 2026-12-09**, by the owner's answer of 2026-12-09 to Q9 (`specs/0027-messaging-core/plan.md`, decision log; deviation 16): one outbox and one relay per host, not one per context, for the context the host's unit of work runs on. In the owner's words: "one host is one service with its own dbcontext; modularity is achieved by adding new services". `UseOutbox<TContext>` accepts only that context, because `Publish` writes its row in that unit of work's transaction; a second context with an outbox of its own is not supported. The relay works under `Principal.System("outbox-relay")` with one standing elevation of reason `outbox-relay`, and does not run in a migrator host. `LISTEN/NOTIFY`, the direct connection and the startup log line come with M7's second plan (`18-build-plan.md` §2).

> **Amended 2026-12-11**, by the owner's answer of 2026-12-11 to Q1 (`specs/0029-messaging-followups/plan.md`, deviation 1; ticket T3): a partition key orders the events of one tenant. Step 1 and the rule on parked rows compare rows by `tenant_id` and `partition_key` together, so an open or parked row of one tenant never holds back another tenant's rows of the same key. A transport does not know the tenant, so the relay hands it `<tenant id>:<key>` as the message's partition key (a row without a key still gives none), and the in-memory transport's delivery hook does the same. The envelope's `yafpartition` and `MessageContext.PartitionKey` keep the key the publisher gave.

> **Amended 2026-12-12**, by the owner's answer of 2026-12-12 to Q8 (`specs/0028-messaging-rabbitmq/plan.md`, decision log; ADR-0046; deviation 1): the relay listens on `yaf_outbox` only through `ConnectionStrings:<name>-direct`, never through the main connection string, whether or not a pooler is in front of it, because a transaction-mode pooler cannot be detected from a connection string. `AddYafPostgres` registers the listener for every context with an outbox; without the direct connection string it logs once that the relay polls, and the relay wakes on its poll and its local signal only. After a local commit that wrote an outbox row, the host sends `NOTIFY yaf_outbox` in the background, after the commit and outside its transaction, on a short-lived connection from the direct connection string, never on the listener's connection. A lost or failed notification never fails the command and costs another instance at most one `Outbox:PollInterval`. Outside Development the direct connection string must set `SslMode=VerifyFull`, as the main one does (`05-persistence.md` §10). ADR-0046 supersedes ADR-0012 decision 4 in part: the connection the relay listens on.

## 4. Consuming: handlers and the inbox

```csharp
internal sealed class ReserveSeatOnRegistration(ISessionRepository sessions)
    : IIntegrationEventHandler<RegistrationSubmittedV1>
{
    public async ValueTask<Result> HandleAsync(RegistrationSubmittedV1 e, MessageContext ctx, CancellationToken ct) { … }
}
```

For each received message the consumer runtime:

1. Deserializes the envelope. An unreadable envelope, an unknown `type` with **no** registered handler in this service, or a payload that fails schema binding is handled by policy: unknown types are acknowledged and counted (`yaf.messaging.ignored`); malformed messages go to the dead-letter destination with a reason. A service built before an event existed therefore never blocks its queue.
2. Checks every string of the payload as the input guard does for commands (`04-application.md` §3): control characters other than tab, CR and LF, or invalid Unicode, dead-letter the message with reason `Input.InvalidCharacters`. The payload is never rewritten.
3. Builds the execution context, origin `integration-event`: `Actor` is the consuming service's system principal; `Tenant` and correlation id come from the envelope; `Initiator` comes from `yafinitiator` when present. It starts a `process` activity **linked** to the producer's trace context.
4. For each handler of that type, in its own DI scope and unit of work:
   - inserts `(consumer, message_id)` into `yaf_inbox` (unique). A conflict means "already handled": skip and acknowledge;
   - runs the handler; its effects, the inbox row, any outbox rows and process state commit together;
   - a failed `Result` or an exception rolls back, inbox row included.
5. Settles the message: `Ack` when all handlers succeeded or were duplicates; otherwise `Retry` (the transport's redelivery with backoff) until the transport's delivery limit, then dead-letter. A handler may return a result carrying `MessagingErrors.Poison` to dead-letter at once.

**Who a handler runs as.** A consumer never runs as the user named in the envelope. Authorization is decided on the `Actor`, the service's own system principal; the `Initiator` is a reference (kind and id) used for audit rows, stamps and correlation, and grants nothing. A handler is an entry point: it may work on repositories directly, or dispatch a request through `IDispatcher`, and then only a `[SystemOnly]` one (`[UserScoped]` requests are refused from a consumer). A handler that needs the initiating user's present rights asks `IPrivilegeSource` for that user explicitly. The broker is inside the trust boundary for the tenant id and the initiator (`09-security.md`); since the initiator carries no rights, a forged envelope cannot gain a user's permissions.

- `consumer` is a stable string from `[Consumer("catalog.reserve-seat")]` on the handler (default: handler type name; the attribute makes renames safe).
- Inbox rows are deleted after `Inbox:Retention` (default 14 days, MUST exceed the broker's maximum redelivery horizon; validated against transport metadata at startup where known).
- Handlers are still required to be safe under at-least-once delivery of *different* messages describing the same fact; the inbox only removes duplicates of the *same* message.
- Ordering: only per partition key, within one tenant (§3.1, amendment of 2026-12-11), and only when the transport supports it (capability `Ordering`). A handler that needs order checks a sequence or version carried in the event.

> **Amended 2026-12-12**, by the plan approved by the owner on 2026-12-12 (`specs/0028-messaging-rabbitmq/plan.md`, deviation 8): `Inbox:Retention` is not checked against "transport metadata" through the transport contract. The RabbitMQ adapter checks it at start against its own retry span, `Messaging:RabbitMq:MaxDeliveries` × `Messaging:RabbitMq:RetryDelay`, and fails the start when the retention is not above it. `IMessageTransport` gains no member for it.

> **Amended 2026-12-15**, by the owner's decisions of 2026-12-15 on long names (`specs/0032-jobs-cron-processes/plan.md`, decision log): a consumer name is at most 184 characters, so that the actor `system:consumer:<name>` fits the 200-character actor columns of the audit, business-event and security-event tables; a longer one fails the start, naming the handler and the fix. The existing bound of 200 stays; nothing is widened. A process manager's consumer name is `process:` and its namespace-qualified type name, and its class takes `[Consumer(name)]` for an explicit one (`04-application.md` §9).

## 5. Envelope

CloudEvents 1.0, structured JSON mode, as the canonical form stored in the outbox:

```json
{
  "specversion": "1.0",
  "id": "0193b2c4-…",
  "source": "urn:yaf:conference:catalog",
  "type": "conference.catalog.session-published.v1",
  "time": "2026-11-18T10:15:30.123Z",
  "datacontenttype": "application/json",
  "subject": "0193…",
  "traceparent": "00-4bf9…-00f0…-01",
  "tracestate": "…",
  "yaftenant": "…",
  "yafinitiator": "user:0192…",
  "yafcorrelation": "…",
  "yafpartition": "…",
  "data": { "sessionId": "…", "title": "…" }
}
```

- Extension attribute names are lower-case alphanumeric as CloudEvents requires. `traceparent`/`tracestate` follow the distributed tracing extension. Baggage is **not** propagated by default.
- `yafinitiator` (kind and id of the user who started the operation) is optional: it is absent when the operation was started by a system principal. It is a pseudonymous identifier of a person, so it counts as personal data in whatever stores the envelope.
- Transports MAY use binary mode (attributes as native headers) where the broker has a CloudEvents binding (AMQP, Kafka); SNS/SQS uses structured mode in the body, because of its attribute limit.
- Serialization: `System.Text.Json`, camelCase, enums as strings, UTC ISO 8601 with milliseconds, source-generated contexts per contracts assembly, unknown members ignored on read (forward compatibility), strict on required members.
- Payload protection: members classified `[SecretData]` are refused at publish (`YAF2004`); personal data allowed by attribute is sent as is (transport encryption is required: TLS-only endpoints, checked at startup outside Development).
- **Claim check**: when the serialized envelope exceeds `Messaging:ClaimCheckThreshold` (default 200 KB) or the transport's `MaxMessageBytes`, `data` is stored through `IClaimCheckStore` (an `IObjectStore` bucket/prefix with lifecycle expiry) and replaced by `{"claimCheck": "<key>"}` with `datacontenttype: application/vnd.yaf.claim-check+json`.

> **Amended 2026-12-09**, by the plan approved by the owner on 2026-12-09 (`specs/0027-messaging-core/plan.md`, deviation 15; Q1): until `YAF2004` comes with M10, the event registry refuses at host start an event type with a `[SecretData]` member, instead of at publish. `YAF2003` and `[AllowPersonalData]` also come with M10. Whether the claim check ships in 1.0 is an open question of M7's second plan (`18-build-plan.md` §2).

> **Amended 2026-12-12**, by the owner's answer of 2026-12-12 to Q1 (`specs/0028-messaging-rabbitmq/plan.md`, decision log; ADR-0046; deviation 4) and the plan approved by the owner on 2026-12-12: the claim check (`IClaimCheckStore`, `IObjectStore`, `FakeObjectStore`, `Messaging:ClaimCheckThreshold`) comes after 1.0, with the first object store (`18-build-plan.md` §6). ADR-0046 supersedes ADR-0012 decision 10 in part, its release timing only, and answers the open question that ADR-0043's consequences name. Until then a payload above the transport's limit (on RabbitMQ `Messaging:RabbitMq:MaxMessageBytes`) fails the publish, and the row parks after its attempts (§3.1). The TLS check of a broker endpoint is the RabbitMQ adapter's: outside Development the broker's URI must be `amqps://`, otherwise the start fails naming the connection string. On RabbitMQ the envelope travels in structured mode, as the body with content type `application/cloudevents+json`; binary mode is not used.

## 6. Transport abstraction

```csharp
public interface IMessageTransport
{
    string Name { get; }                                   // "inmemory", "rabbitmq", "awssqs"
    TransportCapabilities Capabilities { get; }
    ValueTask PublishAsync(OutgoingMessage message, CancellationToken ct);       // completes when the broker confirmed
    ValueTask PublishBatchAsync(IReadOnlyList<OutgoingMessage> messages, CancellationToken ct);
    IAsyncDisposable Subscribe(SubscriptionSpec spec, MessageHandler onMessage);  // push; the transport owns polling
    ValueTask<TopologyReport> EnsureTopologyAsync(TopologyMode mode, CancellationToken ct);
    ValueTask<HealthCheckResult> CheckHealthAsync(CancellationToken ct);
}

public delegate ValueTask<Settlement> MessageHandler(IncomingMessage message, CancellationToken ct);
public enum SettlementKind { Ack, Retry, DeadLetter }

[Flags] public enum TransportCapabilities
{ None = 0, Ordering = 1, Deduplication = 2, NativeDelay = 4, LongDelay = 8, Batching = 16, DeadLetter = 32, Sessions = 64 }
```

- `OutgoingMessage`: id, type, body bytes, content type, headers, partition key, deduplication id, not-before. `IncomingMessage`: the same plus delivery count, enqueued time, native handle.
- **Topology model** (the same for every transport): one *topic* per producing context (`<app>.<context>.events`); one *queue/subscription* per consuming service, bound to the topics it listens to, filtered by `type` where the broker can filter. Names come from `MessagingOptions` (`App`, `Service`) and can be overridden per environment.
- `TopologyMode`: `Provision` (create what is missing; Development and tests), `Validate` (fail startup when something is missing; default elsewhere), `None`.
- Capabilities drive behaviour instead of hiding differences:
  - No `NativeDelay`/`LongDelay` for a requested delay → the relay holds the row (`not_before`) and publishes when due.
  - `Ordering` requested by a publisher (`PartitionKey` set) on a transport without it → startup error unless `Messaging:AllowUnordered` is set.
  - No `DeadLetter` → the runtime parks the message in `yaf_inbox_dead` instead.
- Selecting a transport is one registration plus configuration; application code is unchanged:

```csharp
builder.AddYafMessaging(m => m
    .UseOutbox<CatalogDbContext>()
    .UseInbox<CatalogDbContext>()
    .PublishEventsFrom(typeof(SessionPublishedV1).Assembly)
    .AddHandlersFrom<ApplicationModule>()
    .UseTransportFromConfiguration());       // Messaging:Transport = InMemory | RabbitMq
```

Each transport package registers itself under its name with keyed DI; `UseTransportFromConfiguration` resolves the configured key and fails at startup naming the missing package when it is not referenced.

> **Amended 2026-12-09**, by the owner's option (a) of 2026-12-09 (`specs/0027-messaging-core/plan.md`, decision log; deviation 17): on a transport without `DeadLetter`, a message the runtime dead-letters is written to `yaf_inbox_dead` (at `Inbox:MaxDeliveries` or on poison). A message with a readable tenant is written in a scope of that tenant, with no elevation. A message with no readable tenant (an unreadable envelope, a missing or malformed `yaftenant`, the empty tenant id included) is stored with the empty tenant id (the all-zero UUID of `05-persistence.md` §6) under one standing elevation of the consumer runtime, `Principal.System("inbox-dead-letter")` with reason `inbox-dead-letter`, opened when the consumer starts and only on such a transport. It is written by a direct `INSERT` that does not pass `TenantInterceptor`; the column stays `NOT NULL` and the policy of `05-persistence.md` §4 is unchanged. No execution context may hold the empty tenant id, so such a row is visible only to an elevated scope. No handler runs for it, and `tenant.violation` is raised (`09-security.md` §5).

> **Amended 2026-12-12**, by the owner's amendment of 2026-12-12 and the owner's answers of 2026-12-12 to Q5, Q6 and Q9 (`specs/0028-messaging-rabbitmq/plan.md`, decision log; ADR-0046; deviations 3, 7 and 10):
>
> - **Topology by convention.** Every name is derived, none is configured, and nothing has to be created before a host can use it: the producer's topic is `<Messaging:App>.<Messaging:Service>.events`; a consumer's source topics are the first two segments of each wire name it handles; its queue is `<app>.<service>`, bound once per wire name. `TopologyMode` defaults to `Provision` in every environment, not only in Development and tests. `Validate` (fail the start when something is missing) and `None` (ask the broker nothing) are opt-ins, for a broker managed elsewhere or a broker account that may not create anything. ADR-0046 supersedes ADR-0012 decision 9 in part: its default of `Provision` in Development and tests and `Validate` elsewhere. A broker account in production therefore needs the right to create the exchanges and queues, or the deployment sets `Validate`.
> - **Who creates what.** `EnsureTopologyAsync(mode)` creates or checks the publishing side at start (on RabbitMQ the host's topic exchange). `Subscribe(spec)` creates or checks the consuming side (the queue, its dead-letter queue, the source topics and the bindings) as `SubscriptionSpec.Topology` says, returns once the subscription can receive, and throws, naming what failed, when it cannot, so the host's start fails. The consumer runtime sets `SubscriptionSpec.Topology` (default `Provision`) from `Messaging:Topology`. A later transport (SNS/SQS, Service Bus) plugs into the same two members; there is no other topology interface.
> - **An event published under another service's name** (its wire name's first two segments differ from `<Messaging:App>.<Messaging:Service>`) is a warning at start, log `PublishedEventOffTopic` (5013), naming the wire name, the topic it is published to and the topic its consumers bind. It is not refused.
> - `Messaging:AllowUnordered` (ADR-0012 decision 8) and its startup error are not built: no 1.0 transport lacks `Ordering`. They come with a transport that needs them.
> - A requested delay is held by the relay on every transport, also on one with `NativeDelay`; handing `NotBefore` to a transport comes with a transport that needs it.

> **Amended 2026-12-14**, by the owner's option (a) of 2026-12-13 on #1592 (`specs/0028-messaging-rabbitmq/plan.md`, deviation 13; recorded by `specs/0030-m7-followups/plan.md`, T1): on RabbitMQ, `Validate` checks that the source exchanges, the queue and `<queue>.dead` exist. It does not check the bindings or the queues' arguments: AMQP 0-9-1 has no passive bind, and a passive declare does not compare arguments. "Fail startup when something is missing" reads in this sense for RabbitMQ.

### 6.1 Transport mapping

The first release ships two transports: in-memory (in `YAF.Infrastructure`) and RabbitMQ (`YAF.Messaging.RabbitMq`). The AWS SNS + SQS column describes `YAF.Messaging.AwsSqs`, planned for a later release (below).

| | In-memory | RabbitMQ | AWS SNS + SQS |
|---|---|---|---|
| Topic | in-process channel | topic exchange | SNS topic (FIFO when ordering is on) |
| Consumer queue | channel per service | quorum queue bound by routing key = type | SQS queue subscribed with raw delivery and a `type` filter policy |
| Partition key | honoured | consistent-hash exchange or single active consumer | `MessageGroupId` |
| Dedup id | honoured | none (inbox only) | `MessageDeduplicationId` (FIFO) |
| Delay | honoured | held by the relay (no plugin required) | `DelaySeconds` up to 15 min; longer held by the relay |
| Retry | immediate, bounded | nack with requeue through a delay queue (TTL + DLX) | visibility timeout with backoff; extended while handling |
| Dead letter | in-memory list (inspectable in tests) | DLX, `x-delivery-limit` | redrive policy to a DLQ |
| Publish confirm | n/a | publisher confirms | HTTP 200 |
| Max size | unlimited | configured | from quota metadata |
| Local run | built in | RabbitMQ container, the dev host's default (`14-dev-host-and-templates.md`) | LocalStack, opt-in |

**Later release.** `YAF.Messaging.AzureServiceBus` (topics, subscriptions with SQL or correlation filters, `SessionId` as partition key, `MessageId` duplicate detection, `ScheduledEnqueueTime`, the built-in dead-letter queue) is planned and not part of 1.0. The contract, the capability flags (`Sessions` exists for it) and the conformance suite are written so that it, or an app's own transport, is added as a package without a breaking change.

**Later release.** `YAF.Messaging.AwsSqs` is planned and not part of 1.0. The AWS adapter uses the AWS SDK clients directly (not a higher-level messaging framework), so envelope, retries and settlement stay YAF's. Credentials come from the SDK's default chain; LocalStack is enabled by configuration (`Aws:LocalStack:Enabled`, endpoint) only when the environment is Development or Testing.

The in-memory transport is a real implementation of the contract (delivery count, retry, dead-letter list, ordering), isolated per host instance, with test hooks `WaitForIdleAsync()` and `DeadLetters`.

> **Amended 2026-12-09**, by the owner's answer of 2026-12-09 to Q10 (`specs/0027-messaging-core/plan.md`, decision log; deviation 11): the in-memory transport's test hooks (`WaitForIdleAsync`, `DeadLetters`, reading what was published, delivering an event to the host, redelivering) are internal to `YAF.Infrastructure`, not public members of the transport. `YAF.Testing.Integration` reaches them through a grant of internals listed in ADR-0042 (plan 0027, T2) and offers them to tests as `factory.Messaging` (`15-testing.md` §3.2). Application code cannot name them. The transport is valid for tests and single-service runs.

> **Amended 2026-12-11**, by the owner's option (a) of 2026-12-10 on #1442 (`specs/0029-messaging-followups/plan.md`, deviation 2; `specs/0027-messaging-core/plan.md`, decision log): the outbox does not carry `PublishOptions.DeduplicationId`. `yaf_outbox` (§3) has no column for it and the envelope (§5) no attribute, so an event published through `IIntegrationEventPublisher` reaches no transport with a deduplication id, and the inbox is its only deduplication. The row "Dedup id" holds for a message handed to a transport directly. A nullable column may come with the SQS FIFO adapter after 1.0, as a non-breaking change that needs a migration in every app.

> **Amended 2026-12-12**, by the owner's answer of 2026-12-12 to Q5 (`specs/0028-messaging-rabbitmq/plan.md`, decision log; deviation 2) and the plan approved by the owner on 2026-12-12. The column RabbitMQ reads:
>
> - **Partition key:** single active consumer. The service's quorum queue has one active consumer at a time, which handles at most one message of a key at once; a service therefore consumes on one instance at a time. The consistent-hash exchange is not used.
> - **Retry:** in the consumer, in place: the transport holds the delivery, waits `Messaging:RabbitMq:RetryDelay` and hands the message to the handler again, so a later message of the key cannot pass it. No delay queue (TTL + DLX).
> - **Dead letter:** at `Messaging:RabbitMq:MaxDeliveries`, or when the runtime dead-letters a message, the transport publishes a copy to the queue `<queue>.dead` with its reason, then acknowledges the original. `x-delivery-limit` and a dead-letter exchange routing to `<queue>.dead` stay as the broker's backstop.
> - **Envelope and publish:** structured mode (§5); messages are published with `mandatory` false, so an event with no consumer yet does not fail its publish. Messages published before a consuming service first started are not kept, since its queue does not exist yet.
> - **Max size:** `Messaging:RabbitMq:MaxMessageBytes` (default 16 MiB, RabbitMQ 4's default).
> - **Local run:** the sample's AppHost starts RabbitMQ (`14-dev-host-and-templates.md` §1); tests take it from Testcontainers (§6.2).

### 6.2 Transport conformance suite

`TransportConformance` in `YAF.Testing.Integration` is an abstract xUnit suite every adapter's test project derives from (an app's own transport can derive from it too), run against the real broker in a container: publish/receive round trip, at-least-once redelivery after handler failure, dead-lettering after the limit, poison message, ordering per key (if capable), delay (if capable), topology validate/provision, large message via claim check, health check, graceful shutdown (in-flight messages are finished or returned).

> **Amended 2026-12-12**, by the owner's answer of 2026-12-12 to Q1 and the owner's amendment of 2026-12-12 (`specs/0028-messaging-rabbitmq/plan.md`, decision log; deviations 4 and 5): the case "large message via claim check" comes with the claim check, after 1.0 (§5). The RabbitMQ run, `tests/Conformance.RabbitMq.Tests`, takes its broker from Testcontainers through `YafRabbitMqFixture` of `YAF.Testing.Integration` (`15-testing.md` §6), not from Aspire. The suite gains a case for the stop rule of §7.

## 7. Graceful shutdown and back-pressure

On `ApplicationStopping`: readiness fails, subscriptions stop taking new messages, in-flight handlers get `Messaging:ShutdownGrace` (default 20 s), then their messages are returned for redelivery. Concurrency per subscription is bounded (`MaxConcurrency`, default 8; 1 per partition key when ordered). The relay stops claiming and releases its claims.

> **Amended 2026-12-12**, by the plan approved by the owner on 2026-12-12 (`specs/0028-messaging-rabbitmq/plan.md`, decision log; `18-build-plan.md` §2, item (ii) of the amendment of 2026-12-11): a transport never abandons a handler. Disposing a subscription stops new deliveries, then returns only after each handler in flight has returned and its settlement is recorded; messages not settled are returned to the broker. A handler that ignores cancellation holds the stop until the host's shutdown timeout, after which the process ends and the broker returns its unacknowledged message. "Finished or returned" in §6.2 reads in this sense.

## 8. Acceptance criteria

- Outbox: a rolled-back command publishes nothing; a committed one is published exactly once under normal operation and at least once when the relay crashes between publish and mark; two relays never publish the same row concurrently; per-key order, per tenant and key (§3.1, amendment of 2026-12-11), holds with two relays; parking after max attempts; a parked row blocks its partition key until released or discarded, and does not block it with `SkipAndContinue`; the relay publishes rows of several tenants while a request of tenant A cannot read tenant B's outbox rows; a classified payload is not readable in the row.
- Inbox: the same message delivered twice changes state once; handler failure leaves no inbox row; two handlers for one event are independent.
- Envelope: golden-file test of the JSON; trace link from consumer span to producer span.
- Identity on consume: the handler's `Actor` is the service's system principal and its `Initiator` is the publishing user; an envelope forged with another user's id gains none of that user's permissions; dispatching a `[UserScoped]` request from a handler is refused; a payload with a control character is dead-lettered unchanged.
- Conformance suite green for in-memory and RabbitMQ on every run.
- Switching the sample between transports changes configuration only (a CI matrix job runs the sample's messaging tests per transport).

> **Amended 2026-12-09**, by the owner's answer of 2026-12-09 to Q8 (`specs/0027-messaging-core/plan.md`, decision log; deviation 2; ADR-0043): §6.1 ships the in-memory and RabbitMQ transports; `YAF.Messaging.AwsSqs` and its LocalStack run come after 1.0, as Azure Service Bus does (`18-build-plan.md` §6), and with them the SQS conformance run of §8.
