# 0031 — Cleanup before M8: plan

**Spec** `specs/0000-framework/` (here `docs/spec/`): `06` §6 and §7, `10` §1, `12` §2, `14` §1, `15` §3; ADR-0001 and `adr/AGENTS.md` rules 1 and 2 (who accepts an ADR); ADR-0030 and ADR-0032 to ADR-0046. Source: follow-up issue #1675 of plan `specs/0030-m7-followups/plan.md` (epic #1642), the owner's triage of 2026-12-14 on it, and the owner's decision of the same day recorded on #1676 (comment 7713731584). No `spec.md`: this is work of the initial build (`specs/AGENTS.md` rule 2) · **Status** Draft · **Model** Opus

## Approach

On 2026-12-14 the owner triaged #1675 and accepted every ADR still Proposed on `main`, ADR-0030 and ADR-0032 to ADR-0046 (decision log). This plan takes what the triage put into plan 0031. Every item was checked against `origin/main` at 028535a, after plan 0030's tickets had merged ("Where each item goes"). All hold. Two were wider than #1675 said, and the tickets cover the wider reading: the summary of `TopologyMode` is stale as well as its two members, and the queued callers of `RabbitMqConnection` are woken by nothing because the disposal of a `SemaphoreSlim` drops them (research §1). Six tickets, all independent:

1. **The ADRs (T1).** The 16 ADRs still Proposed on `main` at 028535a, ADR-0030 and ADR-0032 to ADR-0046, change the word Proposed in their status line to Accepted, and their rows in `docs/spec/adr/README.md` lose "(Proposed)", as #695 did for ADR-0031 (commit 9ab7116). A qualifier after the status word stays: ADR-0037's line becomes `> **Status** Accepted; guidance on experimental diagnostics superseded in part by ADR-0039`, ADR-0041's `> **Status** Accepted; allow-list (decision 2) extended by ADR-0042`. None of the 16 is wholly superseded: the status lines of every ADR name only parts superseded or extended, and the ADRs the 16 supersede in part (ADR-0003, ADR-0006, ADR-0010, ADR-0012, ADR-0017, ADR-0023, ADR-0025 to ADR-0027, ADR-0029, and within the set ADR-0037 and ADR-0041) are Accepted or in the set. No ADR is Rejected, so none of the 16 depends on a rejected one. Nothing else changes: the status lines and index rows of the ADRs they supersede in part already name them (ADR-0012 names ADR-0043 and ADR-0046; ADR-0003, ADR-0006, ADR-0011, ADR-0018 and ADR-0019 name ADR-0043). The template `0000-adr-template.md` lists Proposed among the allowed values and stays. No file of the specification calls any of the 16 Proposed. Plan 0030's item 64 says ADR-0044 to ADR-0046 were Proposed; that is a finished plan's record of its day and stays.
2. **The relay's stop (T2).** `OutboxRelay.Cycle.ReleaseAsync` (`OutboxRelay.cs:212–222`) logs 5008 with "the relay has stopped" when releasing the claims fails. `ExceptionDuringStop_IsLoggedByTypeOnly` covers the same text from `ExecuteAsync` (line 71), not this path: no test store throws from `ReleaseClaimsAsync` while the relay stops. The test store gains a failure for that call, and a test proves the record. The code works; the test's failure is shown by a local break, as plan 0030's T12 did.
3. **Two stale comments (T3).** `YafMessagingBuilder.cs:134` credits `MessagingOptionsValidation` with reporting an unconvertible value by key; `StartupChecks.ValidateSection` does that (`src/Application/Configuration/StartupChecks.cs:66–73`; `PublishedEventNames.cs:36` already says "the validation of the section"). Line 116 of the same file is right: a missing key is `MessagingOptionsValidation`'s. The XML doc of `TopologyMode` calls `Validate` "the default outside Development" and `Provision` "for Development and tests" (lines 9 and 12), and its summary says that a transport "creates nothing on the broker unless it is told to" (lines 4–5). Since ADR-0046, `Messaging:Topology` defaults to `Provision` in every environment (`MessagingOptions.cs:32–38`); `Validate` is only the enum's zero value.
4. **The connection's disposal (T4).** `RabbitMqConnection.DisposeAsync` releases its gate once and then disposes it. A disposal drops the semaphore's queued waiters without completing them (research §1), so with two or more first-use callers queued behind the disposal, the first wakes and the rest wait until their token cancels. The fix leaves the gate undisposed: then every queued caller wakes in turn, finds the disposal under the gate and throws `ObjectDisposedException`. The same ticket makes the test of a disposal that overlaps the first use prove, on the broker, that the late-opened connection is closed (research §3).
5. **The settlement test (T5).** `SettlementOnABrokenChannel_IsLoggedByType` watches the process-wide `TaskScheduler.UnobservedTaskException` and asserts that no `OperationInterruptedException` reaches it. The project's test classes run in parallel (research §4), so a fault of another class finalised during its collections could fail it. Its class becomes a collection of its own that never runs in parallel, as `ErrorCatalogStartupTests` is.
6. **The sample's README (T6).** Two `dotnet user-jwts create` runs against the AppHost leave only `ValidAudiences: ["registrations"]`: each run replaces the scheme's audiences (research §2). One run with `--audience catalog --audience registrations` writes both, and its one token carries both audiences. The AppHost hands the same section to both APIs (`Program.cs:62–73`), so that token is accepted by both, and the README's second token goes.

Files read to decide: `OutboxRelay.cs`, `OutboxRelayTests.cs`, `InMemoryOutboxStore.cs`, `ShutdownTests.cs`, `YafMessagingBuilder.cs`, `StartupChecks.cs`, `PublishedEventNames.cs`, `MessagingOptionsValidator.cs`, `MessagingOptions.cs`, `TopologyMode.cs`, `RabbitMqConnection.cs`, `RabbitMqConnectionTests.cs`, `RabbitMqSubscriptionTests.cs`, the project file of `Messaging.RabbitMq.Tests`, `ErrorCatalogStartupTests.cs`, `YafRabbitMqFixture.cs`, `DevelopmentIssuer.cs`, the sample's `README.md` and the AppHost's `Program.cs`; `docs/reference/configuration-reference.md`; ADR-0003, ADR-0006, ADR-0011, ADR-0012, ADR-0018, ADR-0019, ADR-0043 to ADR-0046 and `docs/spec/adr/README.md`; `adr/AGENTS.md`; commit 9ab7116; `policy.json`; plans 0017 and 0030; #1675 and its triage comment; epic #1642's last comments.

### Where each item goes

Items of #1675, in its order, checked at 028535a.

| # | Item | Checked at 028535a | Verdict |
|---|---|---|---|
| 1 | `OutboxRelay.cs:220`: no test of the "relay has stopped" ending of `Cycle.ReleaseAsync` (#1658 F1) | holds: every test store's `ReleaseClaimsAsync` either succeeds or is never reached during a stop | now: T2 |
| 2 | `YafMessagingBuilder.cs:134` credits `MessagingOptionsValidation` (#1661 F1) | holds | now: T3 |
| 3 | `RabbitMqConnection`: only one queued first-use caller wakes after the disposal (#1666 F2) | holds; the cause is the disposal of the gate (research §1) | now: T4 |
| 4 | `RabbitMqConnectionTests.cs:43` asserts only `IsOpen == false` (#1666 F1) | holds | now: T4 |
| 5 | `SettlementOnABrokenChannel_IsLoggedByType` and the process-wide event (#1671) | holds: the project's classes run in parallel (research §4) | now: T5 |
| 6 | The quorum check keeps the literal `"quorum"` (#1641 F2) | — | dropped by the owner: the fix needs a source change for a test |
| 7 | `samples/conference/README.md`, `dotnet user-jwts` | holds (research §2) | now: T6 |
| 8 | `TopologyMode.cs`, lines 9 and 12 | holds; lines 4–5 are stale too (found while checking) | now: T3 |
| 9–12 | Plan 0030's own record | — | dropped by the owner: the plan is finished, and each item is on its ticket or pull request |
| — | The owner accepts every ADR still Proposed | holds: 16 ADRs, ADR-0030 and ADR-0032 to ADR-0046, are Proposed | now: T1 |

### Alternatives rejected

| Alternative | Why not |
|---|---|
| T1 inside a ticket that edits the specification | An ADR's status is a record of its own, approved on its own (plan 0017's T7). No specification text changes with the acceptance |
| T1 as one ticket per ADR, or per group of ADRs | Sixteen status words of one decision; one approval of about 32 changed lines is reviewed as easily as one of four |
| T3 as two tickets, one per file | Two comment fixes of a few lines in `YAF.Infrastructure`'s messaging, both tier low; one review instead of two ("Token economy"). Plan 0017's T5 grouped stale texts the same way |
| T4: a disposal token source linked into `WaitAsync`, cancelled before the gate is disposed | More code and a second disposable for the same result; kept as the fallback if the analyzers require the gate to be disposed (T4's row) |
| T4: keep disposing the gate, and have each woken caller release it before the disposal | The disposal cannot know how many callers are queued; any caller that queues late is dropped again |
| T4's tests without a hook, relying on the first use being slower than the test's next calls | The order of the callers decides which one is dropped (research §1); a test that depends on timing could pass on a bad fix |
| T4's broker-side proof by listing connections (`rabbitmqctl` or the management API) | The fixture's container is private and its image has no management plugin; exposing either is new public API in `YAF.Testing.Integration` for one test. An exclusive queue proves the same through AMQP (research §3) |
| T5: move the test into a class of its own | It uses the class's helpers (`Subscribe`, `PublishAsync`, `ReturnedAsync`, `Abandon`); copying them adds about a hundred lines to keep eight tests of one class apart. The class's other seven tests take seconds |
| T5: turn off parallel collections for the whole project | Slows every RabbitMQ test for one test's sake |
| T6: keep two tokens, each from its own run with both audiences | The second run replaces nothing then, but both tokens are the same in what they allow; one is simpler to follow |

## Affected packages

| Layer | Package / area | Change |
|---|---|---|
| Core | none | none |
| Domain | none | none |
| Application | none | none |
| Infrastructure | `YAF.Infrastructure` | A comment in `YafMessagingBuilder.cs`, the XML doc of `TopologyMode` (T3) |
| Persistence | none | none |
| Http | none | none |
| Adapters | `YAF.Messaging.RabbitMq` | The connection's disposal and an internal test hook (T4) |
| Testing (`Testing`, `Testing.Integration`) | none | none |
| Analyzers | none | none |
| Sample | `samples/conference` | The README's AppHost token (T6) |
| Templates | none | none |
| Docs | `docs/spec/adr/` | The status of 16 ADRs and their index rows (T1) |
| Tests | `Infrastructure.Tests`, `Messaging.RabbitMq.Tests` | T2, T4, T5 |

## Public API, schema and error-code delta

- **Added** none. T4's hook is internal.
- **Changed** none. T3 changes the XML doc of the public enum `TopologyMode`, not its members or values.
- **Removed** none.

Breaking: no.
New dependency: no.

```factory:delta
{ "publicApi": [], "schema": [], "errorCodes": [], "contracts": [], "configuration": [], "telemetry": [], "dependencies": [], "editorconfig": [] }
```

## Schema and migration plan

None.

## Test strategy

| What must be true | Section | Ticket | Level | Test project |
|---|---|---|---|---|
| No ADR is Proposed, with nothing else in the 16 changed | `adr/AGENTS.md` rules 1, 2 | T1 | documentation check | T1's verify |
| A claim release that fails during the stop is logged by type, "the relay has stopped", with no value | `12` §2; `06` §7 | T2 | unit (host) | `Infrastructure.Tests` |
| The comments say who reports a value and which topology mode is the default | ADR-0046; `10` §1 | T3 | documentation check | T3's verify; the build |
| Every caller queued behind the disposal throws `ObjectDisposedException`; a connection opened late is closed on the broker | `06` §6 | T4 | integration (RabbitMQ) | `Messaging.RabbitMq.Tests` |
| The test of a failed settlement runs with no other test beside it | `15` §3 | T5 | test configuration | `Messaging.RabbitMq.Tests` |
| The README's commands give the AppHost both audiences | `14` §1 | T6 | manual run of the commands | — |

T2 tests code that works: its failure is shown by a local break, reverted before the commit and named in the pull request. T5 changes how a test runs, not what it asserts. T1, T3 and T6 change no behaviour; each is checked by its greps, and T3 by the build.

## Risks and rollback

| Risk | Likelihood | Mitigation | Rollback |
|---|---|---|---|
| T4: the analyzers report the undisposed gate (CA2213) | Low: the rule's cause is a type that implements `IDisposable` (research §1) | The fallback in T4's row; never a suppression (hard rule 1) | Revert T4 |
| T4: the hook leaks into a production path | Low | Internal, null outside tests, as plan 0030's T7 and T10 did | Revert T4 |
| T5: xUnit refuses a collection definition on a class that also takes a class fixture | Low | The ticket stops with `needs-human` and what was tried; moving the test is the other option | Revert T5 |
| T6: the AppHost's walkthrough fails with one token | Low | The implementer runs the command and reads the written file and the token (T6's row); the end-to-end tests use a token of both APIs' audiences already | Revert T6 |

## Verification commands

Git Bash, repository root, on the ticket's branch; `BASE` is `origin/main`.

V1, every ticket: `git diff --name-only $BASE...HEAD` lists only the ticket's touches; `node docs/spec/factory/.github/factory/size.mjs $BASE HEAD` is within 400; `node .github/scripts/sync-references.mjs --check` and `node .github/scripts/validate-instructions.mjs` exit 0.

V2, T2 to T5, expected 0 errors, 0 warnings, all tests passing (Docker running):

    dotnet restore YAF.slnx && dotnet build YAF.slnx -c Release --no-restore && dotnet test --solution YAF.slnx -c Release --no-build

The whole plan, on `main` after the last ticket: `node docs/spec/factory/.github/factory/exit-check.mjs specs/0031-pre-m8-cleanup/plan.md --post`.

```factory:exit
{
  "criteria": [
    {"text":"The full solution passes","checks":["X2"]},
    {"text":"ADR-0030 and ADR-0032 to ADR-0046 are Accepted; no ADR is Proposed (T1)","checks":["E1"]},
    {"text":"The relay's tests pass, the failed release during a stop among them (T2)","checks":["E2"]},
    {"text":"The messaging comments are correct (T3)","checks":["E3"]},
    {"text":"The RabbitMQ adapter's tests pass, the subscription tests in a collection of their own (T4, T5)","checks":["E4","E5"]},
    {"text":"The README creates one AppHost token for both audiences (T6)","checks":["E6"]},
    {"text":"This plan still passes the plan gate's checks","checks":["PC"]}
  ],
  "checks": [
    {"id":"X2","title":"restore, build and all tests, with Docker","run":"dotnet restore YAF.slnx && dotnet build YAF.slnx -c Release --no-restore && dotnet test --solution YAF.slnx -c Release --no-build","expect":0},
    {"id":"E1","title":"no ADR Proposed","run":"test \"$(grep -l '^> \\*\\*Status\\*\\* Proposed' docs/spec/adr/0*.md | grep -vc 0000-adr-template)\" -eq 0 && test \"$(grep -c '(Proposed)' docs/spec/adr/README.md)\" -eq 0","expect":0},
    {"id":"E2","title":"the relay tests","run":"dotnet test --project tests/Infrastructure.Tests -c Release --no-build --filter-query \"/*/*/OutboxRelayTests/*\"","expect":0},
    {"id":"E3","title":"the messaging comments","run":"! grep -q 'MessagingOptionsValidation reports it by key' src/Infrastructure/Messaging/YafMessagingBuilder.cs && ! grep -qE 'default outside Development|For Development and tests|creates nothing on the broker unless' src/Infrastructure/Messaging/Transports/TopologyMode.cs","expect":0},
    {"id":"E4","title":"the RabbitMQ adapter's tests","run":"dotnet test --project tests/Messaging.RabbitMq.Tests -c Release --no-build","expect":0},
    {"id":"E5","title":"the subscription tests run alone","run":"grep -q 'CollectionDefinition(DisableParallelization = true)' tests/Messaging.RabbitMq.Tests/RabbitMqSubscriptionTests.cs && grep -q 'Collection<RabbitMqSubscriptionTests>' tests/Messaging.RabbitMq.Tests/RabbitMqSubscriptionTests.cs","expect":0},
    {"id":"E6","title":"one AppHost token","run":"f=samples/conference/README.md; test \"$(grep -c 'user-jwts create --project samples/conference/src/AppHost' $f)\" -eq 1 && grep -q -- '--audience catalog --audience registrations' $f && ! grep -q 'REGISTRATIONS_TOKEN' $f","expect":0},
    {"id":"PC","title":"plan-check of this plan","run":"node docs/spec/factory/.github/factory/plan-check.mjs specs/0031-pre-m8-cleanup/plan.md --base HEAD","expect":0}
  ]
}
```

## Research

[research.md](./research.md): §1 the disposal of `SemaphoreSlim` (T4); §2 `dotnet user-jwts create --audience` (T6); §3 exclusive queues on RabbitMQ (T4); §4 parallel test collections in xUnit v3 (T5).

## Decision log

| Date | Decision | Reason | By |
|---|---|---|---|
| 2026-12-14 | **Triage of #1675:** "yes, go ahead, include 0043 too". Items 1–5, 7 and 8 are fixed in plan 0031; item 6 (the quorum literal) and items 9–12 (plan 0030's own record) are dropped | The owner's words in the orchestrator's chat, recorded on #1675 (comment 7713153041) and on epic #1642. Item 6 needs a source change for a test; plan 0030 is finished and each of items 9–12 is recorded on its ticket or pull request | Owner, 2026-12-14 |
| 2026-12-14 | **ADR-0043, ADR-0044, ADR-0045 and ADR-0046 are accepted.** One ticket (T1) changes their status lines and their index rows, as #695 did for ADR-0031 | The owner's words in the orchestrator's chat: "please mark the mentioned adrs as accepted" (ADR-0044 to ADR-0046), recorded on epic #1642 (comment 7713101669), and "include 0043 too", recorded on #1675 (comment 7713153041). The owner's approving review of T1's pull request is the act (`adr/AGENTS.md` rule 2) | Owner, 2026-12-14 |
| 2026-12-14 | **Every ADR still Proposed is accepted:** "accept the adrs too". T1 widens from ADR-0043 to ADR-0046 to the 16 ADRs Proposed on `main`, ADR-0030 and ADR-0032 to ADR-0046 | The owner's words in the orchestrator's chat, recorded on #1676 (comment 7713731584), after the plan's doc review passed. The owner's approving review of T1's pull request is the act (`adr/AGENTS.md` rule 2) | Owner, 2026-12-14 |
| 2026-12-14 | Every item checked at 028535a. Found while checking: the summary of `TopologyMode` (lines 4–5) is stale too; the queued callers are dropped by the disposal of the gate (research §1) | "Where each item goes" | Planner |
| 2026-12-14 | T1 changes only the 16 status words and 16 index rows, keeping the qualifiers of ADR-0037 and ADR-0041. None of the 16 is left out: none is wholly superseded, and no ADR is Rejected. The status lines and index rows of the ADRs they supersede in part already name them; plan 0030's item 64 and the template stay | An accepted ADR is not edited beyond its status (`adr/AGENTS.md` rule 1); a finished plan's record is not rewritten | Planner |
| 2026-12-14 | T3 holds items 2 and 8 together | Two comment fixes, both tier low, in one package ("Alternatives rejected") | Planner |
| 2026-12-14 | T4 leaves the gate undisposed; a disposal token source is the fallback if the analyzers require the disposal | The smallest change that wakes every queued caller; the gate has no wait handle to free (research §1) | Planner |
| 2026-12-14 | T4 adds one internal hook to `RabbitMqConnection`, run after a connection is created and before the disposal is checked | It makes the order of the callers certain and gives the test the late connection for the broker-side proof (research §3); plan 0030's T7 and T10 hooks are the precedent | Planner |
| 2026-12-14 | T5 makes `RabbitMqSubscriptionTests` a collection of its own with parallelization off, as `ErrorCatalogStartupTests` is | xUnit v3 runs the project's classes in parallel (research §4); the precedent needs no CA1515 exemption | Planner |
| 2026-12-14 | T6: one `dotnet user-jwts create` with both audiences, one token for both APIs | Each run replaces the audiences; one run writes both and the token carries both (research §2); both APIs get the same section (`Program.cs:62–73`) | Planner |
| 2026-12-14 | Folder `0031-pre-m8-cleanup`, branch `docs/0031-pre-m8-cleanup` from `origin/main` at 028535a; written on Opus | The orchestrator's brief; `AGENTS.md`, "Token economy" | Planner |
| 2026-12-14 | Ticket keys written with "plan 0017's" or "plan 0030's" are those plans' | `plan-check.mjs` reads keys by their text | Planner |

## Deviations from the specification

None. T1 is the acceptance that `adr/AGENTS.md` rule 2 leaves to a human.

## Tickets

All six tickets depend on nothing and share no file, so any three may run at once. T1 is tier high and waits for the owner's approving review; the others are tier low.

| Key | Title | Type | Area | Requirements | Depends on | Touches | Tier | Size | Failing test first | Verify |
|---|---|---|---|---|---|---|---|---|---|---|
| T1 | docs(adr): accept every Proposed ADR | docs | adr | The owner's decisions of 2026-12-14 (#1675, epic #1642, #1676); `adr/AGENTS.md` rules 1, 2 | — | `docs/spec/adr/0030-benchmark-library.md`, `docs/spec/adr/0032-nuget-restore-without-lock-files.md`, `docs/spec/adr/0033-architecture-rules-in-the-testing-package.md`, `docs/spec/adr/0034-guard-changes-declared-by-a-plan.md`, `docs/spec/adr/0035-jwt-bearer-in-the-http-package.md`, `docs/spec/adr/0036-tenant-settings-before-a-save.md`, `docs/spec/adr/0037-diagnostics-middleware-in-the-http-package.md`, `docs/spec/adr/0038-options-binding-at-run-time.md`, `docs/spec/adr/0039-experimental-diagnostics-apis-in-the-http-package.md`, `docs/spec/adr/0040-microsoft-gen-logging-replaces-the-logging-generator.md`, `docs/spec/adr/0041-internals-visible-to-allow-list.md`, `docs/spec/adr/0042-internals-for-the-messaging-engines-and-their-test-hooks.md`, `docs/spec/adr/0043-aws-adapters-after-the-first-release.md`, `docs/spec/adr/0044-rabbitmq-client-in-the-rabbitmq-adapter.md`, `docs/spec/adr/0045-test-brokers-and-the-sample-apphost.md`, `docs/spec/adr/0046-topology-wake-up-and-claim-check-for-the-first-release.md`, `docs/spec/adr/README.md` | high | 32 | Check first: `grep -l "^> \*\*Status\*\* Proposed" docs/spec/adr/0*.md \| grep -vc 0000-adr-template` prints 16, and `grep -c "(Proposed)" docs/spec/adr/README.md` prints 16. In each of the 16 files only the word Proposed of line 3 becomes Accepted: `> **Status** Accepted`, and for ADR-0037 and ADR-0041 the qualifier after the word stays (`Accepted; guidance on experimental diagnostics superseded in part by ADR-0039`, `Accepted; allow-list (decision 2) extended by ADR-0042`). Each index row loses " (Proposed)" and nothing else. No other line changes, also not in the template or in the ADRs the 16 supersede in part, which already name them. Commit body as #695's: the owner accepted them on 2026-12-14 (#1675, #1642, #1676); only the status lines and their rows change | `grep -l "^> \*\*Status\*\* Proposed" docs/spec/adr/0*.md \| grep -vc 0000-adr-template` prints 0; `grep -c "(Proposed)" docs/spec/adr/README.md` prints 0; `grep -c "^> \*\*Status\*\* Accepted; " docs/spec/adr/0037-*.md docs/spec/adr/0041-*.md` prints 1 for each; `git diff --numstat $BASE...HEAD` shows 1 added and 1 deleted line for each ADR and 16 and 16 for the index; V1 |
| T2 | test(infrastructure): cover a claim release that fails during the relay's stop | test | infrastructure | `12` §2 rule 3; `06` §7; #1675 item 1 | — | `tests/Infrastructure.Tests/Messaging/OutboxRelayTests.cs`, `tests/Infrastructure.Tests/Messaging/Fixtures/InMemoryOutboxStore.cs` | low | 35 | `OutboxRelayTests.ReleaseFailingDuringStop_IsLoggedByTypeOnly`: the store's `ReleaseClaimsAsync` throws `InvalidOperationException("attendee-0001@example.test")` (a new `FailRelease` property of `InMemoryOutboxStore`, null by default, as `FailNextClaim`); the relay has claimed once; `StopAsync`. One record 5008, level Error, `ExceptionType` `System.InvalidOperationException`, message "A run of the outbox relay failed with System.InvalidOperationException; the relay has stopped"; no record holds `attendee-0001` or an exception. The code works: the failure is shown by a local break, `Running` in place of `Stopped` in `Cycle.ReleaseAsync` (`OutboxRelay.cs:220`), reverted before the commit; the pull request quotes the failure. No source file changes | Under the break the new test fails, without it it passes; `dotnet test --project tests/Infrastructure.Tests -c Release` → passes; `git diff $BASE...HEAD -- src` is empty; V2; V1 |
| T3 | docs(infrastructure): correct two stale comments of messaging | docs | infrastructure | ADR-0046 (decision on the default mode); `10` §1; #1675 items 2, 8 | — | `src/Infrastructure/Messaging/YafMessagingBuilder.cs`, `src/Infrastructure/Messaging/Transports/TopologyMode.cs` | low | 10 | Check first: `grep -c "MessagingOptionsValidation reports it by key" src/Infrastructure/Messaging/YafMessagingBuilder.cs` prints 1, `grep -cE "default outside Development\|For Development and tests\|creates nothing on the broker unless" src/Infrastructure/Messaging/Transports/TopologyMode.cs` prints 3. `YafMessagingBuilder.cs:134` says the validation of the section reports the value by key, as `PublishedEventNames.cs:36` does (it is `StartupChecks.ValidateSection`); line 116 stays. `TopologyMode`: the summary says that `Messaging:Topology` defaults to `Provision` in every environment (ADR-0046) and that `Validate` is the enum's zero value only; `Validate` is an opt-in for a broker managed elsewhere; `Provision` is the default of `Messaging:Topology`. Only comment and `///` lines change | The greps print 0 and 0; `git diff $BASE...HEAD -- src \| grep "^[-+] " \| grep -vE "^[-+] *//"` prints nothing; `dotnet build YAF.slnx -c Release` → 0 warnings; V2; V1 |
| T4 | fix(messaging-rabbitmq): release every caller queued behind the connection's disposal | fix | messaging-rabbitmq | `06` §6; #1675 items 3, 4; research §1, §3 | — | `src/Messaging.RabbitMq/RabbitMqConnection.cs`, `tests/Messaging.RabbitMq.Tests/RabbitMqConnectionTests.cs` | low | 100 | `RabbitMqConnectionTests.CallersQueuedBehindTheDisposal_AllThrow`: an internal hook of `RabbitMqConnection`, `Func<IConnection, Task>? Opened`, null outside tests and awaited after a connection is created and before the disposal is checked, holds the first `GetAsync`; the test then starts `DisposeAsync` and two more `GetAsync` calls with its own token, and lets the hook go. All three `GetAsync` calls throw `ObjectDisposedException` within 10 s and the disposal completes — fails: the last caller waits on the disposed gate until its token cancels. The fix: `DisposeAsync` no longer disposes the gate, with a comment saying why (research §1). If the build then reports CA2213 for `_gate`, the fallback instead: a disposal token source linked into the gate's `WaitAsync`, cancelled by `DisposeAsync` before it disposes the gate, a cancelled wait thrown as `ObjectDisposedException`; never a suppression. Also `GetAsync_AfterDispose_ThrowsAndOpensNothing` proves the close on the broker: through the hook the late connection declares an exclusive, server-named queue and waits until the disposal has started; after the `ObjectDisposedException` a passive declare of that queue from a connection of the test's own, on a new channel each try, fails with reply code 404 within 30 s — a connection still open gives 405 (research §3). The test no longer depends on timing | `dotnet test --project tests/Messaging.RabbitMq.Tests -c Release --filter-query "/*/*/RabbitMqConnectionTests/*"` (Docker) → passes ten times in a row; `dotnet test --project tests/Messaging.RabbitMq.Tests -c Release` → passes; `git diff $BASE...HEAD -- '*PublicAPI*'` is empty; V2; V1 |
| T5 | test(messaging-rabbitmq): keep the subscription tests out of parallel runs | test | messaging-rabbitmq | `15` §3; #1675 item 5; research §4 | — | `tests/Messaging.RabbitMq.Tests/RabbitMqSubscriptionTests.cs` | low | 6 | Check first: `grep -c "DisableParallelization" tests/Messaging.RabbitMq.Tests/RabbitMqSubscriptionTests.cs` prints 0. `RabbitMqSubscriptionTests` gets `[CollectionDefinition(DisableParallelization = true)]` and `[Collection<RabbitMqSubscriptionTests>]`, with a comment as in `ErrorCatalogStartupTests.cs`: `SettlementOnABrokenChannel_IsLoggedByType` watches the process-wide `TaskScheduler.UnobservedTaskException`, so no other test may run beside it. The class keeps its `IClassFixture<YafRabbitMqFixture>`; no test, assertion or other file changes, no `.editorconfig` entry. If xUnit refuses the pairing, stop: `needs-human` | The grep prints 1; `dotnet test --project tests/Messaging.RabbitMq.Tests -c Release` (Docker) → passes ten times in a row; `git diff $BASE...HEAD` adds only the two attributes and the comment; V2; V1 |
| T6 | docs(sample): create one AppHost token for both audiences | docs | sample | `14` §1; #1675 item 7; research §2 | — | `samples/conference/README.md` | low | 8 | Check first: `grep -c "user-jwts create --project samples/conference/src/AppHost" samples/conference/README.md` prints 2. Lines 65–66 become one command, `dotnet user-jwts create --project samples/conference/src/AppHost --audience catalog --audience registrations --name organiser   # prints a token`; line 73 names one token, in `TOKEN`; line 84 uses `$TOKEN`; the text may say that the token carries both audiences, so both APIs accept it. The implementer runs that command, checks that `samples/conference/src/AppHost/appsettings.Development.json` lists `catalog` and `registrations` under `ValidAudiences` and that `dotnet user-jwts print <id> --project samples/conference/src/AppHost --show-all` shows both audiences, then removes the token with `dotnet user-jwts remove <id> --project samples/conference/src/AppHost`. The file is ignored by git, so a copy may exist before the run: the implementer copies it aside first if it exists, and afterwards restores that copy, or deletes the file only when the run created it; the pull request says what it found and the SDK version (`dotnet --version`) | The grep prints 1; `grep -c -- "--audience catalog --audience registrations" samples/conference/README.md` prints 1; `grep -c REGISTRATIONS_TOKEN samples/conference/README.md` prints 0; `git status --porcelain` is clean after the run, and `appsettings.Development.json` is as it was before it; V1 |

## Closing summary

#1675 can close once this plan's tickets exist: every item has a ticket or was dropped by the owner.
