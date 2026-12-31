# Observability

A YAF service writes logs, spans and metrics through OpenTelemetry's model and the .NET APIs behind it: `ILogger`, `ActivitySource` and `Meter`. The framework emits the signals; the app decides where they go, through its service defaults and their exporters. Framework code never writes to the console.

Three things hold for every signal. It carries names, ids, error codes, counts and durations, never a request body, a result or a value a caller sent. Whatever classified value reaches it passes through one redaction policy. And its name or event id comes from one registry, <xref:YAF.Application.Telemetry.TelemetryCatalog>, from which the [telemetry reference](../reference/telemetry-reference.md) is generated, so the reference cannot drift from the code.

The types live in `YAF.Application` (`YAF.Application.Telemetry`), `YAF.Infrastructure` (`YAF.Infrastructure.Telemetry`, `YAF.Infrastructure.Redaction`, `YAF.Infrastructure.Health`), `YAF.Http` (`YAF.Http.Logging`), `YAF.Testing` and `YAF.Testing.Integration`.

This release emits the signals of the request pipeline, the unit of work, domain events, authorization, security events, startup, audit, key rings and re-encryption, messaging, and jobs and cron: the spans `yaf.job` and `yaf.cron` and the metrics `yaf.jobs.pending`, `yaf.jobs.lag`, `yaf.jobs.duration`, `yaf.jobs.failed`, `yaf.jobs.parked`, `yaf.cron.triggered` and `yaf.cron.skipped`. Those of audit are described in [The audit trail](persistence.md#the-audit-trail). The spans and metrics of retention and idempotency, the propagation of the correlation id to outgoing HTTP calls, and the service defaults of the solution template are in the specification and not built yet.

## Identity of a signal

- **Trace context** is W3C `traceparent` and `tracestate`. YAF defines no correlation or activity header of its own. With `UseYafHttp`, a response carries `traceresponse`, in the format of `traceparent`, with the request's trace id, span id and flags. A response sent before the step that adds it, such as the redirect to HTTPS, does not carry it, nor does the response to a request without a W3C `Activity`.
- **Correlation id.** A business-level id for a whole user operation. The HTTP middleware that begins the execution context reads it from the W3C `baggage` entry `yaf.correlation_id` when that is a non-empty GUID, and generates a new one otherwise. No other baggage entry is read. The id is part of the execution context, and the framework writes it to its spans and log records as `yaf.correlation_id`. Baggage never carries personal data.
- **Tenant and caller.** The execution context also gives `yaf.tenant_id`, `yaf.principal`, `yaf.initiator` and `yaf.origin` (see [Log scope and enrichment](#log-scope-and-enrichment)).
- **The service.** Its name and environment come from the host's application metadata, which the host sets with `UseApplicationMetadata`.

## Logging

### Rules for log calls

1. Log through source-generated methods only (`[LoggerMessage]`), grouped in a `static partial class Log` per feature. `ILogger.LogInformation(...)` and the other `LoggerExtensions` methods, and `System.Console`, are banned APIs in `src`; the build fails on them.
2. Each event has a stable id and name. Messages are constant templates; values are parameters.
3. Log names and ids, not values: request names, error **codes**, ids, counts and durations. Never a request body, a result, an error message with arguments, or an exception message built from data. Logs aim to hold no directly identifying data, but they are not free of personal data: a user id and a keyed hash of a personal value identify a person for as long as the mapping or the key exists. Logs are a store with a stated retention period.
4. Log an object only through `[LogProperties]` or <xref:YAF.Application.Telemetry.IRedactingFormatter>; both honour classification. `[LogProperties]` on a type with an unclassified property is analyzer error `YAF12001`.
5. Levels: `Debug` for diagnostics, including validation failures; `Information` for lifecycle and business milestones; `Warning` for handled anomalies such as a retry; `Error` for a failed operation that needs attention, logged **once**, where it is handled; `Critical` for a data integrity or security failure.

The request pipeline's <xref:YAF.Application.Pipeline.TelemetryMiddleware%602> follows these rules: it logs `Handling` and `Handled` at `Debug` with the request's name, and `Failed` with the name and the error codes. It does not log an exception; the entry point that handles it does, once (over HTTP, the exception handler of `YAF.Http`, event `Unhandled`). A request marked `[LogPayload]` (<xref:YAF.Application.Telemetry.LogPayloadAttribute>) is also logged at `Debug` as event `Payload`, through the redacting formatter, and only when a formatter is registered.

### Event-id ranges

Each package owns a range of event ids. <xref:YAF.Application.Telemetry.TelemetryCatalog> holds every id as a constant and the ranges in `EventIdRanges`; a test fails when an id falls outside its owner's range or two events share one.

| Owner | Range |
|---|---|
| `YAF.Application` | 1001–1999 |
| `YAF.Persistence.EfCore` | 2001–2999 |
| `YAF.Http` | 3001–3999 |
| `YAF.Security` (security events, whichever package records them) | 4001–4999 |
| `YAF.Infrastructure` | 5001–5999 |

The other ids are reserved. Every event with its id and name is in the [telemetry reference](../reference/telemetry-reference.md).

### Log scope and enrichment

The execution context opens one log scope when it begins, with:

| Value | Content |
|---|---|
| `yaf.tenant_id` | The tenant, when there is one |
| `yaf.principal` | `<kind>:<id>` of the actor: `anonymous`, `user`, `service` or `system`. A user's id goes through the `Personal` redactor, so the clear id is in no record |
| `yaf.initiator` | Kind and pseudonymised id of the user who started asynchronous work, when the context has one |
| `yaf.correlation_id` | The correlation id |
| `yaf.origin` | Where the work entered, such as `http` |

Trace and span ids come from the logging provider. `AddYafTelemetry`, which `AddYafInfrastructure` calls, enables log enrichment: each record carries the same values on the record itself, and the service's name and environment from the application metadata. The values are there even when a record is written from a buffer after its scope has ended.

### Sampling

With `Telemetry:Sampling:Enabled`, a record at `Information` or below written inside a trace that is not sampled is dropped, so the logs follow the sampling decision of the traces. A record outside any trace, or inside a sampled one, is kept. `Warning` and above are never sampled or dropped. Sampling is off by default.

## One redaction policy for all sinks

`AddYafRedaction()`, which `AddYafInfrastructure` calls, registers YAF's policy as the host's `IRedactorProvider` and enables redaction in logging. Every sink that asks the provider writes a value as its classification says:

| Classification | Written as |
|---|---|
| `[PublicData]`, `[InternalData]` | The value |
| `[SecretData]` | `***` |
| `[PersonalData]` | `<key id>:<base64 hash>`, an HMAC-SHA256 with the key `Redaction:Hmac:Key` |
| `[SensitivePersonalData]`, an unknown or foreign classification, a combination | Erased |

The same provider serves:

- span attributes: framework code sets an attribute that carries caller data only through <xref:YAF.Application.Telemetry.YafActivity>`.SetTag(name, value, classification)`, never through `Activity.SetTag`;
- the <xref:YAF.Application.Telemetry.IRedactingFormatter>, which writes an object as JSON with each member redacted by its classification, or its type's, and an unclassified member erased. `[LogPayload]` and the data of security events use it;
- the startup dump: when the host starts, after its startup checks, it logs once at `Information` the effective options of every section registered through `AddYafOptions` (event `EffectiveOptions`), written by the formatter, and the configuration fingerprint (event `ConfigurationFingerprint`), a hash in which secret and personal values are masked;
- the arguments of an error in a problem document.

A host without `AddYafRedaction` gets an erasing fallback from `AddYafApplication`: `Public` and `Internal` values pass, everything else is erased. Nothing classified reaches a sink in clear. A provider of the host's own is kept.

Outside Development a host without `Redaction:Hmac:Key` does not start. In Development a key is generated for the process and a warning (event `RedactionKeyGenerated`) says so; its hashes do not correlate with those of another process.

## Spans and metrics

One `ActivitySource` and one `Meter` per package, named as the package (the spans of messaging have a source of their own, `YAF.Infrastructure.Messaging`), created with the package's version and the schema URL `TelemetryCatalog.SchemaUrl`. Meters are created through `IMeterFactory`. Subscribe with `AddSource("YAF.*")` and `AddMeter("YAF.*")`.

| Span | Source | Display name | Attributes |
|---|---|---|---|
| `yaf.request` | `YAF.Application` | `yaf.request {RequestName}` | `yaf.request.kind` (`command`, `query`), `yaf.request.outcome`, `yaf.error.codes`, `yaf.correlation_id`, `yaf.tenant_id` |
| `yaf.uow` | `YAF.Persistence.EfCore` | `yaf.uow` | `yaf.uow.retries`, `yaf.uow.domain_events`, `yaf.correlation_id`, `yaf.tenant_id` |
| `yaf.domain_event` | `YAF.Application` | `yaf.domain_event {EventName}` | `yaf.correlation_id`, `yaf.tenant_id` |

All three are `Internal`; those of [messaging](#messaging) are not. Over HTTP the unit of work is a child of the request and the domain event a child of the unit of work. The outcome is `success`, the kind of the first error (`validation`, `not_found`, …) or `exception`. The status is `Error` only for an exception and for a `Failure` or `Unavailable` error; a business failure such as `Validation`, `NotFound` or `Conflict` leaves it unset and is read from `yaf.request.outcome`. HTTP server spans are ASP.NET Core's own.

| Metric | Instrument | Dimensions |
|---|---|---|
| `yaf.request.duration` | histogram (s) | `yaf.request.name`, `yaf.request.kind`, `yaf.request.outcome` |
| `yaf.authz.decisions` | counter | `outcome` |
| `yaf.security.events` | counter | `type`, `severity` |
| `yaf.uow.retries` | counter | |

Names are lower-case and dotted, units UCUM. A tenant id, a user id or any other high-cardinality value is never a dimension. The [telemetry reference](../reference/telemetry-reference.md) lists each span and metric with its owner.

### Messaging

A message is handled after the operation that published it has ended, so its spans start traces of their own and *link* to that operation through the envelope's `traceparent`. [Messaging](messaging.md) describes the outbox and the consumers. Both spans come from the source `YAF.Infrastructure.Messaging`:

| Span | Kind | When | Attributes |
|---|---|---|---|
| `send {topic}` | `Producer` | The relay publishes one outbox row | `messaging.system`, `messaging.operation.name`, `messaging.operation.type`, `messaging.destination.name`, `messaging.message.id`, `yaf.correlation_id` |
| `process {queue}` | `Consumer` | The consumer handles one delivered message | `messaging.system`, `messaging.operation.name`, `messaging.operation.type`, `messaging.destination.subscription.name`, `messaging.message.id`, `yaf.messaging.delivery_count`, `yaf.correlation_id` |

A span that fails has the status `Error` and `error.type`: the type of the exception, or the error code of a `Failure` or `Unavailable` result. The exception's message is left out, since it may quote the event. The attribute names follow version 1.37.0 of OpenTelemetry's messaging conventions, which are not stable yet.

| Metric | Instrument | Dimensions | Says |
|---|---|---|---|
| `yaf.outbox.pending` | gauge | `context` | Rows neither published nor discarded, parked ones included |
| `yaf.outbox.lag` | gauge (s) | `context` | The age of the oldest of them |
| `yaf.outbox.published` | counter | `type` | Rows sent |
| `yaf.outbox.failed` | counter | `type` | Failed attempts to send a row |
| `yaf.outbox.parked` | counter | `type` | Rows parked after their last attempt |
| `yaf.inbox.duplicates` | counter | `consumer` | Deliveries a handler had handled already |
| `yaf.messaging.process.duration` | histogram (s) | `consumer`, `outcome` (`handled`, `failed`, `poison`) | How long a handler took |
| `yaf.messaging.ignored` | counter | `type`, `reason` | Messages no handler of the service takes |
| `yaf.messaging.dead_lettered` | counter | `type`, `reason` | Messages the consumer gave up |

`context` is the service's `Messaging:Service`, and `type` the event's name on the wire. On `yaf.messaging.ignored` and `yaf.messaging.dead_lettered` a name the service does not know counts as `unknown`, so that no text of a sender becomes a dimension; `reason` is `no_handler` on the first. The two gauges are measured by the relay: a host without an outbox reports none. Alert on `yaf.outbox.parked`, on a growing `yaf.outbox.lag` and on `yaf.messaging.dead_lettered`. A dead letter by the transport's own delivery limit is not counted there: each failed delivery shows as outcome `failed`.

## Health

YAF contributes health checks with tags; the app maps one endpoint per tag, <xref:YAF.Infrastructure.Health.YafHealthTags>:

| Endpoint | Tag | Healthy when | Checks |
|---|---|---|---|
| `/health/live` | `live` | The process runs and every registered heartbeat is fresh. No dependency is checked | The liveness check of `AddYafInfrastructure` |
| `/health/startup` | `startup` | No migration of the context is pending, and the broker's topics and queues were checked at the start | The pending-migrations check of `AddYafDbContext`, the topology check of `AddYafMessaging` |
| `/health/ready` | `ready` | The database answers `SELECT 1`, no migration is pending, the host is not stopping and the broker is healthy. Degraded while an outbox row is parked or the oldest open row is older than `Outbox:LagThreshold` | The database and pending-migrations checks of `AddYafDbContext`, the shutdown check of `AddYafInfrastructure`, the transport and outbox checks of `AddYafMessaging` |

A failed startup check stops the host, so a host that answers has passed them. Each check has a timeout of 2 s, reads the database as the role the service runs as, and writes no description, exception or data: a provider's message may name a host, a port or a user. In Development the checks of messaging add a description. Old unsealed audit rows degrade readiness too, on the instance that holds the sealer's lock (see [The unsealed window](persistence.md#the-unsealed-window)).

A hosted loop registers a heartbeat with <xref:YAF.Infrastructure.Health.IHeartbeatRegistry> and calls `Beat()` on each tick. When it has not beaten for three intervals, liveness is unhealthy, so the platform restarts the stuck instance.

The Catalog service maps the three endpoints, anonymous, with the default writer, which answers with the status alone:

[!code-csharp[](../../samples/conference/src/Services/Catalog/Api/Program.cs#host)]

## HTTP logging and buffering

`AddYafHttp` keeps a request's path and query out of ASP.NET Core's records: it drops `RequestPath` from every log scope and raises the level of hosting's request records and the routing matcher's candidate records so that they are not written. Hosting's warnings and errors stay.

HTTP logging is off by default. `builder.AddYafHttpLogging()` turns it on: one record per request, after its response, with the method, the path, the status code, the duration and the allow-listed headers. `UseYafHttp` installs its middleware first, so a refused request is logged too. Whatever the app configures:

- request and response bodies are never logged, and the query string is dropped;
- route parameters are redacted in strict mode: each value goes through the redactor of its classification, and an unclassified one is redacted as unknown. Classify a parameter in `LoggingRedactionOptions.RouteParameterDataClasses`, `Public` to log it in clear. A request that matched no route is logged without its path;
- a header is logged only when it is allow-listed in `LoggingRedactionOptions.RequestHeadersDataClasses` or `ResponseHeadersDataClasses`, through the redactor of its classification. Both lists are empty by default.

`AddYafHttpLogging` also binds <xref:YAF.Http.Logging.LogBufferingOptions>. With `Telemetry:LogBuffering:Enabled`, the `Debug` and `Trace` records a request writes are held back: they are written, with the values of the request's execution context, when the request ends with a status of 500 or above, whatever caused it (an unhandled exception, or a `Failure` or `Unavailable` result), and dropped when it ends otherwise, a `4xx` included. `Information` and above are written as usual.

## Rules

1. Log through `[LoggerMessage]` methods with an event id in your range; never pass a value a caller sent, a request body, a result or an error message.
2. Log an object only through `[LogProperties]` on a classified type, or `IRedactingFormatter`. Classify every member.
3. Set a span attribute that carries caller data only through `YafActivity.SetTag` with its classification.
4. Take telemetry names and event ids from `TelemetryCatalog`. A name or an id there is a public contract: changing one is a breaking change.
5. Never put a tenant id, a user id or another high-cardinality value in a metric dimension, and never put personal data in baggage.
6. Log an exception once, where it is handled.
7. Give every hosted loop a heartbeat; never make liveness depend on a dependency.
8. Allow-list a header in HTTP logging only with its classification; never turn a body or a query string back on.

## Configuration

| Key | Default | Meaning |
|---|---|---|
| `Telemetry:Sampling:Enabled` | `false` | Drop `Information` and below inside a trace that is not sampled. Registered by `AddYafTelemetry`. |
| `Telemetry:LogBuffering:Enabled` | `false` | Hold back a request's `Debug` and `Trace` records and write them only when it ends with a status of 500 or above. Registered by `AddYafHttpLogging`. |
| `Redaction:Hmac:Key` | none | The HMAC key for `[PersonalData]`: base64, at least 44 characters. A secret from the secret store; required outside Development. |
| `Redaction:Hmac:KeyId` | none | The id written before each hash; required when the key is set. |

Every section is validated when the host starts, and a wrong value stops the host naming the key.

## Testing it

<xref:YAF.Testing.LogAssert>`.ContainsNo(logs, value)` asserts that no record of a `FakeLogCollector` contains a value, in its message, its state, its scopes or its exception messages. A failure names each record by its category and event id, never the value.

<xref:YAF.Testing.Integration.YafWebApplicationFactory%602> collects what its app emits: `Logs` (every record from `Debug` up), `Spans` (the spans of the `YAF.*` sources that ended in the app's requests) and `Metrics` (the measurements of the `YAF.*` meters). The sample's `TelemetryTests` use them to prove, for one command over HTTP, the span tree of request, unit of work and domain event, the correlation id on every span and record, no classified value in any attribute or record, no clear user id in any record, and the security counter for a refused token.

The log leak suite, <xref:YAF.Testing.Integration.Security.LogLeaks%602>, sends the app's own requests with new <xref:YAF.Testing.Integration.Security.LeakMarkers>: a synthetic e-mail address, a synthetic name and a secret. Its tests fail when a marker appears in a log record, a span attribute or a metric tag, or the bearer token in a log record. A service inherits it and names its probes. The Catalog service's:

[!code-csharp[](../../samples/conference/tests/Catalog/Api.IntegrationTests/Security/CatalogLogLeaks.cs)]

The sample's `HealthTests` call the three endpoints. The liveness and shutdown checks are tested with a test clock and a stopping host in `YAF.Infrastructure`'s tests, the database checks against a database that is up and a closed port.

- Run the log leak suite against every service, with probes that carry the markers wherever the service takes personal data or secrets.
- Assert on spans by `TelemetryCatalog`'s names, and on log records by event id, never by message text.
- Test a new log event's id against its package's range; the catalogue's tests do this for the framework.
