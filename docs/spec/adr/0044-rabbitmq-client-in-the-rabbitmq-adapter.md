# ADR-0044 — The RabbitMQ client in the RabbitMQ adapter

> **Status** Proposed
> **Date** 2026-12
> **Deciders** maintainers

## Context

ADR-0012 decision 11 and ADR-0043 make RabbitMQ the one broker of the first release besides the in-memory transport. ADR-0006 puts it in an adapter package of its own, `YAF.Messaging.RabbitMq`, which isolates one vendor dependency. Plan 0028 builds that package (T10–T19). It needs an AMQP 0-9-1 client, and no package YAF references today provides one.

ADR-0003 lets a vendor dependency live in an adapter package named after the vendor. Hard rule 4 of `AGENTS.md` and ADR-0003's guidance ask for an ADR for every new dependency. The owner agreed to this one on 2026-12-12 (plan 0028, decision log, Q4 and the owner's amendment).

Verified on nuget.org on 2026-12-12 (`specs/0028-messaging-rabbitmq/research.md` §1), and again from the package's nuspec when this ADR was written:

- `RabbitMQ.Client` 7.3.0, released 2026-11-23. Licence `Apache-2.0 OR MPL-2.0`, a choice between two permissive licences. Targets `netstandard2.0` and `net8.0`. 7.2.2 was the version before.
- An app on `net11.0` gets the `net8.0` group. That group depends on `System.Diagnostics.DiagnosticSource` (≥ 9.0.4), `System.IO.Pipelines` (≥ 8.0.0) and `System.Threading.RateLimiting` (≥ 8.0.0), each MIT.
- `Aspire.Hosting.RabbitMQ` 17.0.1, which `YAF.Aspire.Hosting` will reference (ADR-0045, written by plan 0028's T3), asks for `RabbitMQ.Client` ≥ 7.2.2. So one pin at 7.3.0 serves both.

The client's API at tag `v7.3.0` (connection factory, channels with publisher confirmations, `BasicPublishAsync`, ack and nack, the declarations, the async consumer) is in research §2.

## Drivers

1. The envelope, the settlement, the topology rules and the delivery guarantees stay YAF's (ADR-0012 decisions 3, 8, 9). The broker library must not bring a handler model, a pipeline or an outbox of its own.
2. Permissive licences only (ADR-0003, licence policy).
3. The vendor dependency reaches only an app that references the adapter (ADR-0006).
4. Publisher confirms, quorum queues and TLS are needed (`spec/06-messaging.md` §5, §6.1), and automatic recovery of the connection (`specs/0028-messaging-rabbitmq/research.md` §2).
5. Few transitive packages.

## Options considered

| Option | For | Against |
|---|---|---|
| **A — `RabbitMQ.Client` directly, in `YAF.Messaging.RabbitMq`** (chosen) | The broker vendor's own .NET client. It gives what the adapter needs (confirms, quorum queue arguments, `amqps`, recovery) and no messaging model on top. A permissive licence and three MIT dependencies. The same choice as ADR-0012 made for AWS: the vendor's client directly, so the envelope and the settlement stay YAF's | YAF writes and tests the topology, publishing, consuming and settlement code itself (T13–T17). It also follows the client's major versions |
| B — a higher-level messaging library over RabbitMQ (a bus framework or a convenience wrapper) | Less adapter code; topology and consumers included | Refused by ADR-0003 ("own the contracts, plug the engines") and by ADR-0012's options, which refused a full messaging framework for every broker and chose the vendor's client for AWS. Such libraries bring their own handler model, serialization, retry and often an outbox, which compete with YAF's pipeline and unit of work. Some leading ones moved to commercial licences between major versions (ADR-0003, Context). It would still depend on `RabbitMQ.Client` underneath |
| C — an AMQP 0-9-1 client written by YAF | No third-party package | A wire protocol client with TLS, framing, heartbeats and recovery is the kind of code ADR-0003 says is never reimplemented, next to the database driver. A lot of code for no gain |

## Decision

1. `RabbitMQ.Client` 7.3.0 is a dependency of **`YAF.Messaging.RabbitMq` only**. Among the packages under `src/`, no other assembly references it.
2. `YAF.Messaging.RabbitMq` references YAF packages, `Microsoft.Extensions.*` and `RabbitMQ.Client` with the three packages it brings (Context). The adapter implements the public `IMessageTransport` (ADR-0012 decision 8) and keeps the client's types out of its public API: an app configures it through `Messaging:RabbitMq:*` and `ConnectionStrings:rabbit` by default (`spec/10-configuration.md` §2), never through a client type.
3. `YAF.Aspire.Hosting` may receive `RabbitMQ.Client` as a transitive package of `Aspire.Hosting.RabbitMQ` (ADR-0045). It does not use the client's types, so it does not reference the client's assembly.
4. Test projects under `tests/` and `samples/` are outside rule 1. They may reference `RabbitMQ.Client` to inspect a broker, as T12's tests do.
5. The version is pinned once, in `Directory.Packages.props` (T10), as the plan's `factory:delta` declares. The three transitive packages are not pinned unless a security fix requires it (ADR-0032).
6. No core package, sample default or template default requires the adapter. The in-memory transport stays the transport that needs nothing (ADR-0003, "Own implementation first").
7. ADR-0003's allow-list for core packages is unchanged, because the adapter is not a core package. This ADR supersedes nothing.

## Consequences

**Positive**

- The adapter speaks to RabbitMQ through the client the broker's maintainers ship and test. Confirms, quorum queues, TLS and recovery come from it.
- An app that does not reference `YAF.Messaging.RabbitMq` restores none of these packages.
- A client upgrade touches one package. The conformance suite (T19) shows whether the adapter still holds the contract.

**Negative / costs**

- YAF owns the topology, publishing, consuming, ordering, retry and shutdown code over the client (T13–T17), tested against a real broker in a container.
- Every client major means rework in the adapter. The client's async API and its recovery behaviour are things the adapter must get right; research §2 records what it relies on.
- An app that pins its own `RabbitMQ.Client` may meet a version conflict with YAF's pin.
- The dual licence is one more licence text in the notices of an app that ships the adapter.

## Enforcement

| Mechanism | What it checks |
|---|---|
| `tests/Architecture.Tests`, `DependencyTests.RabbitMqClient_IsReferencedOnlyByTheAdapter` (T10) | The vendor isolation rule of ADR-0003 and ADR-0006: among the built assemblies of the packages under `src/`, only `YAF.Messaging.RabbitMq` references `RabbitMQ.Client` |
| `DependencyTests.RabbitMqDependencies_AreAllowed` (T10) | `YAF.Messaging.RabbitMq` references only YAF assemblies, `Microsoft.Extensions.*`, `RabbitMQ.Client` and the .NET libraries |
| `Directory.Packages.props` and the plan's `factory:delta` `dependencies` | The pin is the declared one; another version or package is an undeclared delta (ADR-0034) |
| `PublicAPI.Shipped.txt` / `PublicAPI.Unshipped.txt` of the adapter | No client type in the public API (rule 2), checked by review of the API file |
| NuGet audit and `dependency-review` (ADR-0020, ADR-0032) | Known vulnerabilities of the client and its dependencies |
| Review | That no sample's or template's production code references `RabbitMQ.Client` (Guidance). No test checks the projects under `samples/` or `templates/` for it |
| CI licence check (ADR-0003, "Enforcement") | Not built yet; no workflow runs one (plan 0028, Q4). Until it exists the licences above are checked by hand, here and in research §1 |

## Guidance for agents

- Reference `RabbitMQ.Client` from `src/Messaging.RabbitMq` only, never from another package under `src/`, and never from a sample's or template's production code.
- Never expose a `RabbitMQ.Client` type in a public member of the adapter; when one seems needed, stop and ask: it must be in the plan's declared delta.
- Do not add a messaging library over RabbitMQ, or a second RabbitMQ package, on the strength of this ADR. It covers this package and the three it brings.
- Take the version from `Directory.Packages.props`. A new client major is a change of its own, with the conformance suite run against a real broker.
- Check a client member in its source at the pinned tag before using it (research §2); do not call one from memory.

## Related

- ADR-0003 — dependency policy, vendor isolation; ADR-0006 — adapter packages
- ADR-0012 — messaging and transports; ADR-0043 — RabbitMQ as the first release's broker
- ADR-0020 — supply chain; ADR-0032 — restore without lock files; ADR-0034 — declared guard changes
- ADR-0045 — test brokers and the sample's AppHost (`Aspire.Hosting.RabbitMQ`)
- `spec/06-messaging.md` §6, §6.1; `spec/01-repository-and-packages.md` §2
- `specs/0028-messaging-rabbitmq/plan.md` (Q4, T2, T10), `specs/0028-messaging-rabbitmq/research.md` §1, §2
