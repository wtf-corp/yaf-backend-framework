# 0029 — Follow-ups of core messaging: plan

**Spec** `specs/0000-framework/` (here `docs/spec/`): `06` §3, §3.1, §4, §6, §6.1 and §7, `05` §4 and §7, `09` §4 and §5, `12` §2 and §5, `15` §3 and §4, `18` §2. Source: issue #1551, the findings below Major of plan `specs/0027-messaging-core/plan.md` (epic #1410), and the owner's triage of 2026-12-11 on it. No `spec.md`: this is work of the initial build (`specs/AGENTS.md`) · **Status** Draft

## Approach

The owner decided on 2026-12-11 that the follow-ups of plan 0027 run before M7's second plan. Every item was checked against `main` at ef94bd8 ("Where each item goes"). Ten tickets:

1. **The specification and plan 0027 (T1).** `06` says what was decided since; `18` §2 hands two items to plan 0028; plan 0027 gets the exit check that works and the records it owes.
2. **A burst under one key (T2).** A claim takes at most the first open row of each key, and the relay claims again at once only after a full batch, so a burst under one key leaves one row per poll interval (2 s). The relay instead claims again at once after a batch that was full **or settled a row** (published or parked it). A batch that settled nothing (empty, or every row failed and not parked) waits as today, so there is no hot loop: each further claim has taken at least one row out of the backlog. A steady flow could now keep such a drain going, and the backlog, which readiness and the gauges read, is measured only when the drain ends. So a drain also ends once the poll interval that began with it has passed; the loop then measures and goes on at once.
3. **Order per tenant and key (T3).** The claim compares `partition_key` alone, so an open or parked row of one tenant holds back another tenant's rows. It now compares the tenant too. The index `ix_yaf_outbox_partition_key` stays as it is: a key is normally an aggregate's id, so the index finds the few rows of the key and the tenant is a filter on them; no migration. **The transports need the rule too:** `InMemorySubscription` orders by the message's partition key alone, so a retried or delayed message of one tenant holds back another's, and a broker would do the same. A transport does not know the tenant. The relay therefore hands it `<tenant id>:<key>` as the message's partition key, one line that covers every transport; `DeliverAsync` of the in-memory transport does the same (Q1). The envelope's `yafpartition` and `MessageContext.PartitionKey` keep the publisher's key.
4. **Text of a message in telemetry (T4).** `EnvelopeSerializer.TryRead` puts the JSON path of a payload that does not bind into its reason, and a path holds dictionary keys of the body. The reason reaches log 5010, the settlement and the dead letter. T4 leaves the path out at the source, so one text without it serves all three. **The dead letter keeps** the envelope unchanged (`06` §4) and that reason: the envelope holds what the path pointed at, and a broker shows the reason in places the envelope's protection does not reach. The `type` dimension of `yaf.messaging.ignored` and `yaf.messaging.dead_lettered` becomes the wire name when the registry knows it and `unknown` otherwise; the `reason` of the first, a sentence today, becomes `no_handler`.
5. **An exception while a loop stops (T5).** The relay's catch leaves out everything once the host stops, and `ExecuteAsync` catches only `OperationCanceledException`, so the host logs any other exception with its message. `AuditSealerService` has the same two catches (found while checking), so T5 fixes both (Q2). `SecurityEventWriterService` has not.
6. **The all-zero tenant id (T6).** `TenantResolution` refuses it as `HttpErrors.MalformedTenant`.
7. **The flaky audit test (T7).** Cause first, then the fix (below).
8. **Small items.** The tests that can flake or prove nothing (T8), stale documentation (T9), rule 4 of the architecture rules (T10).

**The flaky test (T7).** `CreateAndPublishSession_WritesRowsThatSealAndVerifyAsync` seals once and expects two seals; it found none. `AuditOperations.SealAsync` documents that it seals nothing "when none was sealable or the app's own sealer was sealing at that moment". What the code says about the two suspected causes; neither is proven:

- **The sealer's lock: the likelier one.** `CommitSafeAuditRowSource` returns nothing when another run holds the advisory lock, for the whole of its transaction. The background sealer runs every 5 s of the host's clock (`AuditOptions.SealInterval`), and `SecurityEventStoreTests` moves the clock of the same collection's host one second per attempt. A run it triggers seals the rows of every test before it and may still hold the lock.
- **An older transaction: less likely to be the relay's.** The rows below `pg_snapshot_xmin` are sealable. No seal at all needs a transaction older than the *first* request's, still open at the seal. The relay's transactions are short, hold an id only when they write, and the one for this test's event starts after its rows have committed. Another writer (the sealer itself, the security event writer, autovacuum's `ANALYZE`) fits as well.

T7 shows which it is before it changes anything; if neither, or if the fault is in `src/`, it stops.

Files read to decide: the files the tickets touch; also `OutboxSignal.cs`, `Backoff.cs`, `EfOutboxStore.cs`, `MessagingModel.cs`, `MessageGate.cs`, `MessageConsumer.cs`, `DeadLetterFallback.cs`, `InMemorySubscription.cs`, `ExecutionContextMiddleware.cs`, `ExecutionContextSeed.cs`, `CommitSafeAuditRowSource.cs`, `AuditChainSealer.cs`, `AuditOperations.cs`, `SecurityEventStoreTests.cs`, `SealerStartTests.cs`, `exit-check.mjs`; `06` (all), `18` §2; plans 0026 and 0027; #1551, the comments of the tickets it cites and of epic #1410.

### Where each item goes

#1551's items, grouped.

| # | Item of #1551 | Checked at ef94bd8 | Verdict |
|---|---|---|---|
| 1 | #1473 a burst under one key | holds: `OutboxRelay.RunAsync`, `LoopAsync` | now: T2 |
| 2 | #1473 keys compared across tenants | holds: `SkipLockedOutboxClaims`; the in-memory transport too | now: T3 |
| 3 | #1437 log 5010's path; `type` dimension; `reason` a sentence | holds | now: T4 |
| 4 | #1430 exception at shutdown; #1439 fakes that throw from `ReleaseClaimsAsync` | holds; the audit sealer too | now: T5 (the fake it uses; the others drop) |
| 5 | #1419 all-zero tenant id | holds for an anonymous caller. An authenticated one is refused first as `Forbidden` (403) unless the app's evaluator grants something there | now: T6 |
| 6 | #1459 the flaky audit test | cause not proven | now: T7 |
| 7 | #1459 `RefusedToken…`; #1454 `RelayProbe`, S4; #1424 migrator branch; #1438 `DiscardedRow_DoesNot`; #1463 the offset clamp | hold | now: T8 |
| 8 | #1430 no test of a host without an outbox store | holds | now: T2 |
| 9 | #1474, #1473, #1457 articles; #1542, #1417 XML docs; #1442 XML doc | hold | now: T9 |
| 10 | #1472 rule 4 of `ShapeRules` | holds: ticked on #1551, not fixed | now: T10 |
| 11 | Records of plan 0027; #1442 amendment; exit check G1 and V4 | hold: `dotnet tool run yaf-compliance` exits 1, the form of T1 exits 0 | now: T1 |
| 12 | #1473 producer's topic against consumer's; #1439, #1450 the shutdown rule and a handler that ignores cancellation; #1427 `DisposeAsync` before the last settlement | hold | plan 0028, handed over by T1 |
| 13 | #1473 retention; #1461 attributes | hold | later: M10–M12 |
| 14 | #1436 dead-letter windows | hold; no transport of 1.0 takes that path | later: the first transport without `DeadLetter` |
| 15 | #1442 `EfOutboxStore.Add` in a query transaction | holds: the event is lost without an error, since the query saves nothing. A query handler that publishes is already against `06` §3 | later: M8, which adds the next units of work |
| 16 | #1425 `DateTime` members | holds; no contract has one | later: M10, with the contract analyzers |
| 17 | #1468 `RegistrationsPrivilegeRevocation` | holds | later: M12, by the owner's option (a) |
| 18 | #1453 no test of a handler that publishes | holds | later: M8, whose sample has one |
| 19 | #1426, #1453 `RedeliverAsync` loses a message or completes silently; #1453 `WaitForIdleAsync`; #1454 no test timeout | test hooks only, documented or bounded by the job's limit | drop |
| 20 | #1419 `AdditionalTenants` not copied | `YAF4004` leaves only YAF's entry points to set it | drop |
| 21 | #1420 `[Consumer(null)]` | the compiler warns on the `null` | drop |
| 22 | #1545 the relay inherits the starter's context | matters only to a host started inside an activity | drop |
| 23 | #1457 a `cref` counts as a use; #1471 `EffectOf` | a false positive with a clear message; an overload no one has asked for | drop |
| 24 | #1449 culture-sensitive order | the names are lower-case ASCII | drop |
| 25 | #1437 duplicated seed; #1425 `TraceParent`; #1424 type filter; #1427 and #1431 tests that pass without the change; #1453 `IntegrationTestApp`; #1455; #1542 publisher missing at startup (documented); nits | — | drop |
| 26 | #1426 second `DisposeAsync`; #1439 readiness on stop; #1456 the system actor; #1473 `subject`; #1460 typed-id keys; #1440 `IUnitOfWork` | `InMemorySubscription.DisposeAsync` returns at once the second time; `ShutdownHealthCheck` exists | drop, by the owner |
| 27 | #1413 `14` line 26; #1475 a name in `yaf-testing` | the amendment of 2026-12-09 in that section of `14` covers it; a nit | drop |
| 28 | Questions #1432 (does the parking attempt count as failed: yes, it is a failed attempt) and #1437 (`YafActivity.SetTag`: the messaging attributes carry no classified value) | — | drop |

#1546 (classified data in a nested type) and #1513 (NU1903) stay issues of their own.

### Alternatives rejected

| Alternative | Why not |
|---|---|
| T2: claim several rows of a key at once | A failed row must then hold back the later ones already claimed; the claim's rule is what keeps order across two relays |
| T2: claim again after any batch that was not empty | A batch whose rows all fail would claim again at once; a jittered backoff can be zero |
| T3: a tenant on `OutgoingMessage` and `IncomingMessage` | New public members that every transport must remember to use; the composite key needs neither |
| T3: an index on `(tenant_id, partition_key)` | Three migrations for a filter over a few rows |
| T4: the path in the dead letter only | The dead letter already holds the envelope; two texts to keep apart |
| T5: catching inside the cycle only | What the elevation or the scope throws when it closes still reaches the host |
| T7: retrying without finding the cause | A real sealing fault would stay hidden |

## Affected packages

| Layer | Package / area | Change |
|---|---|---|
| Core | none | none |
| Domain | none | none |
| Application | `YAF.Application` | XML docs only (T3, T9) |
| Infrastructure | `YAF.Infrastructure` | Relay (T2, T3, T5); in-memory transport (T3); envelope reader and dispatcher (T4) |
| Persistence | `YAF.Persistence.EfCore`, `.PostgreSql` | Audit sealer (T5); claim (T3) |
| Http | `YAF.Http` | `TenantResolution` (T6) |
| Adapters | none | none |
| Testing (`Testing`, `Testing.Integration`) | `YAF.Testing` | Rule 4 (T10) |
| Analyzers | none | none |
| Sample | `samples/conference/tests/` | T7, T8 |
| Templates | none | none |
| Docs | `docs/articles/`, `docs/spec/spec/`, `specs/0027-messaging-core/` | T1, T2, T3, T4, T9 |

## Public API, schema and error-code delta

- **Added** none.
- **Changed**, with no line in an approved file: the partition key a transport gets is `<tenant id>:<key>` (T3); the values of two metric dimensions (T4); a request with the all-zero tenant id gets `HttpErrors.MalformedTenant` (T6); rule 4 of the architecture rules also reports an integration event handler that is not `internal sealed` (T10).
- **Removed** none.

Breaking: no; nothing is released.
New dependency: no.

```factory:delta
{ "publicApi": [], "schema": [], "errorCodes": [], "contracts": [], "configuration": [], "telemetry": [], "dependencies": [], "editorconfig": [] }
```

## Schema and migration plan

None.

## Test strategy

| What must be true | Section | Ticket | Level | Test project |
|---|---|---|---|---|
| A burst under one key leaves without waiting for a poll; failing rows make no hot loop | `06` §3.1 | T2 | unit (host) | `Infrastructure.Tests` |
| One tenant's open or parked row does not hold back another's, in the outbox and the in-memory transport | `06` §3.1, §6.1 | T3 | integration (PostgreSQL), unit | `Persistence.EfCore.PostgreSql.Tests`, `Infrastructure.Tests` |
| No text of a message in a log or a dimension | `12` §2, §5 | T4 | unit (host) | `Infrastructure.Tests` |
| An exception during a stop is logged by type only | `12` §2 rule 3 | T5 | unit (host), integration | `Infrastructure.Tests`, `Persistence.EfCore.PostgreSql.Tests` |
| The all-zero tenant id is malformed | `09` §4, §5 | T6 | unit | `Http.Tests` |
| The audit test passes also while the cause T7 finds is present | `05` §7 | T7 | integration | `Catalog.Api.IntegrationTests` |
| Public integration event handlers are reported | `15` §4 item 4 | T10 | unit | `Testing.Tests` |

T8 changes tests of code that works: each changed test's failure is shown by a local break, reverted before the commit and named in the pull request.

## Risks and rollback

| Risk | Likelihood | Mitigation | Rollback |
|---|---|---|---|
| T2 claims in a tight loop | Low | It goes on only when a row left the backlog; a test counts the claims of a batch that settles nothing | Revert T2 |
| T3's composite key passes a broker's limit | Low | At most 237 characters; T1 hands the figure to plan 0028 | Revert the relay's line |
| T7 finds no cause | Medium | It stops with `needs-human` and what was tried | — |
| T10 fails an app with a public handler | Low | `15` §4 already demands it; the sample has none | Revert T10 |

## Verification commands

Git Bash, repository root, on the ticket's branch; `BASE` is `origin/main`.

V1, every ticket: `git diff --name-only $BASE...HEAD` lists only the ticket's touches; `node docs/spec/factory/.github/factory/size.mjs $BASE HEAD` is within 400; `node .github/scripts/sync-references.mjs --check` and `node .github/scripts/validate-instructions.mjs` exit 0.

V2, every ticket but T1, expected 0 errors, no warning but NU1903 (#1513), all tests passing (Docker running):

    dotnet restore YAF.slnx && dotnet build YAF.slnx -c Release --no-restore && dotnet test --solution YAF.slnx -c Release --no-build

The whole plan, on `main` after the last ticket: `node docs/spec/factory/.github/factory/exit-check.mjs specs/0029-messaging-followups/plan.md --post`. After T1, plan 0027's own exit check is run again the same way on `specs/0027-messaging-core/plan.md`.

```factory:exit
{
  "criteria": [
    {"text":"The full solution passes","checks":["X2"]},
    {"text":"The relay and the claim behave as amended (T2, T3, T5)","checks":["E1","E2"]},
    {"text":"The audit trail test holds ten times in a row (T7)","checks":["E3"]},
    {"text":"Plan 0027's exit check can run: its command passes and the old one is gone (T1)","checks":["G1","G2"]},
    {"text":"The plan still passes the plan gate's checks","checks":["PC"]}
  ],
  "checks": [
    {"id":"X2","title":"restore, build and all tests, with Docker","run":"dotnet restore YAF.slnx && dotnet build YAF.slnx -c Release --no-restore && dotnet test --solution YAF.slnx -c Release --no-build","expect":0},
    {"id":"E1","title":"the relay","run":"dotnet test --project tests/Infrastructure.Tests -c Release --no-build --filter-query \"/*/*/OutboxRelayTests/*\"","expect":0},
    {"id":"E2","title":"the claim","run":"dotnet test --project tests/Persistence.EfCore.PostgreSql.Tests -c Release --no-build --filter-query \"/*/*/OutboxClaimTests/*\"","expect":0},
    {"id":"E3","title":"the catalog's API tests, ten runs","run":"for i in 1 2 3 4 5 6 7 8 9 10; do dotnet test --project samples/conference/tests/Catalog/Api.IntegrationTests -c Release --no-build || exit 1; done","expect":0},
    {"id":"G1","title":"generated references","run":"dotnet run --project tools/Compliance -c Release -- check","expect":0},
    {"id":"G2","title":"plan 0027 names no missing tool","run":"! grep -q 'dotnet tool run yaf-compliance' specs/0027-messaging-core/plan.md","expect":0},
    {"id":"PC","title":"plan-check of this plan","run":"node docs/spec/factory/.github/factory/plan-check.mjs specs/0029-messaging-followups/plan.md --base HEAD","expect":0}
  ]
}
```

## Owner's questions

| # | Question | Options | Recommendation | Tickets |
|---|---|---|---|---|
| Q1 | **Order per tenant and key beyond the outbox.** You agreed the rule; the claim alone does not keep it, since a transport orders by the key it is given | (a) The relay gives the transport `<tenant id>:<key>`. The broker then sees the tenant id as part of a key; the envelope already carries it. (b) The claim only: in a transport a message that is retried or delayed still holds back another tenant's messages of the same key | (a): one line, and RabbitMQ gets it without doing anything | T3, T1 |
| Q2 | **The audit sealer's exception during a stop.** The triage names the relay; `AuditSealerService` has the same fault | (a) T5 fixes both, and is tier high for the audit path. (b) The relay only, tier low | (a): the same few lines and the same leak | T5 |

The plan and T1, T3 and T5 are written to the recommendations.

## Research

None: no third-party behaviour is new to this plan.

## Decision log

| Date | Decision | Reason | By |
|---|---|---|---|
| 2026-12-11 | **The follow-ups of plan 0027 run before M7's second plan**, with the triage on #1551: what is now, for plan 0028, later and dropped. "yes, follow up first pls" | The owner's words, in answer to the orchestrator's proposal; relayed by the orchestrator | Owner, 2026-12-11 |
| 2026-12-11 | **Events are ordered per tenant and partition key** | The owner agreed in the same answer | Owner, 2026-12-11 |
| 2026-12-11 | **This plan is 0029; the number 0028 stays reserved for M7's second plan (RabbitMQ).** Approved documents call that plan 0028: `18` §2, `14` and plan 0027 | Another number would make them wrong; a gap in the numbers costs nothing | Triage on #1551 |
| 2026-12-11 | Every item checked at ef94bd8. Beyond the triage: the in-memory transport orders across tenants too (Q1); the audit sealer has the relay's fault (Q2); the all-zero tenant id is normally a 500 only for an anonymous caller; a file the owner added to plan 0027's T66 (#1419) is missing from #1551's list, and T1 records it | "Where each item goes" | Planner |
| 2026-12-11 | The dead letter keeps the envelope and a reason without the JSON path | Approach, item 4 | Planner |
| 2026-12-11 | An unregistered type is counted as `unknown` | The text is the publisher's; a metric needs a bounded set (`12` §5) | Planner |
| 2026-12-11 | T1 is one ticket: the specification and plan 0027 together, one approval | Plan 0026's T7 did the same; no code in it | Planner |
| 2026-12-11 | Ticket keys written with "plan 0026's" or "plan 0027's" are those plans' | `plan-check.mjs` reads keys by their text | Planner |
| 2026-12-14 | **Correction to "The sealer's lock" and T7:** the suites that move the clock of the collection's `CatalogApiHost`, and so can start a run of the app's sealer, are the security pack's in the same collection, `CatalogCrossTenantRequests` and `CatalogPrivilegeRevocation`. `SecurityEventStoreTests` takes `CatalogApiHost` as a class fixture of its own, with its own container, so its clock never reaches the collection's database | T7's evidence on #1560 (comment 7635438902) and its closing comment; checked at d67fe35. Recorded by plan 0030's T1 | Planner of plan 0030 |

## Deviations from the specification

1. **`06` §3.1 and §6: a partition key orders the events of one tenant, and a transport gets `<tenant id>:<key>`** (the owner, 2026-12-11; Q1). `06` says "rows that share a `partition_key`", without the tenant. T1 amends it.
2. **`06` §3 and §6.1: `PublishOptions.DeduplicationId` is not carried through the outbox** (the owner's option (a) of 2026-12-10 on #1442, already built). `06` §6.1 says the in-memory transport honours it, which stays true of a message handed to the transport directly. T1 amends it.

T1's note in `18` §2 changes no scope: it lists what plan 0028 has to settle.

## Tickets

T1, T2, T4, T6, T7, T8 and T10 depend on nothing. T3 follows T2, and T5 follows T3, because all three change the relay. T9 follows T3 and T4, whose articles it edits. Three tickets are tier high and wait for the owner: T1, T5 and T6.

| Key | Title | Type | Area | Requirements | Depends on | Touches | Tier | Size | Failing test first | Verify |
|---|---|---|---|---|---|---|---|---|---|---|
| T1 | docs(specs): bring the messaging specification in step with plan 0027 | docs | specs | `06` §3, §3.1, §6.1; `18` §2; #1551 "Records"; Q1; deviations 1 and 2; `yaf-writing-plans` rule 12 | — | `docs/spec/spec/06-messaging.md`, `docs/spec/spec/18-build-plan.md`, `specs/0027-messaging-core/plan.md` | high | 60 | Check first: `grep -c "dotnet tool run yaf-compliance" specs/0027-messaging-core/plan.md` prints 2 and `grep -c "specs/0029-messaging-followups" docs/spec/spec/06-messaging.md docs/spec/spec/18-build-plan.md` prints 0 for each. `06` §3.1: a dated amendment note citing this plan and deviation 1: rows are compared by tenant and partition key, so no tenant's open or parked row holds back another's; the relay hands the transport `<tenant id>:<key>`; `yafpartition` keeps the publisher's key. `06` §6.1: a dated note citing deviation 2: the outbox does not carry `DeduplicationId`; a column may come with the SQS FIFO adapter. `18` §2: a dated note under the amendment that lists plan 0028: it also settles (i) that the producer's topic comes from `Messaging:App` and `Messaging:Service` and the consumer's from the wire name, and a mismatch is silent (`06` §6); (ii) whether "finished or returned" on stop (`06` §6.2, §7) lets a transport abandon a handler that ignores cancellation, and that a subscription's `DisposeAsync` returns only after the last settlement is recorded; (iii) that a partition key reaches a transport with up to 237 characters. Plan 0027: G1's `run` and V4 become `dotnet run --project tools/Compliance -c Release -- check`; decision-log rows for the owner's decision on #1442 (`DeduplicationId` is dropped by the outbox), for the files the owner added to touches (#1415, #1416, #1417, #1419, #1425, #1432, #1438, #1453), for the serializer fix in #1460 that shipped under a `feat(sample)` title, for the two fix tickets without a row (#1542, #1545), and for this correction, not quoting the old command | `! grep -q "dotnet tool run yaf-compliance" specs/0027-messaging-core/plan.md` exits 0; `grep -l "specs/0029-messaging-followups" docs/spec/spec/06-messaging.md docs/spec/spec/18-build-plan.md` lists both; `dotnet run --project tools/Compliance -c Release -- check` exits 0; `node docs/spec/factory/.github/factory/plan-check.mjs specs/0027-messaging-core/plan.md --base HEAD` exits 0; V1 |
| T2 | fix(infrastructure): relay a burst under one partition key without waiting for polls | fix | infrastructure | `06` §3.1; #1473, #1430 | — | `src/Infrastructure/Messaging/Outbox/OutboxRelay.cs`, `tests/Infrastructure.Tests/Messaging/OutboxRelayTests.cs`, `tests/Infrastructure.Tests/Messaging/OutboxRelayParkingTests.cs`, `tests/Infrastructure.Tests/Messaging/Fixtures/InMemoryOutboxStore.cs`, `docs/articles/messaging.md` | low | 120 | `OutboxRelayTests.RowsOfOneKey_GoOutWithoutATick`: three rows of one key are all published while the clock stands still — fails: one is. The fixture's claim leaves out a row whose key has an earlier unpublished row. `Cycle.RunAsync` returns true when the batch was full or it published or parked a row; `LoopAsync` drains while that holds and the cycle's poll interval has not passed, then measures. Also `OutboxRelayParkingTests.BatchThatSettlesNothing_IsNotClaimedAgainAtOnce` (one claim until the clock moves), `OutboxRelayTests.LongDrain_MeasuresTheBacklogEachPollInterval`, `OutboxRelayTests.HostWithoutAnOutboxStore_DoesNotRelay` (passes at once). The article's sentence on a burst (line 171) says what holds now | `dotnet test --project tests/Infrastructure.Tests -c Release` → passes; V2; V1 |
| T3 | fix(infrastructure): order events per tenant and partition key | fix | infrastructure | `06` §3.1, §6.1; `05` §4; deviation 1; Q1; #1473 | T2 | `src/Persistence.EfCore.PostgreSql/Messaging/SkipLockedOutboxClaims.cs`, `src/Infrastructure/Messaging/Outbox/OutboxRelay.cs`, `src/Infrastructure/Messaging/InMemory/InMemoryTransport.cs`, `src/Infrastructure/Messaging/Transports/OutgoingMessage.cs`, `src/Application/Messaging/PublishOptions.cs`, `tests/Persistence.EfCore.PostgreSql.Tests/Messaging/OutboxClaimTests.cs`, `tests/Infrastructure.Tests/Messaging/OutboxRelayTests.cs`, `tests/Infrastructure.Tests/Messaging/InMemoryTransportHooksTests.cs`, `docs/articles/messaging.md` | low | 110 | `OutboxClaimTests.Claim_OfAKeyTwoTenantsShare_TakesTheFirstRowOfEach` — fails: one row. The claim's subquery also compares `tenant_id`. Also `OutboxClaimTests.ParkedRow_DoesNotBlockAnotherTenant`; `OutboxRelayTests.ClaimedRow_IsPublishedThenMarked` expects the partition key `<tenant id>:session-1`, and a row without a key still gives none; `InMemoryTransportHooksTests.DeliverAsync_OfAKeyTwoTenantsShare_DoesNotWait` (while a handler holds tenant A's message, tenant B's is handled), and the existing assertion of that file on the message's key expects the composite one, the envelope's key unchanged. `TwoRelays_KeepTheOrderOfAKey` and the conformance suite pass unchanged. No migration. The XML docs of the two `PartitionKey` members and the article's line 168 say "per tenant and key" | `dotnet test --project tests/Infrastructure.Tests -c Release` and `dotnet test --project tests/Persistence.EfCore.PostgreSql.Tests -c Release` (Docker) → pass; `git diff --name-only $BASE...HEAD` lists no migration; V2; V1 |
| T4 | fix(infrastructure): keep a message's text out of logs and metric dimensions | fix | infrastructure | `12` §2, §5; `06` §4 step 1; #1437 | — | `src/Infrastructure/Messaging/Envelopes/EnvelopeSerializer.cs`, `src/Infrastructure/Messaging/Consuming/MessageDispatcher.cs`, `tests/Infrastructure.Tests/Messaging/EnvelopeSerializerTests.cs`, `tests/Infrastructure.Tests/Messaging/ConsumerPolicyTests.cs`, `tests/Infrastructure.Tests/Messaging/ConsumerTelemetryTests.cs`, `docs/articles/observability.md` | low | 80 | `ConsumerPolicyTests.PayloadThatDoesNotBind_ReasonNamesNoPath`: the settlement's reason and log 5010 hold the text "The data of <type> does not bind." and no path — fails: a path follows. Also `ConsumerTelemetryTests.TypeTheServiceDoesNotKnow_IsCountedAsUnknown` (ignored and dead-lettered), and the existing expectation of `Duplicates_Ignored_DeadLettered_AreCounted` for an unregistered type becomes `unknown` with reason `no_handler`; a registered type keeps its wire name. Log 5009 and the dead letter's envelope stay as they are; the comments that speak of the path are corrected. The article's line on `type` names `unknown` | `dotnet test --project tests/Infrastructure.Tests -c Release` → passes; V2; V1 |
| T5 | fix(infrastructure): log an exception during a stop by its type only | fix | infrastructure | `12` §2 rule 3; `06` §7; `05` §7; Q2; #1430, #1439 | T3 | `src/Infrastructure/Messaging/Outbox/OutboxRelay.cs`, `src/Persistence.EfCore/Audit/AuditSealerService.cs`, `tests/Infrastructure.Tests/Messaging/OutboxRelayTests.cs`, `tests/Infrastructure.Tests/Messaging/Fixtures/InMemoryOutboxStore.cs`, `tests/Persistence.EfCore.PostgreSql.Tests/Audit/AuditSealerTests.cs` | high | 110 | `OutboxRelayTests.ExceptionDuringStop_IsLoggedByTypeOnly`: a publish that throws `InvalidOperationException("attendee-0001@example.test")` once the host stops; no log record has an exception or that text, and one `OutboxRelayFailed` names the type — fails: the host logs the exception. `ExecuteAsync` of both services catches every exception but `OutOfMemoryException` while `stoppingToken` is cancelled: silent for `OperationCanceledException`, otherwise the existing failure event with the type. An exception while the host is not stopping still reaches the host. The fixture's `ReleaseClaimsAsync` no longer throws. Also `AuditSealerTests.Service_ExceptionDuringStop_IsLoggedByTypeOnly` | `dotnet test --project tests/Infrastructure.Tests -c Release` and `dotnet test --project tests/Persistence.EfCore.PostgreSql.Tests -c Release` (Docker) → pass; V2; V1 |
| T6 | fix(http): refuse the all-zero tenant id as malformed | fix | http | `09` §4 item 2, §5; `04` §7; #1419 | — | `src/Http/Authentication/TenantResolution.cs`, `tests/Http.Tests/Authentication/TenantResolutionTests.cs` | high | 50 | `TenantResolutionTests.EmptyTenantId_IsRefused`, for the header, the route segment and the claim, with an anonymous caller where the source allows one: `HttpErrors.MalformedTenant` — fails: the result holds the empty tenant. An id that parses to the all-zero UUID counts as malformed, also as the route value or query parameter compared with the tenant, where it is today a mismatch. No event is recorded. The summary says so | `dotnet test --project tests/Http.Tests -c Release` → passes; V2; V1 |
| T7 | test(sample): make the audit trail test hold while the app's sealer runs | test | sample | `05` §7; `15` §3; #1459 | — | `samples/conference/tests/Catalog/Api.IntegrationTests/Audit/AuditTrailTests.cs` | low | 50 | **Cause first**, as a comment on the ticket before any edit: (1) locally, hold each suspect open across the test's seal (the sealer's advisory lock on a second connection; a transaction with an id older than the test's rows) and note what the test then finds; (2) on the unchanged test, log at the seal whether the lock was taken and the snapshot's xmin against the rows' `xact_id`, and run the project, `SecurityEventStoreTests` next to it, until it fails or 30 times. The comment says which suspect the evidence supports. If neither, or if the fault is in `src/`, stop: `needs-human`. **Then**, for either suspect: the test seals again until its own two rows are sealed, through `Eventually.Async` with 30 s, because one call may rightly seal nothing (`AuditOperations.SealAsync`). Every assertion stays, with the same expected values: two rows, exactly two seals, `VerifyAsync` true. `AlteredRow_IsDetectedAsync` seals the same way. The failing test is the unchanged one under (1); the pull request quotes it | The evidence comment is on the ticket; under the step (1) that failed before, released after the first seal, the test passes; `dotnet test --project samples/conference/tests/Catalog/Api.IntegrationTests -c Release` (Docker) → passes ten times in a row; V2; V1 |
| T8 | test: make the messaging tests prove what they name | test | tests | `15` §3; `06` §8; #1459, #1454, #1424, #1438, #1463 | — | `samples/conference/tests/Catalog/Api.IntegrationTests/Telemetry/TelemetryTests.cs`, `tests/Persistence.EfCore.PostgreSql.Tests/Messaging/OutboxFixtures/RelayProbe.cs`, `tests/Persistence.EfCore.PostgreSql.Tests/Messaging/OutboxAcceptanceTests.cs`, `tests/Infrastructure.Tests/Messaging/MessagingBuilderTests.cs`, `tests/Infrastructure.Tests/Messaging/MessagingHealthTests.cs`, `samples/conference/tests/Registrations/Application.Tests/Attendees/InMemoryAttendeeReadModel.cs` | low | 90 | Each by a local break, reverted ("Test strategy"). `TelemetryTests`: `RefusedToken_CountsASecurityEventAsync` also waits for the elevation of reason `outbox-relay`; `CreateSession_EverySpanAndRecordCarriesTheCorrelationIdAsync`, which counts every span of the host, first waits for `_app.Messaging.WaitForIdleAsync`, so that no `send` span of an earlier test ends in it. `RelayProbe` enqueues a mark after the delay and before the commit. `TenantA_CannotReadTenantBsRows` asserts that both commands succeeded. `MessagingBuilderTests.MigratorHost_WithAnUnregisteredTransport_Starts` (new). `MessagingHealthTests.DiscardedRow_DoesNot` becomes `BacklogWithoutAParkedRow_IsHealthyAgain`, unchanged otherwise. `InMemoryAttendeeReadModel` refuses a negative offset and a limit below 1, so the clamp's test fails without the clamp. No assertion is removed | `dotnet test` of the four test projects → passes; the pull request names each break; V2; V1 |
| T9 | docs: correct what the articles say about messaging | docs | docs | `06` §3, §6; #1474, #1473, #1457, #1542, #1417, #1442 | T3, T4 | `docs/articles/testing.md`, `docs/articles/messaging.md`, `docs/articles/tenancy.md`, `docs/articles/configuration.md`, `docs/articles/observability.md`, `docs/articles/analyzers.md`, `src/Application/Messaging/PublishOptions.cs`, `src/Application/Telemetry/TelemetryCatalog.cs`, `src/Infrastructure/Messaging/YafMessagingExtensions.cs` | low | 60 | Check first: `grep -c "come with the milestone of the port they fake" docs/articles/testing.md` and `grep -c "^Not built yet: .*Messaging:Transport" docs/articles/configuration.md` print 1. `testing.md`: the fakes of key and field protection exist; where `RedeliverAsync`'s id comes from (`DeadLetters`, or the inbox row); the idle wait also does not end while a row is held behind a parked one. `messaging.md`: the sample sets `Messaging:Transport` in `appsettings.Development.json`. `tenancy.md` line 9: the outbox and inbox tables are built. `configuration.md` line 7: the transport is chosen by `Messaging:Transport`. `observability.md` line 9: audit emits signals. `analyzers.md`, YAF6001: an app's transport registers itself, inside the type that implements it. XML docs: `DeduplicationId` has no effect through the outbox; `TelemetryCatalogEntry.Owner` may be a source's name; `AddYafMessaging` registers a publisher only with an outbox registered before or inside the call. Each sentence is checked against `main` first | The greps print 0; `dotnet build YAF.slnx -c Release` has no new warning; `git diff $BASE...HEAD -- src` changes only `///` lines; V2; V1 |
| T10 | fix(testing): hold integration event handlers to the internal sealed rule | fix | testing | `15` §4 item 4; #1472 | — | `src/Testing/Architecture/ShapeRules.cs`, `tests/Testing.Tests/Architecture/YafArchitectureShapeTests.cs` | low | 20 | `YafArchitectureShapeTests.NotInternalSealed_IsAViolation`, a new case: a public sealed class implementing `IIntegrationEventHandler<>` in `Acme.Application` — fails: no violation. The contract joins `s_internalSealedContracts` and the comment above it | `dotnet test --project tests/Testing.Tests -c Release` and `dotnet test --project tests/Architecture.Tests -c Release` → pass; V2; V1 |

## Closing summary

#1551 can close once this plan merges: every item has a ticket, a place in plan 0028 (T1 hands it over), a later milestone, or is dropped.
