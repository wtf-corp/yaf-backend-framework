# 0027 — Core messaging: research

What plan 0027 relies on outside this repository, with the source and the version checked on 2026-12-09. Each implementer checks again what its ticket uses and records a difference as a comment on the ticket.

## 1. CloudEvents 1.0.2

Sources: `https://github.com/cloudevents/spec/blob/v1.0.2/cloudevents/spec.md`, `.../formats/json-format.md`, `.../extensions/distributed-tracing.md` (tag `v1.0.2`).

- Required attributes: `id`, `source` (URI-reference), `specversion`, `type`. Optional: `datacontenttype`, `dataschema`, `subject` (non-empty when present), `time` (RFC 3339).
- Attribute names "MUST consist of lower-case letters ('a' to 'z') or digits ('0' to '9')" and should not exceed 20 characters. `yaftenant`, `yafinitiator`, `yafcorrelation` and `yafpartition` of `06` §5 meet both.
- JSON format: every attribute is a member of one JSON object; extensions are top-level members; with a JSON content type the `data` value is stored "directly as a JSON value", not as a string; `data_base64` is for binary data and excludes `data`; the media type is `application/cloudevents+json`; a reader treats a missing `datacontenttype` as `application/json`.
- Distributed tracing extension: `traceparent` (required by the extension) and `tracestate` (optional), as W3C Trace Context defines them. It "is not intended to replace the protocol specific headers for tracing".
- Size: intermediaries must forward events of 64 KB or less. The claim check of `06` §5 is the answer for larger ones; it is plan 0028's.

Used by: T14 (envelope), T17 (the stored form of a protected payload).

**Consequence for T17.** A payload protected at rest is stored in the row's envelope as a JSON string (`"data": "yaf1:…"`), while the data of an integration event is always a JSON object. The stored form is therefore not a valid structured-mode event with a JSON content type. That is intended: the relay restores the object before the envelope leaves the service, and only the restored form is published.

## 2. OpenTelemetry messaging semantic conventions

Sources: `https://github.com/open-telemetry/semantic-conventions/blob/v1.37.0/docs/messaging/messaging-spans.md` (the version of `TelemetryCatalog.SchemaUrl`), and the current page `https://opentelemetry.io/docs/specs/semconv/messaging/messaging-spans/`.

- Status: Development, in both. `18` §4 lists the names as an open point with the default "use the current convention behind constants".
- Version 1.37.0: `messaging.system` (required), `messaging.operation.name` (required), `messaging.operation.type` (`send`, `process`, …), `messaging.destination.name`, `messaging.message.id`, `messaging.consumer.group.name`, `error.type` (stable; only on failure).
- The current page names the system attribute `messaging.system.name`. The names changed after 1.37.0.
- Span name: `{messaging.operation.name} {destination}`. Kinds: `send` is `PRODUCER` when it is the creation context, `process` is `CONSUMER`.
- "Process" spans link to the creation context of each message; links are the default way to correlate producer and consumer.

Decision (plan, decision log): `MessagingSemantics` holds the names of version 1.37.0, the version `TelemetryCatalog.SchemaUrl` declares, so `messaging.system` as `12` §4 writes it, plus `messaging.operation.name`, which that version requires and `12` §4 does not list. A later schema version changes one file.

Used by: T20, T23.

## 3. PostgreSQL: `FOR UPDATE SKIP LOCKED`

Source: `https://www.postgresql.org/docs/current/sql-select.html`, "The Locking Clause" (the page of PostgreSQL 19; the clause exists since 9.5). The version of the test container is the one `YafPostgreSqlFixture` pins; T30's implementer records it.

- "With `SKIP LOCKED`, any selected rows that cannot be immediately locked are skipped. Skipping locked rows provides an inconsistent view of the data, so this is not suitable for general purpose work, but can be used to avoid lock contention with multiple consumers accessing a queue-like table."
- At read committed, `ORDER BY` with a locking clause sorts first and locks second; a row whose ordering column changed while the statement waited may appear out of order. With `SKIP LOCKED` the statement does not wait, and the ordering column of the claim is `id`, which never changes.
- A row another relay holds locked is skipped. It is still "an earlier unpublished row of the same partition key", so the `NOT EXISTS` of the claim keeps later rows of that key out of the batch. T30 tests this with two relays.

Not verified here, for T30's implementer: that the `NOT EXISTS` sub-select sees a row another transaction has claimed and not yet committed as unpublished. It reads committed data, in which the row is unpublished whether or not the other claim has committed, so the expectation is yes. `OutboxClaimTests.TwoRelays_KeepTheOrderOfAKey` proves it.

## 4. .NET

Source: Microsoft Learn, .NET API browser; the SDK is the one `global.json` pins.

- `Guid.CreateVersion7()` and `Guid.CreateVersion7(DateTimeOffset)` (.NET 9 and later): the first 48 bits are the Unix time in milliseconds, the rest is random. Two ids created in the same millisecond are not ordered by creation. T16 therefore creates the ids of one unit of work with strictly increasing timestamps.
- `System.Threading.Channels`, `System.Text.Json` and `System.Diagnostics.ActivityLink` are part of `Microsoft.NETCore.App`. `Microsoft.Extensions.Hosting.Abstractions` (`BackgroundService`, `IHostApplicationLifetime`) is on the allow-list row of `YAF.Infrastructure` (ADR-0003: `Microsoft.Extensions.*` hosting). No package is added.
- Keyed services (`AddKeyedSingleton`, `GetRequiredKeyedService`, .NET 8 and later) carry the transports by name, as `06` §6 asks.
- EF Core: `IDbContextTransaction.CreateSavepointAsync`, `RollbackToSavepointAsync` and `SupportsSavepoints` (EF Core 5 and later). T31 inserts the inbox row behind a savepoint, so that a unique violation does not abort the handler's transaction.

Not verified here, for T31's implementer: that Npgsql's transaction reports `SupportsSavepoints` as true under the execution strategy `AddYafPostgres` configures. If it does not, the ticket stops with a comment. The alternative has a known shape, and taking it is a plan update, not the implementer's choice: a public port `IInboxInsert` in `YAF.Persistence.EfCore.Messaging` (`ValueTask<bool> TryInsertAsync(string consumer, Guid messageId, TenantId tenant, CancellationToken ct)`), declared with T26's contracts beside `IOutboxClaims`; `EfInboxStore` (T31) calls it in the unit of work's transaction; `YAF.Persistence.EfCore.PostgreSql` implements it with `INSERT … ON CONFLICT DO NOTHING` and registers it in `AddYafPostgres`, in a ticket of its own after T31. `IInboxStore` keeps one implementation.

## 5. This repository

Checked at 0591dc4:

- No messaging type exists in `src/`: a search for `IntegrationEvent`, `Outbox`, `Inbox` and `IMessageTransport` finds only `KeyPurposes.Messaging` and comments.
- No Aspire project or package exists: a search of every `.csproj`, `.props`, `.slnx` and `.cs` file for `Aspire` finds nothing. `YAF.Aspire.Hosting` and the sample's AppHost are described in `14` §1 and scheduled for M13 (`18` §2).
- `YAF.Infrastructure` is not on the allow-list of ADR-0041, so it cannot see `IExecutionContextScopeFactory`. `YAF4004` already exempts the assembly name `YAF.Infrastructure` (`src/Analyzers/Context/ExecutionContextAnalyzer.cs`).
- `EfUnitOfWork<TContext>.RunAttemptAsync` always begins a transaction; a request dispatched inside a running unit of work would begin a second one on the same connection.
- `core.authorization.system_actor` exists (`AuthorizationErrors.SystemActor`): a system principal that sends a `[UserScoped]` or `[RequiresPermission]` request is refused today.
- `Session.Schedule` is `Period?`, and `Session.Publish` does not require it.
- The sample has one service, Catalog, on minimal APIs. `YAF.Http.Controllers` does not exist (M9).
