# 0035 — Second follow-ups of M8, after the sample flow: plan

**Spec** `specs/0000-framework/` (here `docs/spec/`): `07` §1, §2 and §4, `12` §1, §3, §4 and §9 item 1, `06` §2 and §4, `05` §3 and §7, `04` §9, `03` §2, `15` §3 and §4, `16` §1.1, §3 and §4; ADR-0026, ADR-0029. Source: follow-up issue #2024 of plan `specs/0033-m8-sample-flow/plan.md` with its triage, and issues #2012 and #2022. No `spec.md`: this is work of the initial build (`specs/AGENTS.md` rule 2) · **Status** Draft · **Model** Opus

## Approach

#2024 collects what the reviews of plan 0033 left below Major. Each item was checked against `origin/main` at 873a95d. Where the code says otherwise than the triage, this plan follows the code and says so. 25 tickets:

1. **The factory (T1–T4).** The guard scan skips the two lines `dotnet ef` generates in a migration (T1); the exit check keeps the full log of a failed command (T2); `plan-check.mjs` no longer takes a deleted file for a new one (T3); the full local test run is limited to one test project at a time (T4).
2. **The framework (T5–T9).** The instruments of one host are created once, the likely cause of the flaky `JobTelemetryTests` (T5); the correlation id on a consumer's span and log scope (T6, T7); why two hosts sealed the audit log (T8); the architecture rules also for `Conference.Contracts.Registrations` (T9).
3. **The sample's behaviour (T10–T15)** and **its tests (T16–T19).**
4. **The specification, XML docs and articles (T20–T25).** T20 writes into `07` §4 what the owner decided on 2026-12-18 in plan 0033, and into `16` what the sample does.

Issue #2011, typed ids or plain `Guid`s, gets its own ADR by the owner's decision. No ticket here decides it or waits for it.

**The flaky job telemetry tests (T5).** One host builds `JobsTelemetry` three times, two of them in hosted services that start together. Two threads that create one histogram at the same moment can publish two, and the test's collector may keep the one nobody records to (research §1: 679 of 5000 runs lost the measurement, 0 of 2000 when created one after the other). Waiting longer does not help. T5 proves this on the failing tests before it changes anything.

**Two sealers (T8, #2022).** The issue says a second elevation without `SingletonWorkerLockLost` (5024) means a defect in the lock. That does not follow. The test reads `Elevations` after it stopped all three hosts at once (`AuditSealerSingletonTests.cs`, line 90), and its clock step of `Audit:SealInterval` also wakes the two refused hosts to ask for the lock again. A host that asks just after the holder released its lock at the stop, and just before its own stop reaches it, takes the lock and elevates: a correct hand-over, with no 5024. This is read from the code, not reproduced. T8 tells three causes apart by the order of events, not by 5024 alone:

| Cause | What the record shows | What T8 does |
|---|---|---|
| A. Hand-over at the stop | The second elevation starts after the first holder's run ended; no 5024 | Reads the count before the hosts stop; the same three numbers stay asserted |
| B. Hand-over after a lost connection | 5024 of the first holder | Asserts one run at a time, and a 5024 for every hand-over before the stop |
| C. Two runs at once with both sessions alive | The two runs overlap and no connection broke | A defect: fixes the lock or the worker host, with the failing order as its test |

Each sealing batch also takes `pg_try_advisory_xact_lock` (`CommitSafeAuditRowSource`), so two instances do not seal one batch together.

`HolderStops_AnotherTakesOverAndSeals` has the same weakness: it stops the two remaining hosts together and then asserts one elevation between them. The window is narrower, since its clock moves only until one of the two holds the lock, but the other may still be asking when the stop comes. T8 applies its answer there too.

**Seats of a cancelled session (Q1).** The owner decided that a cancelled session keeps its seats until each registration has been cancelled and released, and that this is documented without changing behaviour. The code does the first half only. `ReleaseSeatRequestedV1` is published in one place, the timeout of `RegistrationProcess`; `CancelRegistrationHandler`, which the fan-out after a cancelled session reaches, publishes nothing. So those seats are never released. Asked again with that fact, the owner chose to document it (Q1, option (a)): T11, T20 and T25 say that the seats stay reserved.

**Files read to decide:** the files the tickets touch, and also `JobRunner.cs`, `JobExecution.cs`, `CronTrigger.cs`, `OutboxRelay.cs`, `MessageConsumer.cs`, `DeadLetterFallback.cs`, `AuditSealerWorker.cs`, `UnsealedAuditMonitor.cs`, `AuditRegistration.cs`, `CommitSafeAuditRowSource`, `MetricsCollector.cs`, `AsyncIdentity`; `gates.mjs`, `classify.mjs`, `policy.json`, `ci.yml`; every migration folder; plans 0033 and 0034; issues #2011, #2012, #2022 and #2024 with their comments.

### Where each item goes

"Now" names the ticket; "drop" says why.

| # | Item | Checked at 873a95d | Verdict |
|---|---|---|---|
| 1 | #1990: `Seat.Create` accepts a default `RegistrationId` | holds | now: T10 |
| 2 | #1991: `ListOpenOfSessionAsync` is unbounded; rejected registrations not in its test | holds | now: T15 |
| 3 | #1991: stale comment above `Table_HasThePolicyAsync` | holds | now: T15 |
| 4 | #1993: speakers and seats in one query; no order | holds (`SessionRepository.cs`) | now: T13 |
| 5 | #1994: an existence check decrypts personal data | holds: the handler reads the whole attendee only to test for null | now: T14 |
| 6 | #1995: the consumer is `ReserveSeatOnRequest` | holds in `16` §3. The examples in `06` §4 and the skill `yaf-messaging` handle another event, `RegistrationSubmittedV1`, so they do not refer to this class | now: T20 for `16` §3. The class is not renamed. The triage calls its name a wire name; the wire name is `catalog.seat-reservation`, from the attribute |
| 7 | #1996: actor and initiator of a release not asserted | holds; `SeatReservationTests` asserts them for a reservation | now: T16 |
| 8 | #1998: YAF4003's example lacks `cancel` | holds (`analyzers.md`, line 180) | now: T24 |
| 9 | #1998: "already published" for a cancelled session | holds, also for a closed one | now: T11, with a code of its own. Changing the text instead would edit a line of `errors.approved.txt` and leave a wrong code |
| 10 | #1998: a cancelled session keeps its seats | intended (owner), but nothing releases them | Q1; now: T11, T20, T25 |
| 11 | #1999: a reminder inside the quiet hours | holds: "start minus one day" may be past and outside the window, so the job is due at once | now: T12 |
| 12 | #2001: the XML doc of `Session.Cancel` omits a closed session | holds, also for `NotCancellable` | now: T11 |
| 13 | Cancel reasons are no `IErrorCatalog` entries | holds, and is right: a reason is data of a registration that was cancelled successfully. No `Result` fails with it and no problem document carries it. Hard rule 5 is about errors | drop |
| 14 | The settle tests use another principal than the real actor | holds: the job runs as `system:job:yaf.process.send` | now: T18 |
| 15 | #2007: the comment of `ProcessAsync` names the version | holds (`RegistrationProcessTests.cs`, line 278) | now: T18 |
| 16 | #2009: `TwoServices.InMemory()` repeats settings of `ConferenceBroker` | holds | drop: a few settings in two places of one test project, and no other ticket changes these files |
| 17 | #2013: two `[UserScoped]` cases stay skipped | holds: Registrations has no such request | drop: nothing to run them on |
| 18 | #2013: the project file's comment explains one of two `InternalsVisibleTo` | holds | now: T18 |
| 19 | #2023: the organiser's id is checked in span attributes only | holds; `12` §9 item 1 also covers logs | now: T17 |
| 20 | #1992: the XML docs of `AddYafPostgres` say "registers no lock" | holds | now: T21 |
| 21 | Flaky `ExceptionOutsideTheInnerTry_SetsTheStatusAndTheDuration` and `Duration_IsRecordedByQueueAndJobName` | a likely cause is found, not yet proven on the tests | now: T5 |
| 22 | #1944: one unidentified failure of `Infrastructure.Tests` | nothing to check: no test name | drop: reopen when it is seen again. The race of T5 may have been it |
| 23 | #2005: the execution context also lives during disposal | a record; the comment in `JobExecution.cs` says so | drop |
| 24 | The architecture tests skip `Conference.Contracts.Registrations` | holds | now: T9 |
| 25 | #2003: a blocking pass stalls the heartbeat | holds: only until the run first yields; a run that goes on after its lock is lost also gets no heartbeat | now: T22 |
| 26 | #2003: the gauges on a host that never held the lock | holds: `UnsealedAuditMonitor` creates them when it is first resolved; before that they are absent | now: T22 |
| 27 | #2003: the row of `ConnectionStrings:<name>-direct` | holds (`persistence.md`, line 337) | now: T22 |
| 28 | #2006: two statements of `cron-jobs.md` | hold; the second is now in line 56 | now: T23 |
| 29 | #2014: three statements of `jobs.md` | hold: a job without a tenant is completed after the commit | now: T23 |
| 30 | #2014: the `UseJobs` message names one context | holds; its XML docs promise both | now: T21, in the docs |
| 31 | #2015: `process-managers.md`, line 70 | holds | now: T24 |
| 32 | #1986: `messaging.md`, line 56 contradicts line 47 | holds | now: T24 |
| 33 | #2020: the README's layout, "Read more" and concept map | holds; "Read more" also lacks `jobs.md` and `process-managers.md` | now: T25 |
| 34 | #2005, #1982: risk table, counts, header, rows and issue bodies of plan 0033 | records | drop: that plan is finished |
| 35 | Decision (a) of 2026-12-18: `07` §4 needs a note on a host without `AddYafApplication` | holds | now: T20 |
| 36 | `plan-check.mjs` takes a deleted file for a new one | holds: once the deletion is merged, the path is not on the base, and `creates()` counts it | now: T3 |
| 37 | The guard scan flags what `dotnet ef` writes | holds: 62 and 33 such lines in four folders | now: T1 (owner) |
| 38 | Files outside the touches of plan 0033's tickets | records | drop: each is on its ticket |
| 39 | #2025: the assertion on `yaf_inbox_dead` cannot fail | holds: the runtime writes that table only on a transport without `DeadLetter` | now: T19 |
| 40 | The full run fails from load | owner's decision | now: T4; CI stays |
| 41 | `exit-check.mjs` keeps 40 lines | holds, and it deletes the full output | now: T2 |
| 42 | #2012, 1: `process {queue}` has no `yaf.correlation_id` | holds | now: T6 |
| 43 | #2012, 2: a consumer's log scope ends inside the DI scope | holds (`ConsumerContext.cs`) | now: T7 |
| 44 | #2022: two hosts sealed | not reproduced; three causes are possible | now: T8 |

### Alternatives rejected

| Alternative | Why not |
|---|---|
| T1: skip every finding in a migration | The owner allowed exactly two lines; another suppression in a migration must stay visible |
| T4: limit CI too | CI passes in parallel, and the owner keeps it |
| T5: one `JobsTelemetry` per host from the container | It changes the constructor call in `AsyncIdentity`, in a security-sensitive folder, for the same effect |
| T5: make the tests wait longer or retry | A collector on the wrong instrument never sees a value |
| T11: change the text of `already_published` | See item 9 |
| T15: page by offset | Jobs already scheduled may cancel registrations between two runs of the list; an id cursor does not depend on how many are left |

## Affected packages

| Layer | Package / area | Change |
|---|---|---|
| Core | none | none |
| Domain | none | none |
| Application | none | none |
| Infrastructure | `YAF.Infrastructure` | Instruments created under one lock (T5); the consumer's span (T6) and scope (T7); the worker host only when T8 finds a defect |
| Persistence | `YAF.Persistence.EfCore`, `.PostgreSql` | XML docs (T21); the advisory lock only when T8 finds a defect |
| Http | none | none |
| Adapters | none | none |
| Testing (`Testing`, `Testing.Integration`) | none | none |
| Analyzers | none | none |
| Sample | `samples/conference` | T10–T19, T25 |
| Templates | none | none |
| Docs | `docs/spec/`, `docs/articles/` | The factory kit, skills and root instructions (T1–T4); `07`, `16` (T20); articles (T6, T22–T24) |
| Tests | `Infrastructure.Tests`, `Persistence.EfCore.PostgreSql.Tests`, `Architecture.Tests` | T5–T9 |

## Public API, schema and error-code delta

- **Added** the error code `catalog.session.not_publishable` in the sample (T11).
- **Changed** publishing a cancelled or closed session answers that code in place of `catalog.session.already_published`, which stays for a published one (T11). The span `process {queue}` gets the attribute `yaf.correlation_id` (T6), a name that exists already.
- **Removed** none.

No public API of a package changes. `IAttendeeReadModel` and `IRegistrationRepository` are the sample's.

Breaking: no. Nothing is released before `1.0.0`.
New dependency: no.

```factory:delta
{ "publicApi": [], "schema": [], "errorCodes": ["catalog.session.not_publishable"], "contracts": [], "configuration": [], "telemetry": [], "dependencies": [], "editorconfig": [] }
```

## Schema and migration plan

None.

## Test strategy

| What must be true | Section | Ticket | Level | Test project |
|---|---|---|---|---|
| Exactly two generated lines, only in a migration, are no finding | ADR-0026 | T1 | unit (node) | the factory's script tests |
| A failed check's whole output can be read afterwards | ADR-0029 | T2 | unit (node) | the factory's script tests |
| A deleted file is no new name | ADR-0029 | T3 | unit (node) | the factory's script tests |
| The documented full run passes on a developer's machine | owner's decision | T4 | exit check X2 | — |
| One host publishes each instrument once; the two flaky tests stay green | `15` §3 | T5 | unit | `Infrastructure.Tests` |
| Correlation id on a consumer's span and on records written at disposal | `12` §1, §9 item 1 | T6, T7 | unit | `Infrastructure.Tests` |
| One sealer at a time, in both lock modes | `07` §4; `05` §7 | T8 | integration (PostgreSQL) | `Persistence.EfCore.PostgreSql.Tests` |
| Both contracts projects reference only YAF.Core | `06` §2; `15` §4 | T9 | architecture | `Architecture.Tests` |
| A seat names a registration; only a draft is published | `16` §3 | T10, T11 | unit | `Catalog.Domain.Tests`, `Catalog.Application.Tests` |
| No reminder inside the quiet hours or after the start | `07` §2; `16` §3 | T12 | unit | `Catalog.Application.Tests` |
| Seats and speakers come back in order, from split queries | `05` §3 | T13 | integration | `Catalog.Api.IntegrationTests` |
| Submitting decrypts nothing of the attendee | ADR-0005 | T14 | unit, integration | `Registrations.Application.Tests`, `Registrations.Api.IntegrationTests` |
| The fan-out reaches every open registration page by page | `05` §3; `16` §3 | T15 | unit, integration | `Registrations.Application.Tests`, `Registrations.Api.IntegrationTests` |
| Stamps of a release; no organiser's id in a log; the real actor; no refused message | `12` §9 item 1; `16` §1.1 | T16–T19 | integration | the sample's integration tests |
| Specification, XML docs, articles and README say what is built | `16` §4 | T20–T25 | documentation check | each ticket's verify |

T9, T16, T17, T18 and T19 change tests only and pass on correct code. Each is shown failing by a local break, reverted before the commit and named in the pull request.

## Risks and rollback

| Risk | Likelihood | Mitigation | Rollback |
|---|---|---|---|
| T5: the forced race does not make the flaky tests fail | Low | The ticket stops with `needs-human` and reports what it tried; no test is changed on a guess. T6 depends on it only for a shared file, so the dependency can then be lifted | Close T5 |
| T8 finds nothing in its runs | Medium | It stops with `needs-human` and the record of the runs. The assertion stays as it is, and the test may fail again | Close T8 |
| T8 finds a defect too large for the ticket | Low | It stops with the failing test; a plan update adds the fix | — |
| T1 hides a real suppression in a migration | Low | Whole-line match of two texts, only for `.cs` files below a `Migrations/` folder; migrations stay tier high, so the owner reads them | Revert T1 |
| T13: a seat is reserved between two split queries | Low | The save then fails on the aggregate's version, as any concurrent change does | Revert T13 |
| T17 finds the organiser's id in a log record | Low | That is a leak: the ticket stops with `needs-human` | — |
| T4: the full run takes about 10 minutes | Certain | Accepted by the owner; single projects run as before | Revert T4 |

## Verification commands

Git Bash, repository root, on the ticket's branch; `BASE` is `origin/main`.

V1, every ticket: `git diff --name-only $BASE...HEAD` lists only the ticket's touches; `node docs/spec/factory/.github/factory/size.mjs $BASE HEAD` stays within 400 and near the estimate; `node .github/scripts/sync-references.mjs --check` and `node .github/scripts/validate-instructions.mjs` exit 0.

V2, every ticket that changes code, tests or XML docs of the solution, with Docker running, expected 0 errors, no warning, all tests passing:

    dotnet restore YAF.slnx && dotnet build YAF.slnx -c Release --no-restore && dotnet test --solution YAF.slnx -c Release --no-build --max-parallel-test-modules 1

V3, every ticket that changes an article (T6, T22–T24): the DocFX site does not exist yet, so every included file and region is checked:

    for a in docs/articles/*.md; do
      grep -o '\[!code-[a-z]*\[\]([^)]*)' "$a" | sed 's/.*(\(.*\))/\1/' | while IFS='#' read -r file region; do
        test -f "docs/articles/$file" || { echo "$a: no file $file"; exit 1; }
        test -z "$region" || grep -q "#region $region" "docs/articles/$file" || { echo "$a: no region $region in $file"; exit 1; }
      done || exit 1
    done

V4, T1–T3: `node --test "docs/spec/factory/.github/factory/tests/*.test.mjs"` passes.

The whole plan, on `main` after the last ticket: `node docs/spec/factory/.github/factory/exit-check.mjs specs/0035-m8-second-followups/plan.md --post`.

```factory:exit
{
  "criteria": [
    {"text":"The full solution passes, one test project at a time","checks":["X2"]},
    {"text":"The factory's scripts pass their tests (T1-T3)","checks":["F1"]},
    {"text":"The documented full run is limited to one test project at a time (T4)","checks":["F2"]},
    {"text":"The job and consumer telemetry tests pass 20 times in a row within their project (T5-T7)","checks":["E1"]},
    {"text":"One of three hosts seals, in both lock modes, 10 times in a row (T8)","checks":["E2"]},
    {"text":"The contracts projects reference only YAF.Core (T9)","checks":["E3"]},
    {"text":"The sample's services pass on their own and across both, on both transports (T10-T19)","checks":["E4","E5","E6","E7"]},
    {"text":"Generated references are in sync","checks":["G1"]},
    {"text":"This plan still passes the plan gate's checks","checks":["PC"]}
  ],
  "checks": [
    {"id":"X2","title":"restore, build and all tests, with Docker","run":"dotnet restore YAF.slnx && dotnet build YAF.slnx -c Release --no-restore && dotnet test --solution YAF.slnx -c Release --no-build --max-parallel-test-modules 1","expect":0},
    {"id":"F1","title":"the factory's script tests","run":"node --test \"docs/spec/factory/.github/factory/tests/*.test.mjs\"","expect":0},
    {"id":"F2","title":"the limit in the root instructions and the plan template","run":"grep -q 'max-parallel-test-modules 1' docs/spec/agents/AGENTS.root.md && grep -q 'max-parallel-test-modules 1' docs/spec/agents/skills/yaf-writing-plans/references/plan-template.md","expect":0},
    {"id":"E1","title":"Infrastructure.Tests, 20 times","run":"for i in $(seq 20); do dotnet test --project tests/Infrastructure.Tests -c Release --no-build || exit 1; done","expect":0},
    {"id":"E2","title":"one sealer among three hosts, 10 times","run":"for i in $(seq 10); do dotnet test --project tests/Persistence.EfCore.PostgreSql.Tests -c Release --no-build --filter-query \"/*/*/AuditSealerSingletonTests/*\" || exit 1; done","expect":0},
    {"id":"E3","title":"Architecture.Tests","run":"dotnet test --project tests/Architecture.Tests -c Release --no-build","expect":0},
    {"id":"E4","title":"Catalog's tests on PostgreSQL","run":"dotnet test --project samples/conference/tests/Catalog/Api.IntegrationTests -c Release --no-build","expect":0},
    {"id":"E5","title":"Registrations' tests on PostgreSQL","run":"dotnet test --project samples/conference/tests/Registrations/Api.IntegrationTests -c Release --no-build","expect":0},
    {"id":"E6","title":"the sample across services on the in-memory transport","run":"CONFERENCE_TEST_TRANSPORT=InMemory dotnet test --project samples/conference/tests/Messaging.IntegrationTests -c Release --no-build","expect":0},
    {"id":"E7","title":"the sample across services on RabbitMQ","run":"CONFERENCE_TEST_TRANSPORT=RabbitMq dotnet test --project samples/conference/tests/Messaging.IntegrationTests -c Release --no-build","expect":0},
    {"id":"G1","title":"generated references","run":"dotnet run --project tools/Compliance -c Release -- check","expect":0},
    {"id":"PC","title":"plan-check of this plan","run":"node docs/spec/factory/.github/factory/plan-check.mjs specs/0035-m8-second-followups/plan.md --base HEAD","expect":0}
  ]
}
```

## Owner's questions

None is open.

| # | Question | Options | Answer | Changes |
|---|---|---|---|---|
| Q1 | **The seats of a cancelled session.** Your decision says they stay until each registration has been cancelled and released. The code cancels each registration but never asks Catalog to release its seat, so the seats stay for good | (a) Document that: the seats stay reserved, which has no effect, since a cancelled session takes no registrations. No behaviour changes. (b) Make it true: cancelling a registration because its session was cancelled also publishes `ReleaseSeatRequestedV1`. One more ticket in Registrations with a test across both services; T11, T20 and T25 then say so | (a), owner, 2026-12-19 | T11, T20, T25 |

## Research

[research.md](./research.md): §1 two threads that create one instrument (T5).

## Decision log

| Date | Decision | Reason | By |
|---|---|---|---|
| 2026-12-19 | Plan 0035 is made from the triage on #2024, with #2012 and #2022; the planner runs on Opus | Follow-ups of plan 0033 | Owner, 2026-12-19 |
| 2026-12-19 | #2011 is a separate ADR; this plan neither waits for it nor decides it | It is a rule of its own | Owner, 2026-12-19 |
| 2026-12-19 | A cancelled session keeping its reserved seats until each registration is cancelled and released is intended: document it, change no behaviour | Its second half does not match the code: Q1 | Owner, 2026-12-19 |
| 2026-12-19 | The guards gate skips exactly the lines `dotnet ef` generates in migrations (`#nullable disable`, `#pragma warning disable 612, 618`), only under `Migrations/`; everything else stays flagged. Tier high | Every migration pull request needed the `guard-change` label for them | Owner, 2026-12-19 |
| 2026-12-19 | The exit check's full Docker run is limited in parallel test projects, also in this plan's exit block, the plan template and the documented local command. CI stays parallel; plan 0033 is not changed | On the owner's machine the parallel run failed twice from load (138 and 130 tests, up to 59 containers); with `--max-parallel-test-modules 1` 3894 passed, 0 failed, 8 skipped, in 10 minutes | Owner, 2026-12-19 |
| 2026-12-19 | T5 locks on the host's `Meter` while a telemetry class creates its instruments, also in `MessagingTelemetry` | Creating one after the other lost nothing in 2000 runs. The messaging class has the same shape, with no failure seen yet | Planner |
| 2026-12-19 | T8 reads the order of events and has an answer for each of three causes | The absence of 5024 does not prove a defect ("Two sealers") | Planner |
| 2026-12-19 | T12: the reminder's time is moved from the later of now and a day before the start; when the result is not before the start, no reminder is scheduled | A session at 06:00 published at 23:00 the evening before would otherwise be reminded at 07:00, after it began | Planner |
| 2026-12-19 | Q1, option (a): document that the seats of a cancelled session stay reserved; no behaviour change | A cancelled session takes no registrations, so the seats have no effect | Owner, 2026-12-19 |
| 2026-12-19 | T12 confirmed: no reminder is scheduled when the quiet hours end at or after the session's start | The planner's proposal above | Owner, 2026-12-19 |
| 2026-12-19 | T6, T7 and T8 are tier high though their floor is low | T6 and T7 mirror two fixes of plan 0033 that were high so that the owner reads them (#2012). T8 changes what a test of the audit trail asserts, or the lock itself | Planner |

## Deviations from the specification

None.

## Tickets

T1–T4, T6–T9 and T20 are tier high and wait for the owner's approving review. T1 writes the two texts the scan looks for into the scanner and its tests, so its own pull request may show findings and need the `guard-change` label. T11 is tier medium (a declared error code). The others are tier low. Chains: T5 → T6 → T7 (`MessagingTelemetry.cs`, `ConsumerTelemetryTests.cs`); T12 → T23 (the reminder in `jobs.md`); T11, T12 → T25 (the ubiquitous language). Every other ticket depends on nothing and shares no file with another.

| Key | Title | Type | Area | Requirements | Depends on | Touches | Tier | Size | Failing test first | Verify |
|---|---|---|---|---|---|---|---|---|---|---|
| T1 | ci(factory): skip the lines dotnet ef generates in the guard scan | ci | factory | Owner's decision of 2026-12-19; ADR-0026 | — | `docs/spec/factory/.github/factory/guards.mjs`, `docs/spec/factory/.github/factory/tests/gates.test.mjs`, `docs/spec/adr/0026-coding-rules-for-agents-and-humans.md` | high | 50 | `findGuardChanges_LinesDotnetEfGeneratesInAMigration_AreNoFinding`: the two lines, one of them indented, added to a migration, its designer file and the model snapshot below `src/X/Migrations/`; fails: findings. Also, each still a finding: either line outside `Migrations/`; in a file there that is not `.cs`; with one more id, a comment or other text on the line; another pragma in a migration. The line is compared whole after trimming. ADR-0026's "Enforcement" gets a dated amendment note that names the two lines and the folder | V4; `grep -c "Amended 2026-12-19" docs/spec/adr/0026-coding-rules-for-agents-and-humans.md` prints 1; V1 |
| T2 | ci(factory): keep the full log of a failed exit check | ci | factory | #2024; ADR-0029 | — | `docs/spec/factory/.github/factory/exit-check.mjs`, `docs/spec/factory/.github/factory/tests/exit-check.test.mjs`, `docs/spec/factory/README.md` | high | 70 | `exitCheck_FailingCommand_KeepsItsWholeOutputInAFile`: a check with 50 lines that does not give its expected exit code; a file holds all 50, the console prints its full path, and the comment names only the file, as a path holds the user's name; fails: the output is gone. Also: a timed-out check keeps its file, and a check as expected keeps none. The files of one run are in one new folder of the system's temporary directory. The existing tests stay as they are. The README's section on the exit check says where the file is | V4; V1 |
| T3 | ci(factory): let a plan mark a file it deletes | ci | factory | #2024; ADR-0029 | — | `docs/spec/factory/.github/factory/plan-deps.mjs`, `docs/spec/factory/.github/factory/tests/plan-deps.test.mjs`, `docs/spec/agents/skills/yaf-writing-plans/SKILL.md` | high | 45 | `uses_FileMarkedDeleted_CreatesNoName`: one ticket touches `src/X/Bar.cs` with the note `(deleted)` after its code span, an earlier one names the type, and the file is not on the base; fails: a problem. `creates()` skips a touch with that note. Also: without the note the problem stays, and the overlap and tier checks still read the path. The skill's text on touches gives the form and says why: once the deletion is merged, an amendment's check would take the file for a new one | V4; `grep -c "(deleted)" docs/spec/agents/skills/yaf-writing-plans/SKILL.md` prints at least 1; V1 |
| T4 | docs(agents): run the full test suite one project at a time locally | docs | agents | Owner's decision of 2026-12-19 | — | `docs/spec/agents/AGENTS.root.md`, `docs/spec/agents/skills/yaf-writing-plans/references/plan-template.md`, `docs/spec/agents/skills/yaf-testing/SKILL.md`, `docs/spec/agents/skills/yaf-implementing-tickets/SKILL.md`, `docs/spec/agents/skills/yaf-orchestrating-work/SKILL.md`, `docs/spec/agents/skills/yaf-public-api-change/SKILL.md`, `docs/spec/agents/skills/yaf-security/SKILL.md` | high | 20 | Check first: `grep -c "max-parallel-test-modules"` over the seven files prints 0 for each. The full run with Docker gets `--max-parallel-test-modules 1` in the commands of the root instructions, in the template's verification commands and its exit block, and in the testing skill, whose comment "no Docker needed" on that command is corrected; so do the full runs in the evidence example of the implementing skill, the brief of the orchestrating skill and "Verify" of the skills on public API and security. The root instructions say why in one line: in parallel the containers of all projects run at once, and tests fail from load. They also say that the full run named anywhere else, as in the evidence tables of the pull request template and the review summary, means this command. Runs of one project, runs without Docker and CI stay | The same `grep` prints at least 1 for each file; `git diff --exit-code $BASE...HEAD -- .github/workflows` exits 0; V1 |
| T5 | fix(infrastructure): create the instruments of one host once | fix | infrastructure | #2024 (flaky job telemetry tests); `15` §3; research §1 | — | `src/Infrastructure/Jobs/JobsTelemetry.cs`, `src/Infrastructure/Messaging/MessagingTelemetry.cs`, `tests/Infrastructure.Tests/Telemetry/InstrumentCreationTests.cs` | low | 100 | Cause first. As a local break, `JobTelemetryTests` is made to create the duration histogram twice at the same moment, for example with a listener that holds the first publication until the second has come. `ExceptionOutsideTheInnerTry_SetsTheStatusAndTheDuration` and `Duration_IsRecordedByQueueAndJobName` must then fail as they did before; the runs are quoted on the ticket and the break is reverted. If they pass, the ticket stops and reports. Then the test that stays, `InstrumentCreationTests.TwoBuiltAtOnce_PublishEachInstrumentOnce`, for both classes: two threads released together build one each on one meter factory, 500 times, and each instrument is published once per factory; fails: some are published twice. Fix: each constructor creates its instruments while it holds a lock on the factory's `Meter`, which every instance of a host shares. `JobTelemetryTests` does not change | `for i in $(seq 30); do dotnet test --project tests/Infrastructure.Tests -c Release --no-build \|\| exit 1; done` exits 0; `git diff --exit-code $BASE...HEAD -- tests/Infrastructure.Tests/Jobs` exits 0; V2; V1 |
| T6 | fix(infrastructure): carry the correlation id on the consumer's process span | fix | infrastructure | #2012, item 1; `12` §1, §3, §4, §9 item 1 | T5 | `src/Infrastructure/Messaging/MessagingTelemetry.cs`, `src/Infrastructure/Messaging/Consuming/MessageDispatcher.cs`, `tests/Infrastructure.Tests/Messaging/ConsumerTelemetryTests.cs`, `tests/Infrastructure.Tests/Messaging/InMemoryTransportTracingTests.cs`, `docs/articles/observability.md` | high | 90 | `ConsumerTelemetryTests.Span_CarriesTheCorrelationIdOfTheEnvelope`: the stopped `process {queue}` span has `yaf.correlation_id` equal to the envelope's; fails: no such tag. Also the two cases the send span already has: the tag passes the redaction policy, and an envelope without a valid correlation id gives no tag. `StartProcess` sets the tag through `YafActivity` with `YafTaxonomy.Internal`, as `StartSend` does. `InMemoryTransportTracingTests` changes only its call. The row of `process {queue}` in `observability.md` lists the attribute | `dotnet test --project tests/Infrastructure.Tests -c Release` passes; V3; V2; V1 |
| T7 | fix(infrastructure): keep a consumer's log scope until its services are disposed | fix | infrastructure | #2012, item 2; `12` §1, §9 item 1; `06` §4 | T6 | `src/Infrastructure/Messaging/Consuming/ConsumerContext.cs`, `tests/Infrastructure.Tests/Messaging/ConsumerTelemetryTests.cs` | high | 70 | `ConsumerTelemetryTests.RecordWrittenWhileTheScopeDisposes_HoldsTheCorrelationScope`: a scoped service of the test host logs one record from its `DisposeAsync`; the record has the envelope's `yaf.correlation_id` in its scope; fails: no scope. The execution context ends after the DI scope, also when the DI scope throws as it is disposed, as `JobExecution.RunInScopeAsync` does it. No existing test changes | `dotnet test --project tests/Infrastructure.Tests -c Release` passes; `git diff $BASE...HEAD -- tests \| grep -c '^-[^-]'` prints 0; V2; V1 |
| T8 | test(persistence): find why two hosts sealed the audit log | test | persistence | #2022; `07` §4; `05` §7 | — | `tests/Persistence.EfCore.PostgreSql.Tests/Audit/AuditSealerSingletonTests.cs`, `src/Persistence.EfCore.PostgreSql/Workers/AdvisoryDistributedLock.cs`, `src/Infrastructure/Workers/SingletonWorkerHost.cs` | high | 150 | Cause first, with no assertion changed. The test records per host, in one order, each start and end of the sealer's elevation, each start of a host's stop and each 5024. `ThreeHosts_OneSealsInAdvisoryLockMode` runs up to 200 times while another Docker test project runs beside it; the record of each failure goes on the ticket. Then the order found is forced, beginning with cause A: a refused host asks for the lock between the holder's release and its own stop. The forced order must fail the old assertion every time. "Two sealers" says what follows for each cause. A and B change only the test, for both lock modes, and it also asserts that no two runs overlap. `HolderStops_AnotherTakesOverAndSeals` gets the same answer, so that it too counts the elevations of the remaining hosts before they stop, or by the order of events. C changes `src/` in this ticket with the forced order as its test, and the pull request is titled `fix(persistence): …`. If no run fails and no order can be forced, or the fix of C does not fit the ticket, it stops with `needs-human` and the assertion stays | `for i in $(seq 50); do dotnet test --project tests/Persistence.EfCore.PostgreSql.Tests -c Release --no-build --filter-query "/*/*/AuditSealerSingletonTests/*" \|\| exit 1; done` exits 0; for A and B `git diff --exit-code $BASE...HEAD -- src` exits 0; V2; V1 |
| T9 | test(architecture): hold both contracts projects to YAF.Core | test | architecture | `06` §2; `15` §4; #2024 | — | `tests/Architecture.Tests/SampleArchitectureTests.cs` | high | 20 | `Contracts_ReferenceOnlyYafCore` and `Contracts_UseOnlyYafCoreAndSystemAssemblies` become theories over `Conference.Contracts.Catalog` and `Conference.Contracts.Registrations`, with the same assertions. Shown failing by a local break: a reference to `YAF.Domain`, and a use of it, in the second project | `dotnet test --project tests/Architecture.Tests -c Release` passes with two more cases; V2; V1 |
| T10 | fix(sample): refuse a seat without a registration | fix | sample | #1990; `16` §3 | — | `samples/conference/src/Services/Catalog/Domain/Sessions/Seat.cs`, `samples/conference/tests/Catalog/Domain.Tests/Sessions/SeatTests.cs` | low | 15 | `SeatTests.Create_ForADefaultRegistration_Throws`: `ArgumentException`; fails: a seat is created. `Create` guards the registration's id as it guards the seat's, and its XML doc says so. `Restore` does not change | `dotnet test --project samples/conference/tests/Catalog/Domain.Tests -c Release` passes; V2; V1 |
| T11 | fix(sample): say that only a draft session can be published | fix | sample | #1998, #2001; `03` §2; Q1 | — | `samples/conference/src/Services/Catalog/Domain/Sessions/Session.cs`, `samples/conference/src/Services/Catalog/Domain/Sessions/Session.Errors.cs`, `samples/conference/tests/Catalog/Domain.Tests/Sessions/SessionCancelTests.cs`, `samples/conference/tests/Catalog/Domain.Tests/Sessions/SessionCloseTests.cs`, `samples/conference/tests/Catalog/Application.Tests/errors.approved.txt` | medium | 50 | `SessionCancelTests.Publish_Cancelled_FailsWithNotPublishable`, in place of the test that expects `AlreadyPublished`, and `SessionCloseTests.Publish_Closed_FailsWithNotPublishable`; fail: the code is `catalog.session.already_published`. New error `NotPublishable`, of the same kind as `AlreadyPublished`, "Only a draft session can be published."; a published session keeps `AlreadyPublished`, so no approved line changes. The XML doc of `AlreadyPublished`, "The session is not a draft", says that the session is published. Those of `Publish`, `Cancel` and `NotCancellable` name the closed session too, and that of `Cancel` says what happens to the seats (Q1) | `dotnet test --project samples/conference/tests/Catalog/Domain.Tests -c Release` and `dotnet test --project samples/conference/tests/Catalog/Application.Tests -c Release` pass; `git diff $BASE...HEAD -- samples/conference/tests/Catalog/Application.Tests/errors.approved.txt \| grep -c '^-[^-]'` prints 0; V2; V1 |
| T12 | fix(sample): keep a late reminder out of the quiet hours | fix | sample | #1999; `07` §2; `16` §3 | — | `samples/conference/src/Services/Catalog/Application/Sessions/PublishSession/PublishSessionHandler.cs`, `samples/conference/tests/Catalog/Application.Tests/Sessions/PublishSession/PublishSessionHandlerTests.cs` | low | 60 | `PublishSessionHandlerTests.Publish_LessThanADayBeforeInQuietHours_RemindsWhenTheyEndAsync`: published at 23:00 in Berlin for 14:00 the next day; the job is due at 07:00; fails: it is due the day before, so at once. Also `Publish_LessThanADayBeforeOutsideQuietHours_RemindsNowAsync` and `Publish_StartingBeforeTheQuietHoursEnd_SchedulesNoReminderAsync` (published at 23:00 for 06:00). The handler takes the `TimeProvider` and moves the later of now and a day before the start; a time not before the start schedules nothing (decision log). The region `schedule`, which `jobs.md` includes, keeps its name | `dotnet test --project samples/conference/tests/Catalog/Application.Tests -c Release` and `dotnet test --project samples/conference/tests/Catalog/Api.IntegrationTests -c Release` (Docker) pass; V2; V1 |
| T13 | fix(sample): load a session's children in order with split queries | fix | sample | #1993; `05` §3 | — | `samples/conference/src/Services/Catalog/Infrastructure/Persistence/Repositories/SessionRepository.cs`, `samples/conference/tests/Catalog/Api.IntegrationTests/Persistence/SeatReloadTests.cs`, `samples/conference/tests/Catalog/Api.IntegrationTests/Persistence/SpeakerReloadTests.cs` | low | 70 | `SeatReloadTests.ReservedSeats_AreRestoredInTheOrderOfTheirIdsAsync`: three seats whose rows PostgreSQL returns in another order than their ids, which the test arranges with SQL; fails: they come in the order of the rows. The same for speakers in `SpeakerReloadTests`. `WithChildren` orders both includes by id and uses `AsSplitQuery()`. Ids are version 7, so their order is that of creation to the millisecond; the comment says so. The region `repository`, which an article includes, keeps its name | `dotnet test --project samples/conference/tests/Catalog/Api.IntegrationTests -c Release` (Docker) passes; `grep -c "AsSplitQuery" samples/conference/src/Services/Catalog/Infrastructure/Persistence/Repositories/SessionRepository.cs` prints at least 1; V2; V1 |
| T14 | fix(sample): check that an attendee exists without decrypting it | fix | sample | #1994; `05` §3; ADR-0005 | — | `samples/conference/src/Services/Registrations/Application/Attendees/IAttendeeReadModel.cs`, `samples/conference/src/Services/Registrations/Infrastructure/ReadModels/AttendeeReadModel.cs`, `samples/conference/src/Services/Registrations/Application/Registrations/SubmitRegistration/SubmitRegistrationHandler.cs`, `samples/conference/tests/Registrations/Application.Tests/Attendees/InMemoryAttendeeReadModel.cs`, `samples/conference/tests/Registrations/Application.Tests/Registrations/SubmitRegistration/SubmitRegistrationHandlerTests.cs`, `samples/conference/tests/Registrations/Api.IntegrationTests/Registrations/SubmitRegistrationTests.cs` | low | 80 | `SubmitRegistrationHandlerTests.Handle_ReadsNoAttendeeDataAsync`: the in-memory read model counts its reads of an attendee, and a submit makes none; fails: one. Also in `SubmitRegistrationTests`: an attendee whose protected columns hold text that does not decrypt, set with SQL, can still be registered; fails: the read throws. The port gets `ExistsAsync(AttendeeId, CancellationToken)`, an `AnyAsync` under the tenant's filter and policy; an attendee of another tenant stays unknown | `dotnet test --project samples/conference/tests/Registrations/Application.Tests -c Release` and `dotnet test --project samples/conference/tests/Registrations/Api.IntegrationTests -c Release` (Docker) pass; V2; V1 |
| T15 | fix(sample): read the open registrations of a session in pages | fix | sample | #1991; `05` §3; `16` §3 (job fan-out) | — | `samples/conference/src/Services/Registrations/Application/Registrations/IRegistrationRepository.cs`, `samples/conference/src/Services/Registrations/Application/Registrations/CancelForSession/`, `samples/conference/src/Services/Registrations/Infrastructure/Repositories/RegistrationRepository.cs`, `samples/conference/tests/Registrations/Application.Tests/Registrations/InMemoryRegistrationRepository.cs`, `samples/conference/tests/Registrations/Application.Tests/Registrations/CancelForSession/CancelForSessionTests.cs`, `samples/conference/tests/Registrations/Api.IntegrationTests/Persistence/RegistrationRepositoryTests.cs`, `samples/conference/tests/Registrations/Api.IntegrationTests/Isolation/RegistrationsIsolationTests.cs` | low | 150 | `RegistrationRepositoryTests.OpenRegistrations_ArePagedAfterAnIdAsync`: five open ones read two at a time give each once, in the order of their ids; fails: the port takes no page. Also `CancelForSessionTests.FanOut_OverMoreThanOnePage_SchedulesEveryRegistrationOnceAsync`, and the existing list test also stores a rejected one. The list, its query and the fan-out take the last id read, or none, and a limit; the fan-out reads pages until one is not full, all in its one unit of work. The comparison of ids runs in SQL. The region `fan-out`, which an article includes, keeps its name. The comment above `Table_HasThePolicyAsync` names the tables the theory has | `dotnet test --project samples/conference/tests/Registrations/Application.Tests -c Release` and `dotnet test --project samples/conference/tests/Registrations/Api.IntegrationTests -c Release` (Docker) pass; V2; V1 |
| T16 | test(sample): assert who releases a seat | test | sample | #1996; `16` §1.1, §3 | — | `samples/conference/tests/Catalog/Api.IntegrationTests/Sessions/SeatReleaseTests.cs` | low | 35 | `SeatReleaseTests.Release_IsStampedWithTheSystemActorAndTheInitiatorAsync`: the release is stamped with the consumer's system actor and, as initiator, the user who caused it, as `SeatReservationTests` asserts for the reservation. Shown failing by a local break: the release is delivered without an initiator | `dotnet test --project samples/conference/tests/Catalog/Api.IntegrationTests -c Release` (Docker) passes; V2; V1 |
| T17 | test(sample): look for the organiser's id in the log records too | test | sample | #2023; `12` §9 item 1 | — | `samples/conference/tests/Catalog/Api.IntegrationTests/Telemetry/PublishSessionSpanTreeTests.cs` | low | 20 | The test of the span tree also asserts that no log record inside the tree holds the title or the organiser's clear id, in its message, its state or its scopes. Shown failing by a local break: a handler logs the id. If it fails without a break, the ticket stops (risks) | `dotnet test --project samples/conference/tests/Catalog/Api.IntegrationTests -c Release` (Docker) passes; V2; V1 |
| T18 | test(sample): settle registrations as the actor the process sends as | test | sample | #2024, #2007, #2013; `04` §9 | — | `samples/conference/tests/Registrations/Api.IntegrationTests/Registrations/SettleRegistrationTests.cs`, `samples/conference/tests/Registrations/Api.IntegrationTests/Registrations/RegistrationProcessTests.cs`, `samples/conference/src/Services/Registrations/Application/Registrations.Application.csproj` | low | 15 | `SettleRegistrationTests` uses `Principal.System("job:yaf.process.send")`, the actor a process manager's command runs as, and its assertions name it. Shown failing first with the old name still expected. Two comments are corrected: that of `ProcessAsync` no longer names the version, and that in the project file explains both `InternalsVisibleTo` | `dotnet test --project samples/conference/tests/Registrations/Api.IntegrationTests -c Release` (Docker) passes; V2; V1 |
| T19 | test(sample): prove that Registrations refuses no message of a cancelled session | test | sample | #2025; `06` §4; `16` §3 | — | `samples/conference/tests/Messaging.IntegrationTests/SessionCancellationAcrossServicesTests.cs` | low | 20 | The test that asserts an empty `yaf_inbox_dead` asserts instead that the host of Registrations counted nothing in the metric of dead-lettered messages, through its `Metrics`: no transport of this test writes that table. That metric counts what the runtime refuses, a malformed message or one a handler calls poison; a message the transport gives up after its retries is not in it, and the comment claims no more than that: "refused", not "no dead letter". Shown failing by a local break on both transports: a second consumer of the cancellation's V2 that refuses it as poison, so that the first still cancels the registration and only this assertion fails | `CONFERENCE_TEST_TRANSPORT=RabbitMq dotnet test --project samples/conference/tests/Messaging.IntegrationTests -c Release` and the same with `InMemory` (Docker) pass; V2; V1 |
| T20 | docs(specs): record what M8's sample flow settled | docs | specs | Owner's decisions of 2026-12-18 and 2026-12-19; #1995; Q1 | — | `docs/spec/spec/07-jobs-and-scheduling.md`, `docs/spec/spec/16-reference-sample.md` | high | 20 | Check first: `grep -c "0035-m8-second-followups" docs/spec/spec/07-jobs-and-scheduling.md docs/spec/spec/16-reference-sample.md` prints 0 for each. Notes in the form of the amendments beside them. `07` §4: an audited host without the execution context services of `AddYafApplication` fails its start through the start check `audit-sealer-lock`. `16` §3: the consumer that reserves a seat is `ReserveSeatOnRequest`, and a cancelled session keeps the seats it holds (Q1) | The same `grep` prints at least 1 for each; V1 |
| T21 | docs(persistence): correct two XML docs on locks and jobs | docs | persistence | #1992; #2014 | — | `src/Persistence.EfCore.PostgreSql/YafPostgresServiceCollectionExtensions.cs`, `src/Persistence.EfCore/Jobs/YafJobsPersistenceExtensions.cs` | low | 15 | Check first: `grep -c "registers no lock" src/Persistence.EfCore.PostgreSql/YafPostgresServiceCollectionExtensions.cs` prints 1. `AddYafPostgres`: an audited context that implements `ILeasesDbContext` gets the lease lock without the direct connection string; any other host with a singleton worker calls `AddYafLeaseLock`. `UseJobs`: the docs say when the message names one context and when both, as the code does | The same `grep` prints 0; `dotnet run --project tools/Compliance -c Release -- check` exits 0; V2; V1 |
| T22 | docs: correct the sealer's heartbeat, gauges and lock in the persistence article | docs | docs | #2003; `07` §4; `05` §7 | — | `docs/articles/persistence.md` | low | 15 | Check first: `grep -c "a pass that blocks its thread does" docs/articles/persistence.md` and `grep -c "which needs .AddYafLeaseLock.\. A lock" docs/articles/persistence.md` print 1. Afterwards: the heartbeat stalls when the run blocks its thread before it first yields, or goes on after its lock was lost; on an instance that has neither sealed nor answered a readiness check the gauges are absent; the row of `ConnectionStrings:<name>-direct` says that an audited context with `ILeasesDbContext` needs no `AddYafLeaseLock` | Both `grep`s print 0; V3; V1 |
| T23 | docs: correct the articles on jobs and cron jobs | docs | docs | #2006, #2014, #1999; `07` §1, §3 | T12 | `docs/articles/jobs.md`, `docs/articles/cron-jobs.md` | low | 25 | Check first: `grep -c "Each failure names its key" docs/articles/cron-jobs.md` prints 1. `cron-jobs.md`: where Catalog's context, migration and registration are; a refused name is reported by the job's name, not by a key. `jobs.md`: the completion commits with the handler's changes for a job with a tenant; one without is completed after its commit, so its handler may have committed and run again; `yaf.jobs.lag` is by queue only; the reminder of a session published less than a day before its start | The same `grep` prints 0; V3; V1 |
| T24 | docs: correct three statements on messages, processes and YAF4003 | docs | docs | #1986, #2015, #1998 | — | `docs/articles/messaging.md`, `docs/articles/process-managers.md`, `docs/articles/analyzers.md` | low | 12 | Check first: `grep -c "A typed id is written as a string" docs/articles/messaging.md` prints 1. `messaging.md`: a contract's id is a `Guid`, written as a string. `process-managers.md`: a domain event is not handled again as a message is: its command fails and rolls back. `analyzers.md`: the example's catalogue also declares `cancel` | The same `grep` prints 0; V3; V1 |
| T25 | docs(sample): bring the sample's README and languages up to date | docs | sample | #2020; Q1; `16` §4 | T11, T12 | `samples/conference/README.md`, `samples/conference/docs/catalog/ubiquitous-language.md`, `samples/conference/docs/registrations/ubiquitous-language.md` | low | 20 | Check first: `grep -c "CreateSession and GetSession" samples/conference/README.md` prints 1. README: what Catalog's `Application/` holds; "Read more" also links `messaging.md`, `jobs.md`, `cron-jobs.md` and `process-managers.md`; the row on the aggregate's version also names where the version is raised. Languages: "Cancelled" and "Cancellation" say what happens to the seats (Q1); "Reminder" says when a session gets one late or none | The same `grep` prints 0; every linked file exists; V1 |

## Closing summary

#2024, #2012 and #2022 can close once this plan's tickets exist: every item has a ticket or is dropped with its reason in "Where each item goes". #2011 stays open for its ADR.
