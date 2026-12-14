# 0030 — Follow-ups of M7: plan

**Spec** `specs/0000-framework/` (here `docs/spec/`): `06` §3, §3.1, §4, §6, §6.1, §7 and §8, `05` §10, `10` §1, `12` §2, `14` §1, `18` §2; ADR-0044, ADR-0045. Source: the findings below Major and the open points of M7's two plans, collected in issue #1574 (plan `specs/0029-messaging-followups/plan.md`, epic #1553) and issue #1640 (plan `specs/0028-messaging-rabbitmq/plan.md`, epic #1576), with every ticket comment #1640 links. No `spec.md`: this is work of the initial build (`specs/AGENTS.md`) · **Status** Draft · **Model** Opus

## Approach

The owner asked on 2026-12-14 for M7's follow-ups to be addressed (decision log). There was no triage before this plan: for every item it proposes a verdict (now, with its ticket; later, and where; or drop, and why), and the owner's approval of this plan's pull request is the triage. Every item was checked against `main` at d67fe35 ("Where each item goes"). An item that no longer holds is dropped with what fixed it. Fifteen tickets; T15 was added by an amendment of the same day (decision log):

1. **The records (T1).** The specification, plans 0028 and 0029, ADR-0044 and ADR-0045 and one line of the skill `yaf-messaging` say what M7 decided and built: the decisions of the owner of 2026-12-13, the plan text the reviews found stale, pointers between `06`'s sections and its amendments. One pull request, so the owner reviews the bundle's text once.
2. **The guard check (T2).** `factory/guards` reads a rewritten line of an article that quotes `[Control(` as a removed control tag (#1639). The prose of `docs/articles/` configures nothing, like that of `specs/`, which the check already skips.
3. **Two flaky tests (T3, T8): cause first, then the fix**, as plan 0029's T7 did. The code shows a likely cause for each (below); each ticket proves it with a local break before it changes the test, and stops if the break does not reproduce the failure.
4. **Messaging core (T4, T5).** The relay's log at a failed stop promises a next run (T4). Three start checks build `MessagingOptions` without catching the binder's exception, whose message quotes the configured value; the failure text then carries it (T5).
5. **The PostgreSQL wake-up (T6, T7).** A second context with an outbox in one host gets a second listener, whose heartbeat registration stops the host, and a notifier that replaces the first; the claims come from whichever context was registered first. A host has one outbox, in its unit-of-work context, so `AddYafPostgres` refuses a second one (T6). The notifier can lose a wake-up between its two compare-exchanges, and a provider disposed synchronously throws on it (T7).
6. **The RabbitMQ adapter (T9–T12).** The subscription reads `TimeProvider.System` (T9). A failed `basic.cancel` other than `OperationInterruptedException` leaves the drain and the channel's close undone, and an acknowledgement that fails on a broken channel is an unobserved task exception that nothing logs (T10). The connection's "blocked" flag survives a recovery, and a disposal racing the first use leaks the connection (T11). The adapter's tests lack a publisher's nack and the dead queue's type, and one wildcard matches the wrong message (T12).
7. **The sample and the articles (T13, T14).** The AppHost's local files are not ignored by git (T13). Three articles and one XML doc say what is no longer true (T14).
8. **A dependency's advisory (T15).** Every restore warns NU1903: `Microsoft.Bcl.Cryptography` 10.0.2 has a known high-severity vulnerability, GHSA-jhxf-6qff-p2jg (#1513). It comes through one path, `YAF.Http` → `Microsoft.AspNetCore.Authentication.JwtBearer` 11.0.0 → `Microsoft.IdentityModel.*` 8.19.2 → `Microsoft.Bcl.Cryptography` 10.0.2, into 22 projects of `YAF.slnx`. No newer parent asks for a patched version, so T15 pins `Microsoft.Bcl.Cryptography` 11.0.1 in `Directory.Packages.props`, where transitive pinning applies it (ADR-0032 decision 3; research §4).

**The flaky tests.** What the code says; neither cause is proven yet.

- **`OutboxRelayTelemetryTests.Pending_AndLag_FollowTheBacklog`** threw a `NullReferenceException` once in CI (#1573). `InMemoryOutboxStore.MeasureAsync` counts a measurement before it returns, and `Cycle.MeasureAsync` hands the result to `telemetry.Measured` only after that (`OutboxRelay.cs:199–200`). The test waits for the count, then reads `pending.LastMeasurement!`, which is null when the gauge has nothing yet. The second read has the same race and would see the old values.
- **`RabbitMqOrderTests.KeysOfTwoTenants_DoNotWaitForEachOther`** failed once in CI (#1637) with the two tenants' messages in the other order. `RabbitMqSubscription.Schedule` starts each delivery with `Task.Run`, so the handlers of `t1-1` and `t2-1` may begin in either order; the test asserts an order between two keys that are meant not to wait for each other.

Files read to decide: the files the tickets touch; also `MessagingTelemetry.cs`, `MessageDispatcher.cs`, `StartupChecks.cs`, `TopologyStartup.cs`, `OutboxListener.cs`, `OutboxRegistration.cs`, `RabbitMqPublisher.cs`, `Eventually.cs`, `InMemoryOutboxStore.cs`, `AuditTrailTests.cs`, `SecurityEventStoreTests.cs`, `CatalogCrossTenantRequests.cs`, `TransportConformance.cs`, `policy.json`, `guards.mjs`, `gates.test.mjs`, the sample's `README.md`, `.gitignore`; `06` (all), `10` §2, `18` §2, ADR-0012, ADR-0044, ADR-0045, ADR-0046; plans 0028 and 0029; #1574, #1640, every comment #1640 links, and the owner's decisions on #1592 (comment 7676349804) and #1597 (comment 7678094959). For T15: `Directory.Packages.props`, `Directory.Build.props`, `global.json`, ADR-0003, ADR-0032, ADR-0035, #1513, and the output of `dotnet nuget why` and `dotnet list package --vulnerable` on `main` at 5090098.

### Where each item goes

Items of #1574 (1–9), of #1640's body (10–25) and of the ticket comments it links (26–66), checked at d67fe35.

| # | Item | Checked at d67fe35 | Verdict |
|---|---|---|---|
| 1 | #1554 F1: `06` §3 shows `DeduplicationId` and the columns of `yaf_outbox` with no pointer to the amendment of §6.1 | holds | now: T1 |
| 2 | #1554 F2: "per partition key" in `06` §4 and per-key order in §8 not linked to the amendment of §3.1 (per tenant and key) | holds: §4's ordering bullet, §8's first item | now: T1 |
| 3 | #1560: plan 0029's T7 names `SecurityEventStoreTests` as the suite that moves the clock | holds: `SecurityEventStoreTests` takes `CatalogApiHost` as a class fixture of its own; `CatalogCrossTenantRequests` and `CatalogPrivilegeRevocation` share `[Collection<CatalogApiHost>]` with `AuditTrailTests` and move its clock | now: T1 |
| 4 | #1557: `MessagingTelemetry.StartProcess` may put the sender's type on the `process` span | does not hold: the span carries system, operation, subscription, message id and delivery count, no type (`MessagingTelemetry.cs:87–108`) | drop |
| 5 | #1558 F1: at a failed stop the relay logs `OutboxRelayFailed`, "the next run claims again" | holds (`OutboxRelay.cs:69`, `:276`). `telemetry.approved.txt` holds the id and the name, not the text | now: T4 |
| 6 | Flaky `OutboxRelayTelemetryTests.Pending_AndLag_FollowTheBacklog` | holds; likely cause above | now: T3 |
| 7 | #1561: `SpanCollector` records only spans started in a request, so plan 0029's T8's `WaitForIdleAsync` guards a future change | a note; the wait costs nothing | drop |
| 8 | #1561: a chained `Should().Contain(p1).And.Contain(p2)` inside `Eventually` passed while `p2` was false | not reproduced; plan 0029's T8 (#1561) uses two assertions, and no failing case exists to look into | drop |
| 9 | #1561: the read model's lower bound on the limit cannot be reached through the handler | the offset check proves the clamp; the bound guards the fake | drop |
| 10 | ADR-0046 not in plan 0028's decision log (also #1577, F1 of the third review of #1606) | holds | now: T1 |
| 11 | The owner's decisions of 2026-12-13 not recorded as deviations: plan 0028's T25, option (a), `Validate` checks only that exchanges and queues exist; plan 0028's T19, option (b), the fix to `RabbitMqSubscription.cs` in that ticket's pull request; with it its capabilities, `Ordering \| DeadLetter` without `Batching` (#1597 F2) | holds | now: T1 |
| 12 | Plan 0028 line 98, "seven packages" (also #1601, F1 of the review of #1631) | holds: eight with `Aspire.Hosting.Dotnet` | now: T1 |
| 13 | Plan 0028 line 162, the prose of plan 0028's T28 lacks `sessions.view`, Registrations' audience and the endpoint of plan 0028's T29 (#1602) | holds | now: T1 |
| 14 | #1602's issue body says only "Blocked by: #1601" | #1602 is closed | drop |
| 15 | `transport-in-memory.md` lines 25–27, 59 and 68 give `Validate` as the default outside Development (also #1586 F1, which named `messaging.md` line 200 too) | holds for `transport-in-memory.md`; `messaging.md` was fixed by plan 0028's T23 (#1639) | now: T14 |
| 16 | `persistence.md`: no row for `ConnectionStrings:<name>-direct` | holds (rows at lines 327–331) | now: T14 |
| 17 | #1603: `transport-rabbitmq.md:25`, an unreachable broker fails the start | holds only with `Provision` or `Validate` (`TopologyStartup.cs`: `None` returns before the transport is used); the XML doc of `AddRabbitMq` says the same | now: T14 |
| 18 | #1604: `yaf-messaging` SKILL.md line 112, "every queue … single active consumer" | holds: `<queue>.dead` has no `x-single-active-consumer` | now: T1 |
| 19 | No `docs/docfx.json`: `transport-rabbitmq.md` has no toc entry, its xrefs are unchecked | holds | later: M14, the DocFX site with all articles (`18` §2) |
| 20 | `aspire.config.json` and `src/AppHost/appsettings.Development.json` not in `.gitignore` (also #1601, review of #1633) | holds: `.gitignore` has neither | now: T13 |
| 21 | #1635: the README grants `sessions.view` through `DevelopmentPrivileges`, which reaches both APIs | Development only, and Catalog's reads of a session use the same permission, which the walkthrough user may hold there anyway | drop |
| 22 | #1635: the README's `dotnet user-jwts … --audience registrations` step has not been tried | holds | now: T13 |
| 23 | #1637: `ConferenceAppCollection.cs` copies the internal `UserIdDerivation` | the owner approved the copy | drop |
| 24 | Flaky `RabbitMqOrderTests.KeysOfTwoTenants_DoNotWaitForEachOther` | holds; likely cause above | now: T8 |
| 25 | #1639: `factory/guards` reads a rewritten article line with `[Control(` as a removed control tag | holds: `guards.mjs` skips `specs/**/*.md` only | now: T2 |
| 26 | #1577 F2: `06` §6's note deferring `Messaging:AllowUnordered` could name ADR-0012 decision 8 | holds; a nit in a note T1 edits | now: T1 |
| 27 | #1577, review of ADR-0046, F1: `18` line 65 keeps `TenantKey.For` in M7 against plan 0028's deviation 4 | partly fixed by #1606: `18` §2's amendment of 2026-12-12 moves it after 1.0; line 65 has no pointer to it | now: T1 |
| 28 | #1577, review of ADR-0046, F2: quote ADR-0012 decision 4 as ambiguous | a nit | drop |
| 29 | #1578 F1: ADR-0044 decision 2 cites `10` §2 for `ConnectionStrings:rabbit` before plan 0028's T1 wrote it | fixed by #1606: `10` §2's amendment of 2026-12-12 names it | drop |
| 30 | #1578 F2: ADR-0044 driver 4 cites `06` §5, §6.1 for automatic recovery, which they do not require | holds | now: T1 |
| 31 | #1578 F3: option C, an AMQP client as an analogy to ADR-0003's list | a nit | drop |
| 32 | #1578 F4: ADR-0044's rule against `RabbitMQ.Client` in a sample's production code has no Enforcement row | holds | now: T1 |
| 33 | #1579 F1: ADR-0045 decision 2 allows `Aspire.Hosting.AppHost` in "the sample's AppHost only", its Guidance adds a template's AppHost | holds (decision 2's table, the Guidance's first item) | now: T1 |
| 34 | #1579 F2: decision 6 could say that ADR-0045 fulfils `14` §1's hand-off | a nit | drop |
| 35 | #1581 F1: `PublishedEventNames.cs:27` and `TransportStartupCheck` (`YafMessagingBuilder.cs:125`) build `MessagingOptions` without catching the binder's exception; `StartupChecks.RunCheckAsync` puts its message, which quotes the value, into the failure | holds; `RabbitMqStartupCheck.cs:44` has the same gap (found while checking) | now: T5 |
| 36 | #1581, question: record in plan 0028 that its T5 left out a type the host also handles | holds | now: T1 |
| 37 | #1584 F1 and #1585, question: a listener for every context with an outbox; a second heartbeat `yaf.outbox-listener` stops the host; the second notifier replaces the first | holds; also `IOutboxClaims` is `TryAddScoped` on the first such context, whatever `UseOutbox` names (found while checking) | now: T6 |
| 38 | #1584 F2: the listener retries after a fixed `Outbox:PollInterval`, where plan 0028 said "the relay's backoff" | holds; `messaging.md` already says "after a poll interval" | now: T1 (recorded as built) |
| 39 | #1585 F1: `OutboxNotifier.Notify` can lose a wake-up between its two compare-exchanges | holds (`OutboxNotifier.cs:25–35`) | now: T7 |
| 40 | #1585, question: `OutboxNotifier` is only `IAsyncDisposable` | holds: a provider disposed synchronously throws | now: T7 |
| 41 | #1586 F2: a reflowed comment in `TopologyStartup.cs` | a nit | drop |
| 42 | #1590 Q1: `RabbitMqConnection._blocked` survives a recovery | holds (research §3) | now: T11 |
| 43 | #1590 Q2: `DisposeAsync` racing the first `GetAsync` leaks the connection and releases a disposed semaphore | holds | now: T11 |
| 44 | #1590: the tests share the broker through `IClassFixture`, not a collection | a public collection class hits CA1515, whose exemption is a guard change; recorded on #1597 | drop |
| 45 | #1591 F1: `RabbitMqTransport`'s options parameter is optional only for the tests of plan 0028's T13 | holds | now: T9 |
| 46 | #1591 Q1: no test of a publisher's nack | holds | now: T12 (research §2) |
| 47 | #1591 Q2: `PublishBatchAsync` starts every publish on one channel at once | checked in the client's 7.3.0 source: calls on a confirmed channel are serialised; nothing relies on their order (research §1) | drop |
| 48 | #1592 F1: `RabbitMqSubscription` reads `TimeProvider.System` | holds (`RabbitMqSubscription.cs:129`, `:173`) | now: T9 |
| 49 | #1592 F2: the wildcard of `ValidateOnABrokerWithoutTheQueue_FailsTheStartNamingIt` matches `Subscribe`'s wrapper too | holds | now: T12 |
| 50 | #1592, question: the quorum-queue test does not check that `<queue>.dead` is a quorum queue | holds | now: T12 |
| 51 | #1592, question: say that `Validate` does not check bindings | fixed by plan 0028's T23 (#1639): `transport-rabbitmq.md` line 41 | drop |
| 52 | #1592, question: `DisposeAsync` disposes `_stopping` after the channel | fixed by plan 0028's T17: the token source is disposed after the drain, and the callback does not read it | drop |
| 53 | #1593 F1: plan 0028's T15 changed `RabbitMqTransport.cs` outside its touches | recorded in the pull request only | now: T1 (decision log) |
| 54 | #1593 and #1595, questions: tests rely on RabbitMQ 4 raising `x-delivery-count` when a channel closes; one shutdown test is a weaker proof | the fixture pins `rabbitmq:4.4` | drop |
| 55 | #1593, question: with dispatch concurrency 1 a retry delay blocks the other deliveries | fixed by plan 0028's T16: the callback only queues; handlers and retries run outside it | drop |
| 56 | #1593, question: the dead-letter copy carries the broker's `x-` headers, `x-delivery-count` included | holds; the transport does not read `<queue>.dead` (`transport-rabbitmq.md` line 74) | later: with a way to move dead letters back to a queue, none in 1.0 |
| 57 | #1594, question: an exception outside the stop filter in `RunAsync`, such as an acknowledgement on a channel the broker closed, is an unobserved task exception | holds | now: T10 |
| 58 | #1594, question: when the dead letter's copy is not confirmed, the message is requeued and its key freed, so a later message of the key can pass it | holds; a rare path, with `x-delivery-limit` as the backstop | now: T1 (accepted under Q5, decision log) and T14 (the article says so) |
| 59 | #1595 F1: `CancelConsumerAsync` catches only `OperationInterruptedException` | holds (`RabbitMqSubscription.cs:117`) | now: T10 |
| 60 | #1596 F1: the XML doc of `AddRabbitMq` says it "checks nothing" on another transport | holds: `AddYafOptions` validates `Messaging:RabbitMq` on every host | now: T14 |
| 61 | #1599 F1: `TwoServicesCollection.cs:82` discards the rows the outbox update affects | a nit: a wrong precondition still fails, after the wait | drop |
| 62 | #1599 F2: the in-memory row of the CI job starts the RabbitMQ container too | CI time only | drop |
| 63 | #1601 F2: `Aspire.Hosting.Dotnet`'s transitive packages compared by nuspec, not `dotnet list package` | ADR-0045's amendment says how it was checked; no decision depends on the other way | drop |
| 64 | #1601, question: does approving #1631 accept ADR-0045's amended decision 2, which is still Proposed | ADR-0044, ADR-0045 and ADR-0046 are all Proposed; only a human sets Accepted (`adr/AGENTS.md` rule 2) | the owner's, no ticket |
| 65 | #1601, review of #1633, questions: does the second `WithContainerFiles` add or replace; does Aspire keep the APIs in Development | both answered by the end-to-end tests of plan 0028's T28: both APIs become healthy, which needs both roles, and accept development tokens | drop |
| 66 | #1599 and #1601: other nits and answered questions | — | drop |

### Alternatives rejected

| Alternative | Why not |
|---|---|
| T1 split into the specification, the plans and the ADRs | Three pull requests for the owner to review instead of one; no code in any of them |
| T2: exempt every file under `docs/` | `docs/compliance/` and `docs/reference/` are generated and checked otherwise; the articles are the prose |
| T3, T8: rerun until green, or retry inside the test | A real fault would stay hidden; the cause is shown first |
| T5: drop the exception's message in `StartupChecks.RunCheckAsync` for every check | Hides the message of every other check, most of which hold no value; the three checks are where the binder runs |
| T6: tie the listener, notifier and claims to the context `UseOutbox` names | `YAF.Persistence.EfCore.PostgreSql` would need to learn that context through a new internal service; one outbox per host is what `UseOutbox` already requires |
| T10: drop the broker's `x-` headers from the dead letter's copy now | Nothing reads `<queue>.dead` in 1.0 (item 56) |
| T11: keep the blocked flag across a recovery | It may never clear, and readiness then fails for good (research §3) |
| T15: move up `Microsoft.AspNetCore.Authentication.JwtBearer` or the `Microsoft.IdentityModel` packages | JwtBearer 11.0.1 still asks for `Microsoft.IdentityModel.Protocols.OpenIdConnect` 8.19.2, and every `Microsoft.IdentityModel.Tokens` up to 8.25.0, the latest, still asks for `Microsoft.Bcl.Cryptography` 10.0.2 (research §4). Pinning `Microsoft.IdentityModel.*` would add pins and fix nothing |
| T15: pin `Microsoft.Bcl.Cryptography` 10.0.16, the patched version of the .NET 10 line | It has no `net11.0` assets, and the repository targets `net11.0`; 11.0.1 is the advisory's patched version for .NET 11 and has them, as the other `Microsoft.Extensions` pins at 11.0.1 do |

## Affected packages

| Layer | Package / area | Change |
|---|---|---|
| Core | none | none |
| Domain | none | none |
| Application | `YAF.Application` | The log name `BrokerSettlementFailed` (T10) |
| Infrastructure | `YAF.Infrastructure` | The relay's log at a failed stop (T4); two start checks (T5) |
| Persistence | `YAF.Persistence.EfCore.PostgreSql` | One outbox context per host (T6); the notifier (T7) |
| Http | `YAF.Http` | Restores `Microsoft.Bcl.Cryptography` 11.0.1 through the transitive pin, and its packed nuspec names it, as do those of the packages that reference `YAF.Http` (T15; research §4). No code changes |
| Adapters | `YAF.Messaging.RabbitMq` | Its start check (T5); the host's clock (T9); the subscription (T10); the connection (T11); an XML doc (T14) |
| Testing (`Testing`, `Testing.Integration`) | none | none |
| Analyzers | none | none |
| Sample | `samples/conference` | `.gitignore` entries and the README (T13) |
| Templates | none | none |
| Docs | `docs/articles/`, `docs/reference/`, `docs/spec/`, `specs/0028-messaging-rabbitmq/`, `specs/0029-messaging-followups/` | T1, T6, T10, T14 |
| Factory | `docs/spec/factory/.github/factory/` | The guard check (T2) |

## Public API, schema and error-code delta

- **Added** (T10): `const YAF.Application.Telemetry.TelemetryCatalog.BrokerSettlementFailed = 6003`, in the range of `YAF.Messaging.RabbitMq`; telemetry name `log 6003 BrokerSettlementFailed`.
- **Changed**, with no line in an approved file: the text of the relay's log 5008 when a stop fails (T4); a value of `Messaging` that does not convert is reported once, by key (T5); `AddYafPostgres` refuses a second context with an outbox in one host (T6).
- **Removed** none.

Breaking: no; nothing is released.
New dependency: no. T15 pins `Microsoft.Bcl.Cryptography`, a package already in the graph that ADR-0035 lists among those `Microsoft.AspNetCore.Authentication.JwtBearer` brings; the pin changes its version only. It is not written in `dependencies` on purpose: a declared `Id@Version` would let that pull request merge in tier medium, and the owner reviews a security fix to the authentication path's graph (decision log).

```factory:delta
{ "publicApi": ["const YAF.Application.Telemetry.TelemetryCatalog.BrokerSettlementFailed*"], "schema": [], "errorCodes": [], "contracts": [], "configuration": [], "telemetry": ["log 6003 BrokerSettlementFailed"], "dependencies": [], "editorconfig": [] }
```

## Schema and migration plan

None.

## Test strategy

| What must be true | Section | Ticket | Level | Test project |
|---|---|---|---|---|
| The prose of an article is not read as a weakened guard; code still is | ADR-0026 | T2 | unit (node) | `docs/spec/factory/.github/factory/tests` |
| The backlog gauges' test holds while the measurement is recorded late | `12` §5 | T3 | unit (host) | `Infrastructure.Tests` |
| A failure during the relay's stop is logged by type, without a next run | `12` §2, `06` §7 | T4 | unit (host) | `Infrastructure.Tests` |
| A configured value never reaches a start failure | `10` §1, `12` §2 | T5 | unit (host) | `Infrastructure.Tests`, `Messaging.RabbitMq.Tests` |
| A second outbox context fails at registration | `05` §10, `06` §3 | T6 | unit | `Persistence.EfCore.PostgreSql.Tests` |
| No wake-up is lost; a synchronous disposal does not throw | `06` §3.1 | T7 | integration (PostgreSQL) | `Persistence.EfCore.PostgreSql.Tests` |
| Two tenants' keys do not wait for each other, asserted without an order between them | `06` §6.1 | T8 | integration (RabbitMQ) | `Messaging.RabbitMq.Tests` |
| A retry waits on the host's clock | `06` §6.1 | T9 | integration (RabbitMQ) | `Messaging.RabbitMq.Tests` |
| A failed cancel still drains and closes; a failed settlement is logged | `06` §7, `12` §2 | T10 | integration (RabbitMQ) | `Messaging.RabbitMq.Tests` |
| Health is right after a recovery; no connection outlives a disposal | `06` §6 | T11 | integration (RabbitMQ) | `Messaging.RabbitMq.Tests` |
| A nack fails the publish; the dead queue is a quorum queue | `06` §6.1 | T12 | integration (RabbitMQ) | `Messaging.RabbitMq.Tests` |
| No restored package has a known vulnerability; the build has no NU1903 | ADR-0032 decision 3; ADR-0035 decision 4 | T15 | restore and NuGet audit | `YAF.slnx` |

T1, T13 and T14 change no behaviour; each is checked by its greps and builds. T15 is checked by NuGet's audit before and after the pin, and by the solution's build and tests on the new version. T8 and T12 change tests of code that works: each changed test's failure is shown by a local break, reverted before the commit and named in the pull request.

## Risks and rollback

| Risk | Likelihood | Mitigation | Rollback |
|---|---|---|---|
| T3 or T8: the local break does not reproduce the failure | Medium | The ticket stops with `needs-human` and what was tried | — |
| T6 refuses a host some test registers with two outbox contexts | Low | V2 runs the whole solution; such a host is broken today (item 37) | Revert T6 |
| T11: a new connection that the broker blocks without telling it reads as healthy | Low | The relay's publish waits and fails, which its own telemetry reports | Revert T11 |
| T10: the test hooks leak into production paths | Low | Internal, null outside tests, as plan 0028's T6 did | Revert T10 |
| T15: `Microsoft.IdentityModel` 8.19.2 behaves differently on `Microsoft.Bcl.Cryptography` 11.0.1 | Low | On `net11.0` the cryptography it uses is in the shared framework; the solution's tests of the bearer scheme run on the pin (`Http.Tests`, the sample's API tests) | Revert T15 |

## Verification commands

Git Bash, repository root, on the ticket's branch; `BASE` is `origin/main`.

V1, every ticket: `git diff --name-only $BASE...HEAD` lists only the ticket's touches; `node docs/spec/factory/.github/factory/size.mjs $BASE HEAD` is within 400; `node .github/scripts/sync-references.mjs --check` and `node .github/scripts/validate-instructions.mjs` exit 0.

V2, every ticket but T1, T2 and T13, expected 0 errors, no warning but NU1903 (#1513), all tests passing (Docker running):

    dotnet restore YAF.slnx && dotnet build YAF.slnx -c Release --no-restore && dotnet test --solution YAF.slnx -c Release --no-build

The whole plan, on `main` after the last ticket: `node docs/spec/factory/.github/factory/exit-check.mjs specs/0030-m7-followups/plan.md --post`.

```factory:exit
{
  "criteria": [
    {"text":"The full solution passes","checks":["X2"]},
    {"text":"The two flaky tests hold ten times in a row (T3, T8)","checks":["E1","E2"]},
    {"text":"The RabbitMQ adapter's tests pass (T9-T12)","checks":["E3"]},
    {"text":"The factory's script tests pass, the guard check among them (T2)","checks":["G1"]},
    {"text":"Plan 0028 and this plan still pass the plan gate's checks (T1)","checks":["PC","P8"]}
  ],
  "checks": [
    {"id":"X2","title":"restore, build and all tests, with Docker","run":"dotnet restore YAF.slnx && dotnet build YAF.slnx -c Release --no-restore && dotnet test --solution YAF.slnx -c Release --no-build","expect":0},
    {"id":"E1","title":"the backlog telemetry test, ten runs","run":"for i in 1 2 3 4 5 6 7 8 9 10; do dotnet test --project tests/Infrastructure.Tests -c Release --no-build --filter-query \"/*/*/OutboxRelayTelemetryTests/*\" || exit 1; done","expect":0},
    {"id":"E2","title":"the RabbitMQ order tests, ten runs","run":"for i in 1 2 3 4 5 6 7 8 9 10; do dotnet test --project tests/Messaging.RabbitMq.Tests -c Release --no-build --filter-query \"/*/*/RabbitMqOrderTests/*\" || exit 1; done","expect":0},
    {"id":"E3","title":"the RabbitMQ adapter's tests","run":"dotnet test --project tests/Messaging.RabbitMq.Tests -c Release --no-build","expect":0},
    {"id":"G1","title":"the factory's script tests","run":"node --test \"docs/spec/factory/.github/factory/tests/*.test.mjs\"","expect":0},
    {"id":"PC","title":"plan-check of this plan","run":"node docs/spec/factory/.github/factory/plan-check.mjs specs/0030-m7-followups/plan.md --base HEAD","expect":0},
    {"id":"P8","title":"plan-check of plan 0028","run":"node docs/spec/factory/.github/factory/plan-check.mjs specs/0028-messaging-rabbitmq/plan.md --base HEAD","expect":0}
  ]
}
```

## Research

[research.md](./research.md): §1 concurrent publishes on one channel in `RabbitMQ.Client` 7.3.0; §2 a publisher's nack from a full queue; §3 blocked connections; §4 the advisory on `Microsoft.Bcl.Cryptography` (T15).

## Decision log

| Date | Decision | Reason | By |
|---|---|---|---|
| 2026-12-14 | **M7's follow-ups are addressed now**, the items of #1574 and #1640: "ok, let's now address the m7 followups" | The owner's words in the orchestrator's chat, relayed by the orchestrator | Owner, 2026-12-14 |
| 2026-12-14 | No triage before the plan: it proposes a verdict for every item, and the owner's approval of its pull request is the triage | The orchestrator's brief | Orchestrator |
| 2026-12-14 | Every item checked at d67fe35. Found while checking: `RabbitMqStartupCheck` has the start checks' gap (item 35); `IOutboxClaims` follows the first context with an outbox (item 37) | "Where each item goes" | Planner |
| 2026-12-14 | A host has one outbox context; `AddYafPostgres` refuses a second (T6) | `UseOutbox` already names the one unit-of-work context; with two, the claims, the listener and the notifier disagree about which database they serve | Planner |
| 2026-12-14 | The dead letter's copy keeps the broker's `x-` headers for now (item 56) | Nothing reads `<queue>.dead` in 1.0; the question returns with a way to move dead letters back | Planner |
| 2026-12-14 | The requeue of a dead letter whose copy is not confirmed may let a later message of its key pass it; accepted under plan 0028's Q5, recorded by T1 and named by T14 (item 58) | A rare path, bounded by `x-delivery-limit`; holding the key until the requeued message returns is not possible once it is back in the queue | Planner |
| 2026-12-14 | A failed settlement gets its own log name, 6003 `BrokerSettlementFailed`, in `YAF.Messaging.RabbitMq`'s range (T10) | `12` §2 rule 2: an event id per event; neither 6001 nor 6002 means it | Planner |
| 2026-12-14 | T1 is one ticket: the specification, two plans, two ADRs and one skill line, one approval | Plan 0029's T1 did the same; no code in it | Planner |
| 2026-12-14 | Folder `0030-m7-followups`, branch `docs/1640-m7-followups-plan`, based on `origin/main` at d67fe35; written on Opus | The orchestrator's brief; `AGENTS.md`, "Token economy" | Planner |
| 2026-12-14 | Ticket keys written with "plan 0028's" or "plan 0029's" are those plans' | `plan-check.mjs` reads keys by their text | Planner |
| 2026-12-14 | **The NU1903 advisory on `Microsoft.Bcl.Cryptography` 10.0.2 (GHSA-jhxf-6qff-p2jg, #1513) is fixed now, as new ticket T15 in an amendment of this plan**: "you can update it now" | The owner's words in the orchestrator session, recorded on epic #1642 (comment 7706543976). The change is to `Directory.Packages.props`, a guard file, so it needs a ticket from a plan | Owner, 2026-12-14 |
| 2026-12-14 | T15 pins `Microsoft.Bcl.Cryptography` 11.0.1 as a transitive pin; it moves no parent package and needs no ADR | No parent version asks for a patched one (research §4); ADR-0032 decision 3 and ADR-0035 decision 4 say a transitive package is pinned for a security fix; the package is already in ADR-0035's list, so only its version changes. 11.0.1 rather than 10.0.16: the repository targets `net11.0` | Planner |
| 2026-12-14 | T15's pin is left out of the `factory:delta` block's `dependencies`, so its pull request is tier high and waits for the owner | A declared pin would make `Directory.Packages.props` tier medium (ADR-0034); the owner reviews a security fix to the authentication path's graph. The amendment's branch is `docs/1642-bcl-cryptography-ticket`, written on Opus | Planner |

## Deviations from the specification

None of this plan's own. T1 records in `06` and in plan 0028 the deviations the owner decided on 2026-12-13 (item 11): `Validate` on RabbitMQ checks that exchanges and queues exist, not bindings or queue arguments, against `06` §6 "fail startup when something is missing".

## Tickets

T1–T8, T11 and T13 depend on nothing. T9 follows T8, and T10 and T12 follow T9, because they change the same RabbitMQ files. T14 follows T6 and T10, which edit two of its articles first. T15 depends on nothing and is the only ticket that touches `Directory.Packages.props`. Three tickets are tier high and wait for the owner: T1, T2 and T15. Once T15 has merged, V2's exception for NU1903 no longer applies.

| Key | Title | Type | Area | Requirements | Depends on | Touches | Tier | Size | Failing test first | Verify |
|---|---|---|---|---|---|---|---|---|---|---|
| T1 | docs(specs): bring M7's records in step with what was built | docs | specs | `06` §3, §4, §6, §8; `18` §2; ADR-0044, ADR-0045; items 1–3, 10–13, 18, 26, 27, 30, 32, 33, 36, 38, 53, 58; `yaf-writing-plans` rule 12 | — | `docs/spec/spec/06-messaging.md`, `docs/spec/spec/18-build-plan.md`, `docs/spec/adr/0044-rabbitmq-client-in-the-rabbitmq-adapter.md`, `docs/spec/adr/0045-test-brokers-and-the-sample-apphost.md`, `docs/spec/agents/skills/yaf-messaging/SKILL.md`, `specs/0028-messaging-rabbitmq/plan.md`, `specs/0029-messaging-followups/plan.md` | high | 120 | Check first: `grep -c "seven packages" specs/0028-messaging-rabbitmq/plan.md` prints 1, `grep -c "every queue is a quorum queue" docs/spec/agents/skills/yaf-messaging/SKILL.md` prints 1, `grep -c "specs/0030-m7-followups" docs/spec/spec/06-messaging.md` prints 0. `06`: after §3's columns a pointer to §6.1's amendment of 2026-12-11 (`DeduplicationId` is not carried); §4's ordering bullet and §8's per-key order point to §3.1's amendment of 2026-12-11 (per tenant and key); §6's note of 2026-12-12 on `Messaging:AllowUnordered` names ADR-0012 decision 8; a dated note in §6 citing this plan: on RabbitMQ `Validate` checks that the source exchanges, the queue and `<queue>.dead` exist, not bindings or queue arguments (AMQP 0-9-1 has no passive bind; the owner's option (a) of 2026-12-13 on #1592). `18` line 65: a pointer to §2's amendment of 2026-12-12, which moves `TenantKey.For` after 1.0. ADR-0044 (Proposed): driver 4 cites plan 0028's research §2 instead of `06` §5, §6.1 for automatic recovery; an Enforcement row says the rule on a sample's or template's production code is checked by review only. ADR-0045 (Proposed): decision 2's table and its Guidance agree on the AppHost a template will generate. Skill line 112: "every consuming queue". Plan 0028: line 98 "eight packages"; line 162 names `sessions.view`, Registrations' audience and `GET /api/v1/session-summaries/{id}`; decision-log rows for ADR-0046 (the owner's request of 2026-12-13 on #1606, comment 7662029996), for plan 0028's T5 leaving out a type the host handles (#1581), for the listener's retry after a poll interval (#1584), for the change of plan 0028's T15 to `RabbitMqTransport.cs` (#1593), for the requeue that may pass a key (item 58); deviations 13 (plan 0028's T25, option (a)) and 14 (plan 0028's T19, option (b): `RabbitMqSubscription.cs` fixed in that ticket's pull request; capabilities `Ordering \| DeadLetter`, no `Batching`). Plan 0029: a decision-log row correcting plan 0029's T7: the suites that move `CatalogApiHost`'s clock are the security pack's, `SecurityEventStoreTests` has a host of its own | The greps print 0, 0 and 1; `node docs/spec/factory/.github/factory/plan-check.mjs specs/0028-messaging-rabbitmq/plan.md --base HEAD` and the same for `specs/0029-messaging-followups/plan.md` exit 0; V1 |
| T2 | ci: read the articles' prose as prose in the guard check | ci | factory | ADR-0026; item 25 | — | `docs/spec/factory/.github/factory/guards.mjs`, `docs/spec/factory/.github/factory/tests/gates.test.mjs` | high | 15 | `findGuardChanges_ControlTagInAnArticle_IsNoFinding`: a removed and an added line of `docs/articles/authorization.md` that quote `[Control("…")]` give no finding — fails: one finding. `PROSE` gains `docs/articles/**/*.md`, with the comment saying why. Also `findGuardChanges_RemovedControlTagInCode_IsAFinding` for `src/…/A.cs` (passes at once) | `node --test "docs/spec/factory/.github/factory/tests/*.test.mjs"` → passes; V1 |
| T3 | test(infrastructure): read the backlog gauges once they hold the measurement | test | infrastructure | `12` §5; item 6 | — | `tests/Infrastructure.Tests/Messaging/OutboxRelayTelemetryTests.cs` | low | 30 | **Cause first**, as a comment on the ticket before any edit: a local break, a delay of 200 ms between `store.MeasureAsync` and `telemetry.Measured` in `OutboxRelay.Cycle.MeasureAsync`, reverted, makes `Pending_AndLag_FollowTheBacklog` fail with the `NullReferenceException` of #1573 in each of five runs. If it does not, stop: `needs-human`. **Then** the test polls the gauges (`RecordObservableInstruments`, the test's token, at most 10 s) until they hold a measurement, before and after the clock moves; the expected values stay `(1, 30, "catalog")` and `(0, 0, "catalog")`. The failing test is the unchanged one under the break; the pull request quotes it | Under the break the changed test passes; `dotnet test --project tests/Infrastructure.Tests -c Release --filter-query "/*/*/OutboxRelayTelemetryTests/*"` → passes ten times in a row; V2; V1 |
| T4 | fix(infrastructure): log a failed relay stop without promising a next run | fix | infrastructure | `12` §2; `06` §7; item 5 | — | `src/Infrastructure/Messaging/Outbox/OutboxRelay.cs`, `tests/Infrastructure.Tests/Messaging/OutboxRelayTests.cs` | low | 30 | `OutboxRelayTests.ExceptionDuringStop_IsLoggedByTypeOnly` also asserts the record's message: it names `System.InvalidOperationException` and ends "the relay has stopped", event id 5008 — fails: it ends "the next run claims again". The one `[LoggerMessage]` method of `OutboxRelayFailed` takes what follows as a parameter, a constant: "the next run claims again" while the host runs, "the relay has stopped" during a stop, so the event keeps one method. A run that fails while the host runs logs the text it logs today | `dotnet test --project tests/Infrastructure.Tests -c Release` → passes; `git diff $BASE...HEAD -- tests/Application.Tests` is empty; V2; V1 |
| T5 | fix(infrastructure): keep configured values out of the messaging start checks | fix | infrastructure | `10` §1; `12` §2; item 35 | — | `src/Infrastructure/Messaging/PublishedEventNames.cs`, `src/Infrastructure/Messaging/YafMessagingBuilder.cs`, `src/Messaging.RabbitMq/RabbitMqStartupCheck.cs`, `tests/Infrastructure.Tests/Messaging/PublishedEventNamesTests.cs`, `tests/Infrastructure.Tests/Messaging/MessagingBuilderTests.cs`, `tests/Messaging.RabbitMq.Tests/RabbitMqOptionsTests.cs` | low | 90 | `MessagingBuilderTests.UnconvertibleMessagingValue_FailsTheStartNamingTheKeyOnly`: a host with an outbox store and `Messaging:MaxConcurrency=eight` fails to start; the `OptionsValidationException`'s failures name `Messaging:MaxConcurrency` once and none contains `eight` — fails: the published-names and transport checks add "threw InvalidOperationException" with the binder's message. Each of the three checks catches `InvalidOperationException` around building `MessagingOptions` and returns `Ok()`, as `TopologyStartup` does, since the section's validation reports it. Also `PublishedEventNamesTests.UnconvertibleMessagingValue_LogsNothing` and `RabbitMqOptionsTests.UnconvertibleMessagingValue_IsReportedByKeyOnly` | `dotnet test --project tests/Infrastructure.Tests -c Release` and `dotnet test --project tests/Messaging.RabbitMq.Tests -c Release` (Docker) → pass; V2; V1 |
| T6 | fix(persistence): refuse a second outbox context in one host | fix | persistence | `05` §10; `06` §3, §3.1; item 37 | — | `src/Persistence.EfCore.PostgreSql/YafPostgresServiceCollectionExtensions.cs`, `tests/Persistence.EfCore.PostgreSql.Tests/Messaging/OutboxRegistrationTests.cs`, `docs/articles/persistence.md` | low | 90 | `OutboxRegistrationTests.SecondOutboxContext_IsRefused`: `AddYafPostgres<A>` then `AddYafPostgres<B>`, both contexts implementing `IOutboxDbContext` (types of the test file) — fails: no exception, two listeners. `AddYafPostgres` throws `InvalidOperationException` naming both types and `UseOutbox`; the claims, the listener and the notifier stay registered for the first. Also `OneOutboxContextBesideAnother_Registers` (the second context without `IOutboxDbContext`, passes at once). In the same pull request (hard rule 6): the XML doc of `AddYafPostgres`, its paragraph on `IOutboxDbContext`, says that a second such context in one host is refused, and `persistence.md` says that a host has one outbox context | `dotnet test --project tests/Persistence.EfCore.PostgreSql.Tests -c Release` (Docker) → passes; V2; V1 |
| T7 | fix(persistence): harden the outbox notifier | fix | persistence | `06` §3.1; `05` §10; items 39, 40 | — | `src/Persistence.EfCore.PostgreSql/Messaging/OutboxNotifier.cs`, `tests/Persistence.EfCore.PostgreSql.Tests/Messaging/OutboxNotificationTests.cs` | low | 90 | `OutboxNotificationTests.NotifyAsTheSendingEnds_SendsAnother`: an internal hook of `OutboxNotifier`, null outside tests, runs between the call's two compare-exchanges and waits there until the loop has set `Idle`; a listener on the fixture's database then receives a second `NOTIFY yaf_outbox` — fails: none. `Notify` retries while the state is `Idle`. Also `SynchronousDisposal_DoesNotThrow`: a provider that resolved `IOutboxSignal` with `-direct` set is disposed with `Dispose()` — fails: `InvalidOperationException`. `OutboxNotifier` implements `IDisposable` too | `dotnet test --project tests/Persistence.EfCore.PostgreSql.Tests -c Release` (Docker) → passes; V2; V1 |
| T8 | test(messaging-rabbitmq): stop asserting an order between two tenants' keys | test | messaging-rabbitmq | `06` §6.1; plan 0029's Q1; item 24 | — | `tests/Messaging.RabbitMq.Tests/RabbitMqOrderTests.cs` | low | 25 | **Cause first**, as a comment on the ticket before any edit: a local break, `await Task.Delay(200)` at the start of the handler for `t1-1` before it records the message, reverted, makes `KeysOfTwoTenants_DoNotWaitForEachOther` fail with the error of #1637 in each of five runs. If it does not, stop: `needs-human`. **Then** the test publishes `t2-1` only once `t1-1#1` is recorded and held, and asserts that `t2-1#1` is handled while `t1-2#1` is not, then that `t1-2#1` follows the release. The failing test is the unchanged one under the break; the pull request quotes it | Under the break the changed test passes; `dotnet test --project tests/Messaging.RabbitMq.Tests -c Release --filter-query "/*/*/RabbitMqOrderTests/*"` (Docker) → passes ten times in a row; V2; V1 |
| T9 | fix(messaging-rabbitmq): take a delivery's time and a retry's delay from the host's clock | fix | messaging-rabbitmq | `06` §6.1; `src/AGENTS.md` (time through `TimeProvider`); items 45, 48 | T8 | `src/Messaging.RabbitMq/RabbitMqTransport.cs`, `src/Messaging.RabbitMq/RabbitMqSubscription.cs`, `tests/Messaging.RabbitMq.Tests/RabbitMqOrderTests.cs`, `tests/Messaging.RabbitMq.Tests/RabbitMqShutdownTests.cs`, `tests/Messaging.RabbitMq.Tests/RabbitMqSubscriptionTests.cs`, `tests/Messaging.RabbitMq.Tests/RabbitMqPublishTests.cs`, `tests/Messaging.RabbitMq.Tests/RabbitMqSubscribeTests.cs`, `tests/Messaging.RabbitMq.Tests/RabbitMqTopologyTests.cs` | low | 110 | `RabbitMqSubscriptionTests.Retry_WaitsForTheHostsClock`: with a fake `TimeProvider` and `RetryDelay` 1 min, a retried message is not handled again until the fake clock moves a minute; `IncomingMessage.EnqueuedAt` is the fake clock's time — fails: the delay runs on `TimeProvider.System`. `RabbitMqTransport` takes `IOptions<RabbitMqTransportOptions>` and `TimeProvider` as required parameters, `Register` resolves them, and the subscription receives the clock; the tests pass `Options.Create(…)` and `TimeProvider.System` where they do not need the fake | `dotnet test --project tests/Messaging.RabbitMq.Tests -c Release` and `dotnet test --project tests/Conformance.RabbitMq.Tests -c Release` (Docker) → pass; `grep -c "TimeProvider.System" src/Messaging.RabbitMq/RabbitMqSubscription.cs` prints 0; V2; V1 |
| T10 | fix(messaging-rabbitmq): harden a subscription against a failing channel | fix | messaging-rabbitmq | `06` §7; `12` §2 rule 2; "Public API, schema and error-code delta"; items 57, 59 | T9 | `src/Messaging.RabbitMq/RabbitMqSubscription.cs`, `src/Application/Telemetry/TelemetryCatalog.cs`, `src/Application/PublicAPI.Unshipped.txt`, `tests/Application.Tests/Telemetry/telemetry.approved.txt`, `docs/reference/telemetry-reference.md`, `docs/articles/transport-rabbitmq.md`, `tests/Messaging.RabbitMq.Tests/RabbitMqShutdownTests.cs`, `tests/Messaging.RabbitMq.Tests/RabbitMqSubscriptionTests.cs` | medium | 155 | `RabbitMqShutdownTests.CancelThatFails_StillDrainsAndCloses`: an internal hook, null outside tests, makes `basic.cancel` throw `TimeoutException`; `DisposeAsync` still waits for the handler in flight, closes the channel and the message returns to the queue — fails: the exception escapes before the drain. The cancel is best effort for any exception but `OutOfMemoryException`. Also `RabbitMqSubscriptionTests.SettlementOnABrokenChannel_IsLoggedByType`: the test closes the subscription's channel (through an internal hook) while its handler holds a message, the handler returns `Ack`; one record 6003 `BrokerSettlementFailed` names the exception's type and the queue, and no `TaskScheduler.UnobservedTaskException` is raised — fails: no record. `RunAsync` catches what escapes outside the stop filter and logs it; the key and the slot are freed as now. The catalogue gains `BrokerSettlementFailed` = 6003 with its XML doc, and in the same pull request (hard rule 6) `transport-rabbitmq.md` line 51 names log 6003 beside 6001 and 6002 | `dotnet test --project tests/Messaging.RabbitMq.Tests -c Release` (Docker), `dotnet test --project tests/Application.Tests -c Release` and `dotnet run --project tools/Compliance -c Release -- check` → pass; V2; V1 |
| T11 | fix(messaging-rabbitmq): harden the broker connection | fix | messaging-rabbitmq | `06` §6 (health); items 42, 43; research §3 | — | `src/Messaging.RabbitMq/RabbitMqConnection.cs`, `tests/Messaging.RabbitMq.Tests/RabbitMqConnectionTests.cs` | low | 70 | `RabbitMqConnectionTests.RecoveredAfterABlock_IsOpen`: on a connection to the fixture's broker, the internal handlers of a block and then a recovery run; `IsOpen` is true — fails: false. The recovery handler clears the flag. Also `GetAsync_AfterDispose_ThrowsAndOpensNothing` (`ObjectDisposedException`, no connection on the broker) — fails: a connection is opened and the gate released after its disposal. A disposed flag is checked under the gate, and `DisposeAsync` takes the gate | `dotnet test --project tests/Messaging.RabbitMq.Tests -c Release` (Docker) → passes; V2; V1 |
| T12 | test(messaging-rabbitmq): make the adapter's tests prove what they name | test | messaging-rabbitmq | `06` §6.1; plan 0028's test strategy ("a nack fails it"); items 46, 49, 50; research §2 | T9 | `tests/Messaging.RabbitMq.Tests/RabbitMqPublishTests.cs`, `tests/Messaging.RabbitMq.Tests/RabbitMqSubscribeTests.cs` | low | 70 | Each by a local break, reverted ("Test strategy"). `RabbitMqPublishTests.NackFromAFullQueue_FailsThePublish` (new): a classic queue the test declares with `x-max-length` 1 and `x-overflow` `reject-publish`, bound to the host's exchange and filled with one message; `PublishAsync` throws — the break: `RabbitMqPublisher` ignores the confirmation. `ValidateOnABrokerWithoutTheQueue_FailsTheStartNamingIt` expects the step's message (`*could not find queue conference.validated for*Validate*`) — the break: the step's message changes. The quorum-queue test also redeclares `<queue>.dead` with `x-queue-type=quorum`, which the broker refuses for a queue of another type — the break: declare it classic. No assertion is removed | `dotnet test --project tests/Messaging.RabbitMq.Tests -c Release` (Docker) → passes; the pull request names each break; V2; V1 |
| T13 | chore(sample): keep the AppHost's local files out of git | chore | sample | `14` §1; items 20, 22 | — | `.gitignore`, `samples/conference/README.md` | low | 10 | `git check-ignore samples/conference/src/AppHost/appsettings.Development.json samples/conference/src/AppHost/aspire.config.json` exits 1 — fails: neither is ignored. `.gitignore` gains both paths with a comment. The implementer runs the README's two `dotnet user-jwts create --project samples/conference/src/AppHost` lines and checks that the written `appsettings.Development.json` lists the audiences `catalog` and `registrations`, then deletes it; the pull request says what it found. The README says the files are ignored instead of "do not commit" | `git check-ignore …` (both paths) exits 0; `git status --porcelain` is clean after the `user-jwts` run; V1 |
| T14 | docs: correct what the articles say about M7's messaging | docs | docs | `06` §6, §6.1; `05` §10; items 15–17, 58, 60; T6, T10 | T6, T10 | `docs/articles/transport-in-memory.md`, `docs/articles/persistence.md`, `docs/articles/transport-rabbitmq.md`, `src/Messaging.RabbitMq/YafRabbitMqMessagingExtensions.cs` | low | 45 | Check first: `grep -c "the default elsewhere" docs/articles/transport-in-memory.md` prints 1 and `grep -c "\-direct" docs/articles/persistence.md` prints 0. `transport-in-memory.md` lines 25–27, 59 and 68: `Provision` is the default everywhere. `persistence.md`: a row for `ConnectionStrings:<name>-direct` (TLS outside Development, as `<name>`; the wake-up) (T6 has written the sentence on one outbox context). `transport-rabbitmq.md`: line 25 and the XML doc of `AddRabbitMq` say an unreachable broker fails the start with `Provision` or `Validate`, while with `None` a publishing host starts and fails readiness; line 74 says a requeued message may be passed by a later one of its key. The XML doc no longer says the adapter "checks nothing" on another transport: `Messaging:RabbitMq` is validated on every host that calls it. Each sentence is checked against `main` first | The greps print 0 and 1; `dotnet build YAF.slnx -c Release` has no new warning; `git diff $BASE...HEAD -- src` changes only `///` lines; V2; V1 |
| T15 | fix(http): pin a patched Microsoft.Bcl.Cryptography against GHSA-jhxf-6qff-p2jg | fix | http | ADR-0032 decision 3; ADR-0035 decision 4; #1513; the owner's decision of 2026-12-14 (epic #1642); research §4 | — | `Directory.Packages.props` | high | 5 | Check first: `dotnet list YAF.slnx package --vulnerable --include-transitive` lists `Microsoft.Bcl.Cryptography` 10.0.2, High, GHSA-jhxf-6qff-p2jg, in 22 projects, and `dotnet restore YAF.slnx --force` warns NU1903 for it. `Directory.Packages.props` gains `<PackageVersion Include="Microsoft.Bcl.Cryptography" Version="11.0.1" />` with a comment: a transitive pin (ADR-0032 decision 3) against GHSA-jhxf-6qff-p2jg, brought by `Microsoft.IdentityModel.Tokens` 8.19.2 through `Microsoft.AspNetCore.Authentication.JwtBearer`, patched version from the advisory, checked 2026-12-14. Nothing else changes: no project file, no other pin. After it the same command lists no vulnerable package, and `dotnet nuget why YAF.slnx Microsoft.Bcl.Cryptography` shows 11.0.1 | `dotnet restore YAF.slnx --force` → no NU1903; `dotnet list YAF.slnx package --vulnerable --include-transitive` → no project has a vulnerable package; `dotnet build YAF.slnx -c Release --no-restore` → 0 errors, 0 warnings; `dotnet test --solution YAF.slnx -c Release --no-build --filter-not-trait "Category=Docker"` → passes; V2; V1 |

## Closing summary

#1574 and #1640 can close once this plan merges, and #1513 once T15 has merged: every item has a ticket, a later milestone, an owner's action, or is dropped with its reason.
