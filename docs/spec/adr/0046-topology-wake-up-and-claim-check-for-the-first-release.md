# ADR-0046 — Messaging topology, outbox wake-up and claim check for the first release

> **Status** Proposed
> **Date** 2026-12
> **Deciders** maintainers
> **Supersedes** in part: 0012 decision 9 (the default topology mode), decision 4 (the connection the relay listens on) and decision 10 (when the claim check ships)

## Context

ADR-0012 decided the messaging design before its broker adapter was planned. Plan 0028 (`specs/0028-messaging-rabbitmq/plan.md`) plans that adapter, the first real broker of 1.0 (ADR-0043, ADR-0044), and the owner settled three points of ADR-0012 differently on 2026-12-12 (plan 0028, decision log, Owner's questions Q1 and Q8, deviations 1, 4 and 10). The review of the pull request that writes those answers into the specification found that it changed ADR-0012 with no record that supersedes it; on 2026-12-13 the owner asked for this ADR (pull request #1606, comment 7662029996). It holds three narrow changes to one record, the way ADR-0043 changed ADR-0012 decision 11.

**Topology.** ADR-0012 decision 9 has three modes: `Provision` in Development and tests, `Validate` by default elsewhere, `None`. Under `Validate` every topic and queue must exist before a host can start. The owner's amendment of 2026-12-12 to plan 0028: "topics to publish to / subscribe to should be auto created / configured by convention; one should never preconfigure them in order to make them usable".

**Wake-up.** ADR-0012 decision 4 lets the relay use `LISTEN/NOTIFY` on a session-mode connection: on `ConnectionStrings:<name>-direct` when the main connection goes through a transaction-mode pooler, otherwise, by implication, on the main connection. A transaction-mode pooler cannot be detected from a connection string, so the relay cannot tell which case it is in; a `LISTEN` sent through such a pooler holds no session of its own, and its notifications are lost without an error. ADR-0010 ("Connection pooling") already sends `LISTEN/NOTIFY` to the direct string, with polling as the fallback; ADR-0013 states the same rule for the job runners' wake-up and the singleton guard.

**Claim check.** ADR-0012 decision 10 stores a large envelope's `data` through `IClaimCheckStore`. ADR-0043 moved `YAF.Storage.AwsS3` after 1.0, so 1.0 has no object store, and its consequences leave open whether the claim check ships in 1.0.

## Drivers

- What the owner decided for 1.0 is what is built and verified for it.
- A host works without preconfigured broker resources; a deployment that manages them itself can still say so.
- No setting that silently does nothing: the relay never listens where a notification can be lost without a sign.
- A part moved after 1.0 comes later as an addition, without a breaking change.

## Options considered

**Topology mode** (decision 9):

1. **`Validate` outside Development, as ADR-0012 says.** A production broker credential needs no configure rights, and a missing resource fails the start. Not chosen: every topic and queue must be created before a host can use it, which the owner ruled out.
2. **`Provision` in every environment; `Validate` and `None` opt-ins** — chosen, the owner's amendment. Cost: the broker account needs configure rights (declare exchanges and queues), or the operator sets `Validate`.

**The connection the relay listens on** (decision 4):

1. **Listen on the main connection when no direct one is set** (Q8 (b)). Low latency on a host with no pooler and one connection string. Not chosen: behind an undetected transaction-mode pooler the listener receives nothing while the host believes it listens.
2. **Listen only on `ConnectionStrings:<name>-direct`, with or without a pooler; without it, poll and say so** (Q8 (a)) — chosen, confirmed by the owner.

**When the claim check ships** (decision 10):

1. **The port only in 1.0** (Q1 (a)): `IClaimCheckStore`, `IObjectStore`, a fake store and `Messaging:ClaimCheckThreshold`; an app brings its store. Not chosen: an API no one can use without writing a store.
2. **The port plus a store on PostgreSQL** (Q1 (b)). Not chosen: a framework table with a migration in every app, and large blobs in the outbox's database.
3. **After 1.0, with the first object store** (Q1 (c)) — chosen, the owner's answer. Integration events carry ids, not documents (`spec/06-messaging.md` §2).

## Decision

1. **Topology.** `Messaging:Topology` defaults to `Provision` in every environment. `Validate` (fail the start when something is missing) and `None` are opt-ins set by configuration. The consuming side (queue, dead queue, source topics, bindings) is created or checked when the transport subscribes, in the mode `SubscriptionSpec.Topology` carries. The rest of ADR-0012 decision 9 (one topic per producing context, one queue per consuming service, the three modes) stands.
2. **Wake-up.** The relay listens for `NOTIFY yaf_outbox` only on `ConnectionStrings:<name>-direct`, never on the main connection string, whether or not a pooler is in front of it. `NOTIFY` is sent after the commit on a short-lived connection from that string. Without the direct string the relay relies on polling and the local post-commit signal, and says so in a log event at start (2013). The rest of ADR-0012 decision 4 stands.
3. **Claim check.** `IClaimCheckStore`, `IObjectStore`, `Messaging:ClaimCheckThreshold` and the conformance suite's claim-check case come after 1.0, with the first object store, as an added feature. Until then an envelope above the transport's maximum (`Messaging:RabbitMq:MaxMessageBytes`) fails the publish and its outbox row parks. The design of ADR-0012 decision 10 and `spec/06-messaging.md` §5 otherwise stands.
4. Superseded in part: ADR-0012 decisions 4, 9 and 10, each only as items 1–3 say. ADR-0010 is unchanged: its "Connection pooling" paragraph already sends the relay to the direct string. ADR-0013's rule for the job runners and `ISingletonWorker` is not decided here; it comes with M8.

## Consequences

- A host starts against an empty broker and creates what its contracts and handlers need; nothing is preconfigured for the sample, the tests or a new service.
- A production broker account needs configure rights, or the deployment sets `Validate` and creates the resources itself. A misspelt subscription creates a new queue instead of failing the start, and a queue whose consumer is removed stays bound and keeps collecting messages until someone deletes it.
- A host without a pooler and without `-direct` polls, though `LISTEN` would have worked on its main connection: other instances wake after up to `Outbox:PollInterval` (2 s by default) instead of at once. Low latency across instances costs a second connection string.
- The relay never relies on a listener that a pooler silences; the log event at start shows which wake-up a host has.
- An event larger than the broker allows cannot be published in 1.0. It parks and degrades readiness; the publisher must send ids instead. `TenantKey.For` (`spec/09-security.md` §5) is not built by plan 0028, whose claim-check keys would have been its first use; it comes with the first plan that builds an object key or a cache key (Q1 (c)).
- The object-storage emulator of the default AppHost (`spec/14-dev-host-and-templates.md` §1) serves nothing in 1.0 for messaging.
- The specification describes the claim check without building it; readers check `spec/18-build-plan.md` §2 and §6 first.

## Enforcement

- Topology: `MessagingOptionsTests.Topology_DefaultsToProvision`, `MessagingHealthTests.WithoutTheKey_ProvisionsInEveryEnvironment` and `ConsumerPolicyTests.SubscriptionSpec_TopologyDefaultsToProvision` in `tests/Infrastructure.Tests`, and the default in `tests/Compliance.Tests/configuration.approved.txt` (T26, #1608).
- Wake-up: the tests of plan 0028's T8 (#1613): no listener without `-direct`, the listener on the direct string, and log event 2013.
- Claim check: `spec/18-build-plan.md` §1 rule 11 ("Build only what §2 lists"), once the §2 amendment written by plan 0028 T1 (pull request #1606) has taken the claim check out of row M7; until that change merges, row M7 still lists it and rule 11 does not enforce this decision. No type or option of it exists. The human owner checks this at the milestone's exit. No test checks its absence; beyond that, this is kept by review.

## Guidance for agents

- Do not reintroduce an environment-dependent topology default; a mode other than `Provision` is the deployment's choice in configuration.
- Never open a `LISTEN` on the main connection string, and never infer a pooler from a connection string.
- Do not create `IClaimCheckStore`, `IObjectStore` or `Messaging:ClaimCheckThreshold` in a milestone of the initial build. If a ticket seems to need one, stop and ask.
- `TenantKey.For` is not deferred by this record: build it with the first plan that builds an object key or a cache key (plan 0028, Q1 (c)).
- Keep large data out of integration events: ids, not documents.

## Related

- ADR-0012 — messaging; decisions 4, 9 and 10 superseded in part
- ADR-0010 ("Connection pooling"), ADR-0013 (singleton guard, runners' wake-up) — pooling and the direct connection
- ADR-0043 — the AWS adapters after 1.0, which left the claim check open; ADR-0044 — the RabbitMQ client
- `spec/06-messaging.md` §3.1, §5, §6; `spec/05-persistence.md` §10; `spec/18-build-plan.md` §6
- `specs/0028-messaging-rabbitmq/plan.md` — decision log, Q1 and Q8, deviations 1, 4 and 10, T8, T26
