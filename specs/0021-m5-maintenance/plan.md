# 0021 — Maintenance of M5: plan

**Spec** `specs/0000-framework/` (here `docs/spec/`): `04` §2–3 (the markers, the pipeline), `05` §4 item 2 (the row-level security switch, as amended by plan 0020 Q5), `09` §8 (the `data` of security events), §9 (unsafe options), `11` §2–3 (classification, `IRedactingFormatter`), `12` §2 rules 3, 8 and 9 (names not values, buffering, HTTP logging), `15` §3 (approvals), `17` §5 and `18` §2 (row M14), ADR-0018, ADR-0021, ADR-0029. Source: issue #1096, the follow-ups of plan `specs/0020-configuration-observability/plan.md` (M5, epic #964), with the pull requests and issues it cites (#982, #985, #1063, #1064, #1069, #1070, #1072, #1073, #1077, #1081, #1083, #1085, #1086, #1088–#1094), and the exit check of plan 0020 on #964, passed at 0b84454; and the owner's request of 2026-12-06 (decision log). No `spec.md`: this is work of the initial build, so the plan cites the specification (`specs/AGENTS.md` rule 2) · **Status** Draft

## Approach

On 2026-12-06 the owner asked to address the follow-ups of #1096 (decision log, first row). Every item of #1096 was checked against `main` at 0b84454 and given one of four verdicts: already fixed, drop, later (a milestone, or an owner decision) and now. The 24 items give 12 "now", 3 "later", 6 "drop" and 3 "already fixed" ("Where each item goes"). The "now" items become 13 tickets in five groups:

1. **Skills (T1, T2).** Both are tier high.
   - T1 gives the path `docs/compliance/` of the unsafe-options page in the Verify list of `yaf-configuration`.
   - T2: by the owner's answer to Q2, `yaf-implementing-tickets` says that a test that must hold a text a guard pattern matches writes it plainly, and the owner decides on `guard-change` (#1064).
2. **Infrastructure: the redacting formatter (T3, T4).** Both are tier high, `src/Infrastructure/Redaction/` being a sensitive path.
   - T3 keeps the formatter finite and free of exceptions from the value it writes: a reference already on the path being written, a getter that throws, an enumerator that throws or never ends, and a graph larger than a budget (plan 0020's T23, #1063).
   - T4 gives a dictionary's keys and values the dictionary's classification, so that a `[PublicData]` dictionary is written in clear and a personal one hashed, not erased (#1063).
3. **Application (T5–T9).**
   - T5: a stream query marked `[LogPayload]` is logged, as a command or query is (#982).
   - T6: a formatter that throws no longer fails a request whose `Debug` records are on; the payload record is skipped (#1072).
   - T7: a formatter that throws no longer stops a security event; the event is recorded without its data (#985).
   - T8 tests that in Development, with a switch on and no recorder, the host starts with the warning alone (#1073).
   - T9 tests the upper bound of `[Timeout]` (#1070).
4. **HTTP (T10, T11).**
   - T10: YAF's rules for hosting's and routing's records keep what an app turned off through a wildcard rule or a filter function (#1077, research §3).
   - T11: by the owner's answer to Q1, the buffered `Debug` records of a request are also written when it ends with a server error that no exception caused (#1086).
5. **Tests (T12, T13).**
   - T12 proves that a missing tenant table still fails the migrator with the row-level security switch on (#1083).
   - T13 moves the configuration keys' approved file of `tests/Compliance.Tests` onto `YAF.Testing`'s `Approvals` (#1091).

**The formatter's failures (T3, T6, T7).** Three items of #1096 are one family: what happens when `IRedactingFormatter.Format` meets a value it cannot write. T3 makes YAF's formatter total over its input: every failure that comes from the value is written as an erased value, so it does not throw and does not hang. T6 and T7 still guard the two callers, because `IRedactingFormatter` is a public interface that an app may implement itself, and a redactor may throw too. In both callers the failure removes the formatted text and nothing else: the request runs as if it were unmarked, and the security event is recorded as in a host without a formatter. Neither writes the exception, whose message may hold the value (`12` §2 rule 3). No log event is added, so no telemetry name changes.

**T3's limits.** A reference that is already on the path being written is written as an erased value, which ends a cycle at its first repetition. A collection is written up to 1 000 elements, and a whole value up to 10 000 written values; past the budget each value is erased and no collection is enumerated further. `MaxDepth` stays 16. The limits are constants, not options: no app has asked for a payload of that size in a log record, and an option would be a speculative one.

**T4's rule.** A collection's classification already applies to its elements (the formatter's comment, `11` §2). The element of a dictionary is a `KeyValuePair<TKey, TValue>`, which the formatter writes as an object, and an object passes only a tightening classification to its members. So the `Key` and `Value` of a `[PublicData]` dictionary lose the `Public` and are erased. T4 treats `KeyValuePair<,>` as the element it is: its key and value take the collection's classification as their own. A personal dictionary was hashed already, through the tightening; its output does not change.

**What is not planned** ("Where each item goes", verdicts later and drop):

- #1081, the names of the health checks: two contexts with the same simple name make `HealthCheckService` refuse the host at startup, naming the duplicate (research §2). Nothing collides silently; the simple name stays, as the article documents it.
- #1081, a caller's cancellation reported as unhealthy: the check gets only the linked token and cannot tell the caller from its timeout; letting the service report the timeout would add a description and an exception to the entry, which `docs/articles/persistence.md` rules out. The report goes only to the caller that cancelled (research §2).
- #1086, the debug rule and a reload: `Telemetry:LogBuffering` is fixed at startup by design (the generated reference says so). That `AddYafHttpLogging` and not `AddYafHttp` registers the buffer is also by design: the buffer replaces the logger factory (`YafHttpLoggingExtensions.AddLogBuffering`, its comment).
- #1069: the test app calls `AddYafPostgres`, which calls `AddYafDbContext` and so `AddYafInfrastructure`. The real redaction policy reaches its HTTP host, and both `TestAppLogLeaks` (plan 0020's T44) and `CatalogLogLeaks` (T48 there) run on it. The decision log of plan 0020 is right as written.
- #1085 and #1089: the startup validators run before any hosted service (plan 0020, research §4), and neither suite's host has a connection string, so `AddYafPostgres` fails its options validation before anything connects. `AcknowledgedUnsafeOptionsFailNothingNamingThem` fails when the start fails without an `OptionsValidationException`, so check E8 of plan 0020 passing at 0b84454 confirms the failure kind on the catalog API. A start without failure would be a correct pass: the checks ran and none named a key.
- #1093, the untyped fenced block of a configuration key: docs rule 2 covers code; a `Key = value` line is not code. Other articles have such blocks too.
- #1094: `ReferenceHost.cs` outside the touches was agreed during the run; nothing is left to change.
- Later, with M14 ("DocFX site with all articles", `18` §2): the `toc.yml` and `docfx.json` that #1092 and #1093 miss, the check of their `<xref:>` links, the `#region` markers that would let plan 0020's T52–T54 include code, and the CI step for `yaf-compliance check` (plan 0020, deviation 2).

**Owner decisions.** Two points needed the owner's answer: Q1 and Q2 under "Owner's decisions". The owner answered both on 2026-12-06, each as recommended (decision log). T11 is planned by the owner's answer to Q1 and T2 by the owner's answer to Q2. The plan is flagged: it has tier-high tickets and a `factory:exit` block.

**No guard is weakened.** No test is skipped, no assertion loosened, no analyzer suppressed. T3 and T4 change what the formatter writes only where it threw, hung or erased a value classified `Public` or `Internal`; every value with a redacting classification stays redacted. T10 makes YAF's logging rules stricter for the app's own settings. T2 makes guard findings visible instead of avoided.

Files read to decide:

- Instructions and skills: `AGENTS.md` (path map, "Running the factory locally", "Token economy"), `docs/spec/agents/AGENTS.root.md`, `docs/spec/agents/AGENTS.nested.md` (`specs/`, `docs/`), `docs/spec/factory/.claude/agents/planner.md`, the skills `yaf-writing-plans` (with its template), `yaf-commits-and-pull-requests`, `yaf-implementing-tickets` (rule 7, "What counts as weakening a guard"), `yaf-configuration` (Verify).
- Plans and issues: `specs/0012-m2-maintenance/plan.md`, `specs/0016-m3-maintenance/plan.md`, `specs/0019-m4-maintenance/plan.md` (all, as precedent), `specs/0020-configuration-observability/plan.md` (Approach, "What the tickets contain", decision log, deviations, rows T16, T18, T19, T21, T23, T30, T31, T37, T44, T45, T48, T50–T55, T57, T59); #1096; the review comments of #1064; the exit check of plan 0020 on #964 (0b84454).
- Specification: `04` §2–3, `09` §8–9, `11` §2–3, `12` §2, `18` §2.
- Code at 0b84454: `src/Infrastructure/Redaction/RedactingFormatter.cs`, `tests/Infrastructure.Tests/Redaction/RedactingFormatterTests.cs`; `src/Application/Pipeline/` (`TelemetryMiddleware.cs`, `TelemetryMiddleware{TRequest,TResult}.cs`, `TimeoutAttribute.cs`), `src/Application/Registration/StreamQueryRequest{TQuery}.cs`, `Dispatcher.cs`, `src/Application/Security/SecurityEventWriter.cs`, `src/Infrastructure/Security/SecurityEventRecorder.cs`, `src/Application/Configuration/UnsafeOptionsStartupCheck.cs`, `src/Application/Telemetry/TelemetryCatalog.cs`; `tests/Application.Tests/Pipeline/` (`TelemetryFixtures.cs`, `TelemetryMiddlewareTests.cs`, `LogPayloadTests.cs`, `TimeoutMiddlewareTests.cs`), `tests/Application.Tests/Configuration/UnsafeOptionsTests.cs`, `tests/Application.Tests/Security/SecurityEventDataTests.cs`, `tests/Application.Tests/Telemetry/telemetry.approved.txt`; `src/Http/Logging/` (all), `src/Http/YafHttpExtensions.cs`, `src/Http/YafExceptionHandler.cs`, `src/Http/ProblemDetails/ProblemDetailsMapper.cs`, `tests/Http.Tests/Logging/` (`HostingLogTests.cs`, `LogBufferingTests.cs`); `src/Persistence.EfCore/Health/` (both checks), `src/Persistence.EfCore/YafDbContextServiceCollectionExtensions.cs`, `src/Persistence.EfCore.PostgreSql/YafPostgresServiceCollectionExtensions.cs`, `Tenancy/IsolationCheck.cs`, `Tenancy/RoleGrants.cs`, `tests/Persistence.EfCore.PostgreSql.Tests/Migrator/` (`IsolationCheckTests.cs`, `RowLevelSecuritySwitchTests.cs`, `RoleGrantTests.cs`); `src/Testing.Integration/Security/StartupGuards{TEntryPoint,TDbContext}.cs`, `tests/Testing.Integration.Tests/Security/TestAppStartupGuards.cs`, `samples/conference/tests/Catalog/Api.IntegrationTests/Security/CatalogStartupGuards.cs`, `tests/Fixtures/IntegrationTestApp/Program.cs`; `src/Testing/Approvals.cs`, `tests/Compliance.Tests/` (all); `tests/Architecture.Tests/ExperimentalDiagnosticsTests.cs`; `docs/articles/` (`configuration.md`, `observability.md`, `persistence.md`, `application-pipeline.md`), `docs/reference/configuration-reference.md`.
- Factory kit: `policy.json`, `plan-check.mjs`.

### Where each item goes

The items of #1096, in its order. "Fixed" means fixed on 0b84454. Ticket keys of plan 0020 are named as such.

| # | Item of #1096 | Verdict | Ticket or reason |
|---|---|---|---|
| 1 | #1063 (plan 0020's T23): no tracking of visited references, a throwing getter or an endless collection; a `[PublicData]` dictionary erased | now | T3 (cycles, getters, collections, budget), T4 (dictionaries) |
| 2 | #1069: is the policy proved on HTTP hosts by T48 of plan 0020 alone? | drop | Answered: the test app calls `AddYafPostgres`, hence `AddYafInfrastructure`; both suites carry it ("What is not planned") |
| 3 | #1070: no test of `[Timeout]`'s upper bound | now | T9 |
| 4 | #1064: the test splits guarded texts; the reviewer prefers plain texts and `guard-change` | now, Q2 | T2. The file stays as merged; the owner applied `guard-change` to #1064 |
| 5 | #982: `[LogPayload]` is read only on `TRequest`, so a stream query is not logged | now | T5 |
| 6 | #1072: the payload is formatted before the `try`; a throwing getter fails the request | now | T6, with T3 |
| 7 | #985: a throwing formatter reaches the caller of `SecurityEventRecorder.Record` | now | T7, with T3 |
| 8 | Flaky `TelemetryMiddlewareTests.Invoke_Exception_SetsErrorStatusAndRethrows` | fixed | #1088; 20 of 20 loaded runs passed (research §1); check E1 repeats it |
| 9 | #1073: no test for Development without a recorder | now | T8 |
| 10 | #1077: `HostingLogFilters` ignores the app's wildcard and filter rules | now | T10 (research §3) |
| 11 | #1081: health check names by simple name; a caller's cancellation reported as unhealthy | drop | A duplicate name fails at startup; the cancellation reaches only the caller that cancelled (research §2) |
| 12 | #1083: no test that a missing tenant table fails with the switch on | now | T12 |
| 13 | Flaky `TelemetryMiddlewareTests.RequestSpan_WithoutContext_CarriesNeither` | fixed | #1088, as item 8 |
| 14 | #1086: the buffer flushes only on an unhandled exception; registered by `AddYafHttpLogging`; no reload | now, Q1 | T11 for the flush. The registration and the fixed rule are by design ("What is not planned") |
| 15 | #1085: `Production_Acknowledged` passes when the host starts | drop | Answered ("What is not planned") |
| 16 | #1089: does `AddYafPostgres` fail as an options validation on the catalog's Production host? | drop | Answered: the suite fails otherwise, and E8 of plan 0020 passed at 0b84454 |
| 17 | #1090: nobody traced the grant on `__ef_migrations_history` | fixed | `RoleGrants.cs` grants DML on the schema's tables (line 32) and revokes `INSERT`, `UPDATE`, `DELETE` on the history (line 36); `RoleGrantTests.RuntimeRole_MayOnlyReadTheMigrationHistory` proves it (plan 0019, T7) |
| 18 | #1092, #1093: no `toc.yml` or `docfx.json`; links and includes unchecked | later | M14, "DocFX site with all articles" (`18` §2) |
| 19 | #1093: an untyped fenced block of configuration keys | drop | Docs rule 2 covers code, and a configuration line is not code |
| 20 | Plan 0020's T52–T54 describe code in prose for want of `#region` markers | later | M14, with the docs build that checks the includes |
| 21 | The `yaf-configuration` Verify line names `unsafe-options.md` without its path | now | T1 |
| 22 | #1094: `ReferenceHost.cs` changed outside the touches | drop | Agreed during the run; nothing to change |
| 23 | #1091: `Compliance.Tests` does not use `YAF.Testing` approvals | now | T13 |
| 24 | No CI step runs `yaf-compliance check` | later | M14, with `docs.yml` and the release job (plan 0020, deviation 2); the drift tests run in `build-test` meanwhile |

### Alternatives rejected

| Alternative | Why not |
|---|---|
| T6 and T7 alone, letting YAF's formatter throw | The formatter is also the startup dump's (plan 0020's T24), and an endless collection would hang, not throw. The fault is in the formatter; the callers' guards are for formatters that are not YAF's |
| T3 by depth only (a lower `MaxDepth`) | A back-pointing graph of fan-out N grows as N to the power of the depth; any useful depth still lets it explode. Path tracking ends a cycle at once, and the budget bounds what is left |
| T3's limits as options | No app has asked for them; a speculative option (`AGENTS.md`, "Simplicity first") and two more configuration keys |
| T3 tracking every reference written, not only those on the current path | Two members that hold the same object, which is no cycle, would see the second erased |
| T6 writing the `Payload` record with an empty payload, or a new event naming the failure | The first records something that was not formatted; the second adds a telemetry name for a `Debug` diagnostic. The request's own records and span still say what happened |
| T6 moving the formatting inside the `try` and letting the exception fail the request | Turning `Debug` on would then change whether a request succeeds |
| T7 dropping the event when its data cannot be formatted | A security event matters more than its data; without a formatter the writer already drops the data and keeps the event (plan 0020's T21) |
| T10 by removing YAF's rules when the app has a wildcard rule | The records with the path and query would come back for any app with a wildcard (`12` §2 rule 3) |
| Renaming the health checks to the context's full name (#1081) | The duplicate already fails at startup; the full name makes every probe's output longer for a case no app has |
| A plan update of plan 0020 for #1069 | Its decision log is right: the test app also gets `AddYafInfrastructure` |
| T4 inside T3 | Two concerns, the second a change of what is written for `Public` data. Split, each review sees one |

## Affected packages

| Layer | Package / area | Change |
|---|---|---|
| Core | none | none |
| Domain | none | none |
| Application | `YAF.Application` | The payload of a stream query (T5); a failing formatter in the telemetry step (T6) and the security event writer (T7) |
| Infrastructure | `YAF.Infrastructure` | The redacting formatter: cycles, failures, limits (T3); dictionaries (T4) |
| Persistence | none | none (T12 changes a test only) |
| Http | `YAF.Http` | Hosting's log rules (T10); the flush of buffered records on a server error (T11, Q1) |
| Adapters | none | none |
| Testing (`Testing`, `Testing.Integration`) | none | none (T13 uses `YAF.Testing` from a test project) |
| Analyzers | none | none |
| Sample | none | none |
| Templates | none | none (M13) |
| Docs | `docs/articles/observability.md`; `docs/reference/configuration-reference.md` (generated); `docs/spec/` | The buffering paragraph (T11); skills `yaf-configuration` (T1), `yaf-implementing-tickets` (T2, Q2) |
| Tests (not a layer) | `tests/` | T8, T9, T12, T13, and each ticket's tests |

## Public API, schema and error-code delta

None. Every type the tickets change is internal (`RedactingFormatter`, `HostingLogFilters`, the middleware T11 adds) or keeps its public signature (`TelemetryMiddleware<TRequest, TResult>`, `SecurityEventWriter`'s callers, `LogBufferingOptions`). T11 changes the XML docs of `LogBufferingOptions.Enabled`, so the generated configuration reference changes its description; `configuration.approved.txt` holds no description and does not change.

- **Changed**, with no line in an approved file:
  - The redacting formatter writes an erased value for a repeated reference on the path, a getter that throws, and anything past its budget; it stops a collection at 1 000 elements or where its enumerator throws (T3).
  - It writes a dictionary's keys and values with the dictionary's classification (T4).
  - A stream query marked `[LogPayload]` is logged as event 1004 `Payload` (T5).
  - A formatter that throws skips the `Payload` record (T6) and the event's data (T7).
  - YAF's rules for hosting's and routing's records take the level and the filter of the app's rule that would apply (T10).
  - With `Telemetry:LogBuffering:Enabled`, a request that ends with a status of 500 or above writes its buffered records (T11, Q1 (a)).

No error code, contract, configuration key, telemetry name, migration or dependency changes.

Breaking: no. Nothing is released: `origin` has no tag on 2026-12-06.
New dependency: no.

```factory:delta
{ "publicApi": [], "schema": [], "errorCodes": [], "contracts": [], "configuration": [], "telemetry": [], "dependencies": [], "editorconfig": [] }
```

## Schema and migration plan

None.

## Test strategy

There are no requirements `R…`. The targets are the sections cited above and the items of #1096.

| What must be true | Section / item | Ticket | Level | Test project / check |
|---|---|---|---|---|
| The configuration skill names the page's path | #1096 item 21 | T1 | documentation check | T1's verify; V4 |
| Implementers write guarded test texts plainly (Q2) | #1064; ADR-0029 | T2 | documentation check | T2's verify; V4 |
| The formatter ends on cycles, throwing getters and endless or throwing collections, within a budget | `11` §3; #1063 | T3 | unit | `Infrastructure.Tests` |
| A dictionary's keys and values take its classification | `11` §2; #1063 | T4 | unit | `Infrastructure.Tests` |
| A stream query marked `[LogPayload]` is logged through the formatter | `04` §2; #982 | T5 | unit (dispatcher) | `Application.Tests` |
| A throwing formatter neither fails a request nor stops a security event, and its exception is not logged | `12` §2 rule 3; `09` §8; #1072, #985 | T6, T7 | unit | `Application.Tests` |
| Development without a recorder starts with the warning alone | `09` §9; #1073 | T8 | unit (host) | `Application.Tests` |
| `[Timeout]` refuses more than 4 294 967 seconds and accepts that many | `04` §3 row 3; #1070 | T9 | unit | `Application.Tests` |
| An app's wildcard or filter rule still turns hosting's records off | `12` §2 rule 3; #1077 | T10 | integration (in-process host) | `Http.Tests` |
| A request that ends with a 5xx writes its buffered records; a 4xx drops them | `12` §2 rule 8; #1086; Q1 | T11 | integration (in-process host) | `Http.Tests` |
| A missing tenant table fails the migrator with the switch on | `05` §4 item 2; #1083 | T12 | integration (PostgreSQL) | `Persistence.EfCore.PostgreSql.Tests` |
| The configuration keys are compared through `Approvals` | `15` §3; ADR-0018; #1091 | T13 | unit | `Compliance.Tests` |
| The two telemetry tests no longer flake | #1096 items 8, 13 | none (fixed by #1088) | unit, under load | E1 |

**Tests of code that already works** (T8, T9, T12): a test written for behaviour that already exists passes at once. Its failure is shown by a local break, reverted before the commit, and the pull request names the break and the failure it gave (plans 0008, 0012, 0016 and 0019).

## Risks and rollback

| Risk | Likelihood | Mitigation | Rollback |
|---|---|---|---|
| T3's budget cuts a payload that an app wants to see whole | Low | 10 000 values is far beyond a request; the cut is erased values, never a leak; the class comment states the limits | Revert T3 |
| T3 erases a shared object that is no cycle | Low | Only references on the current path count; `Format_SameObjectTwice_IsWrittenTwice` pins it | Revert T3 |
| T4 writes data in clear that was erased before | Certain, by design | Only keys and values of a dictionary classified `Public` or `Internal` (no redactor); the test pins that a personal dictionary is still hashed | Revert T4 |
| T6 or T7 hides a bug in an app's formatter | Low | The request's own records and span, and the event's record, stay; the formatter's own tests are where its bugs show | Revert T6 or T7 |
| T10 changes which hosting records an app sees | Low | It only keeps what the app turned off; YAF's levels stay the floor | Revert T10 |
| T11 writes buffered `Debug` records for every 5xx, also for `Unavailable` results under load | Medium | Off by default; only when `Telemetry:LogBuffering:Enabled`; the records are those the request wrote | Revert T11 |
| T2 makes more pull requests wait for `guard-change` | Low | Only tests that name a guarded text; one such pull request in M5 (#1064) | Revert T2 |
| Six tier-high tickets wait for the owner (T1–T5, T7) | Certain | All are small (at most 150 lines); the others run meanwhile | — |

## Verification commands

Git Bash, repository root, on the ticket's branch; `BASE` is `origin/main`.

V1, every ticket: `git diff --name-only $BASE...HEAD` lists only the ticket's touches; `node docs/spec/factory/.github/factory/size.mjs $BASE HEAD` stays at the estimate or below and within 400; `node .github/scripts/sync-references.mjs --check` and `node .github/scripts/validate-instructions.mjs` exit 0.

V2, every code and test ticket, expected 0 warnings, 0 errors, all tests passing (Docker running for the categories Docker and E2E):

    dotnet restore YAF.slnx && dotnet build YAF.slnx -c Release --no-restore && dotnet test --solution YAF.slnx -c Release --no-build

V3, T11: `dotnet run --project tools/Compliance -c Release -- check` exits 0 after the generated reference is regenerated with `-- generate`.

V4, every ticket that changes a skill (T1, T2): `node .github/scripts/sync-references.mjs` changes nothing after the commit.

The whole plan, on `main` after the last ticket: `node docs/spec/factory/.github/factory/exit-check.mjs specs/0021-m5-maintenance/plan.md --post` runs the block below, checks that every ticket is closed and that the `ci.yml` run of the commit passed, and posts the result on the epic.

```factory:exit
{
  "criteria": [
    {"text":"The full solution passes with and without Docker","checks":["X2","X3"]},
    {"text":"The telemetry tests pass under load (#1096 items 8 and 13; #1088)","checks":["E1"]},
    {"text":"The redacting formatter ends on cycles, failures and endless collections, and keeps a dictionary's classification (#1063; T3, T4)","checks":["E2"]},
    {"text":"A failing formatter fails no request and stops no security event; a marked stream query is logged (#982, #1072, #985; T5, T6, T7)","checks":["E3"]},
    {"text":"The configuration skill names the page's path, and the implementing skill says how a guarded test text is written (T1, T2)","checks":["E4"]},
    {"text":"The plan still passes the plan gate's checks","checks":["PC"]}
  ],
  "checks": [
    {"id":"X2","title":"restore, build and all tests, with Docker","run":"dotnet restore YAF.slnx && dotnet build YAF.slnx -c Release --no-restore && dotnet test --solution YAF.slnx -c Release --no-build","expect":0},
    {"id":"X3","title":"all tests without Docker","run":"dotnet test --solution YAF.slnx -c Release --no-build --filter-not-trait \"Category=Docker\"","expect":0},
    {"id":"E1","title":"Application.Tests, five runs at once, four rounds","run":"d=$(mktemp -d)\nfor r in 1 2 3 4; do for i in 1 2 3 4 5; do dotnet test --project tests/Application.Tests -c Release --no-build > \"$d/run$r-$i.log\" 2>&1 & done; wait; done\ntest \"$(grep -l 'failed: 0' \"$d\"/run*.log | wc -l)\" = 20; r=$?\nrm -rf \"$d\"; exit $r","expect":0},
    {"id":"E2","title":"the formatter's tests","run":"dotnet test --solution YAF.slnx -c Release --no-build --filter-query \"/*/*/RedactingFormatterTests/*\"","expect":0},
    {"id":"E3","title":"the payload and security event tests","run":"dotnet test --solution YAF.slnx -c Release --no-build --filter-query \"/*/*/LogPayloadTests/*\" && dotnet test --solution YAF.slnx -c Release --no-build --filter-query \"/*/*/SecurityEventDataTests/*\"","expect":0},
    {"id":"E4","title":"the corrected skills","run":"grep -q 'docs/compliance/unsafe-options.md' docs/spec/agents/skills/yaf-configuration/SKILL.md && grep -q 'guard-change' docs/spec/agents/skills/yaf-implementing-tickets/SKILL.md && grep -qi 'plainly' docs/spec/agents/skills/yaf-implementing-tickets/SKILL.md","expect":0},
    {"id":"PC","title":"plan-check of this plan","run":"node docs/spec/factory/.github/factory/plan-check.mjs specs/0021-m5-maintenance/plan.md --base HEAD","expect":0}
  ]
}
```

## Owner's decisions

Open on 2026-12-06; answered on 2026-12-06, both with their recommendation, option (a): "Q1 and Q2: go with recommendations" (the owner's message, decision log). T11 follows the answer to Q1 and T2 the answer to Q2.

| # | Question | Options | Recommendation | Tickets |
|---|---|---|---|---|
| Q1 | **When does a request "fail" for the log buffer?** `12` §2 rule 8 says buffered `Debug` records are "flushed when the request fails". Plan 0020's T37 flushes them only when the exception handler handles an unhandled exception. A `Failure` or `Unavailable` result answered with 500 or 503, and a malformed request (400), drop them (#1086) | (a) Also flush when the response's status is 500 or above, whatever caused it; a 4xx drops them. (b) Keep it as built: only an unhandled exception; the docs say so already. (c) Flush on any status of 400 or above | (a): a 5xx is the server failing, which is what the records are kept for, and `12` §4 marks `Failure` and `Unavailable` as errors of the span. A 4xx is the caller's mistake and is logged at `Debug` (`12` §2 rule 5); flushing it would write the records of every validation failure and defeat the buffer | T11 (with (b) it is dropped; with (c) its threshold changes) |
| Q2 | **A test that must contain a text a guard matches** (#1064). The test of ADR-0039 builds `<NoWarn>` and `#pragma warning disable` at run time so that `factory/guards` does not flag it; one fixture line was left plain, the gate fired anyway and the owner applied `guard-change`. The reviewer prefers plain texts and the owner's label, so that a fixture written to dodge a guard is visible | (a) Write such texts plainly; the pull request says why the finding is test text, and the owner decides on `guard-change`. `yaf-implementing-tickets` says so (T2). The merged file stays as it is. (b) Leave it to each implementer; no rule. (c) As (a), and also rewrite the merged test plainly (tier high, another `guard-change`) | (a): building a guarded text at run time to pass the gate is close to weakening a guard (hard rule 1), and the owner sees the finding either way; rewriting a merged, working test buys nothing | T2 (with (b) it is dropped; with (c) a ticket is added) |

## Research

[research.md](./research.md) records:

- §1: the two flaky telemetry tests, the fix of #1088 and the load run on 0b84454.
- §2: how `HealthCheckService` handles duplicate names and a check's timeout and cancellation (#1081).
- §3: how a logging filter rule is chosen, with wildcards and filters (T10).

Everything else relied on is in this repository: the code listed under "Approach".

## Decision log

| Date | Decision | Reason | By |
|---|---|---|---|
| 2026-12-06 | **Owner's request:** "Ok, let's address the followups" (of #1096) | Given to the orchestrator in the owner's own message of 2026-12-06 and relayed to the planner | Human owner, 2026-12-06 |
| 2026-12-06 | Folder `0021-m5-maintenance`, branch `docs/1096-m5-maintenance` | Next free number; the branch name is the orchestrator's brief | Planner |
| 2026-12-06 | Scope: every item of #1096, each triaged against 0b84454 ("Where each item goes"); 12 now, 3 later, 6 drop, 3 already fixed | The owner's request | Planner |
| 2026-12-06 | The two flaky telemetry tests are fixed by #1088 | 20 of 20 loaded runs passed on 0b84454 (research §1); E1 repeats the run | Planner |
| 2026-12-06 | YAF's formatter becomes total over its input (T3), and the two callers still guard against a formatter that throws (T6, T7) | `IRedactingFormatter` is public; an app's formatter or a redactor may throw. No new log event | Planner |
| 2026-12-06 | T3's limits: path tracking, 1 000 elements per collection, 10 000 values per call, constants | Bounds time and size without an option no app asked for | Planner |
| 2026-12-06 | T5 is declared tier high, above the floor `plan-check.mjs` computes | It makes more payloads reach a log, as plan 0020 declared its T18 high; the owner sees it | Planner |
| 2026-12-06 | #1081's two points are dropped | Duplicate names fail at startup; the check cannot tell a caller's cancellation from its timeout without adding details the article rules out (research §2) | Planner |
| 2026-12-06 | Q1 and Q2 are put to the owner with recommendations; T11 and T2 follow them | How the spec's "fails" is read, and how guard findings in tests are handled, are the owner's | Planner |
| 2026-12-06 | **Q1: (a).** A request also counts as failed for the log buffer when its response's status is 500 or above, whatever caused it; a 4xx drops the buffered records (T11) | "Q1 and Q2: go with recommendations" (the owner's message of 2026-12-06, relayed by the orchestrator) | Owner, 2026-12-06 |
| 2026-12-06 | **Q2: (a).** A test that must contain a text a guard matches writes it plainly; the pull request says the finding is test text and the owner decides on `guard-change`; `yaf-implementing-tickets` says so (T2). The merged test of #1064 stays as it is | The same message | Owner, 2026-12-06 |
| 2026-12-06 | T6, T10 and T11 are at the floor `plan-check.mjs` computes (low); only T5 is raised | T6 removes a record, T10 keeps the app's settings, T11 writes records the request wrote and is off by default; none widens what reaches a log beyond the app's own choice | Planner |
| 2026-12-06 | The keys T16, T18, T19, T21, T23, T24, T30, T31, T37, T44, T45, T48, T50, T52, T54, T55, T57 and T59, wherever the text says "plan 0020's", "of plan 0020" or "there", are plan 0020's: in the Approach, "Where each item goes", the alternatives, the risks and the Tickets table | `plan-check.mjs` notes them as keys this plan does not have; the text says whose they are | Planner |

## Deviations from the specification

None. T11 follows the reading of `12` §2 rule 8 that the owner chose in their answer to Q1.

## Tickets

T1, T3, T5, T7–T10, T12 and T13 can start at once, at most three implementers at a time. T4 follows T3 and T6 follows T5 (same file). T2 and T11 can start at once too: the owner answered Q1 and Q2 on 2026-12-06. No two tickets that may run at once share a file. Each tier-high ticket waits for the owner's approving review; T1 and T2 are code-owned. No ticket changes `.github/workflows/`. T5 is declared above the floor `plan-check.mjs` computes, on purpose (decision log).

| Key | Title | Type | Area | Requirements | Depends on | Touches | Tier | Size | Failing test first | Verify |
|---|---|---|---|---|---|---|---|---|---|---|
| T1 | docs(agents): give the path of the unsafe-options page in the configuration skill | docs | agents | #1096 item 21; plan 0020, deviation 1 | — | `docs/spec/agents/skills/yaf-configuration/SKILL.md` | high | 2 | `grep -c "docs/compliance/unsafe-options.md" docs/spec/agents/skills/yaf-configuration/SKILL.md` prints 0. The Verify line names `docs/reference/configuration-reference.md` and `docs/compliance/unsafe-options.md` | `grep -q "docs/compliance/unsafe-options.md" docs/spec/agents/skills/yaf-configuration/SKILL.md` exits 0; V4; V1 |
| T2 | docs(agents): write a guarded text plainly in a test and leave guard-change to the owner | docs | agents | #1064 F1; by the owner's answer to Q2, (a) (2026-12-06); `yaf-implementing-tickets` rule 7 and "What counts as weakening a guard" | — | `docs/spec/agents/skills/yaf-implementing-tickets/SKILL.md` | high | 6 | `grep -ci "plainly" docs/spec/agents/skills/yaf-implementing-tickets/SKILL.md` prints 0. "What counts as weakening a guard" gains: building a text at run time, or splitting it, so that a guard does not match it; a test that must hold such a text writes it plainly, the pull request says that the finding is test text, and the owner decides on `guard-change` | `f=docs/spec/agents/skills/yaf-implementing-tickets/SKILL.md; grep -qi "plainly" $f && grep -q "guard-change" $f` exits 0; V4; V1 |
| T3 | fix(infrastructure): keep the redacting formatter finite on cycles, failing getters and endless collections | fix | infrastructure | `11` §3 (`IRedactingFormatter`); `12` §2 rule 3; #1063 | — | `src/Infrastructure/Redaction/RedactingFormatter.cs`, `tests/Infrastructure.Tests/Redaction/RedactingFormatterTests.cs` | high | 150 | `RedactingFormatterTests.Format_ObjectThatPointsBack_ErasesTheRepeatedReference` (a parent whose child points back to it) — fails: the formatter writes the parent again at each level until `MaxDepth`. Also `Format_GetterThatThrows_ErasesTheMember`, `Format_EndlessCollection_StopsAtTheLimit` (an `IEnumerable` that never ends: 1 000 elements, then the array closes), `Format_EnumeratorThatThrows_ClosesTheArray`, `Format_BeyondTheBudget_IsErased` (more than 10 000 values), `Format_SameObjectTwice_IsWrittenTwice` (two members holding one object, no cycle). Failures are caught except `OutOfMemoryException`; nothing of an exception is written. The class comment states the limits | `dotnet test --project tests/Infrastructure.Tests -c Release` → passes; V2; V1 |
| T4 | fix(infrastructure): give a dictionary's keys and values its classification | fix | infrastructure | `11` §2 (a collection's classification applies to its elements); #1063 | T3 | `src/Infrastructure/Redaction/RedactingFormatter.cs`, `tests/Infrastructure.Tests/Redaction/RedactingFormatterTests.cs` | high | 50 | `RedactingFormatterTests.Format_PublicDictionary_KeepsKeysAndValues` (a `[PublicData]` `Dictionary<string, string>` member) — fails: both are written as `""`. Also `Format_PersonalDictionary_HashesKeysAndValues`, which passes before and after, and `Format_UnclassifiedDictionary_ErasesKeysAndValues`. A `KeyValuePair<,>` element passes the collection's classification to its `Key` and `Value` as their own | `dotnet test --project tests/Infrastructure.Tests -c Release` → passes; V2; V1 |
| T5 | fix(application): log the payload of a stream query marked LogPayload | fix | application | `04` §2 (`[LogPayload]`), §3 row 1; #982 | — | `src/Application/Pipeline/TelemetryMiddleware.cs`, `src/Application/Pipeline/TelemetryMiddleware{TRequest,TResult}.cs`, `tests/Application.Tests/Pipeline/LogPayloadTests.cs` | high | 70 | `LogPayloadTests.MarkedStreamQuery_IsLoggedThroughTheFormatter` (a stream query marked `[LogPayload]`, run through the dispatcher, a recording formatter) — fails: no record 1004. The marker is read on the query type for `StreamQueryRequest<TQuery>`, as `TelemetryMiddleware.RequestName` reads the name, and the query, not the wrapper, is formatted. Also `UnmarkedStreamQuery_IsNotLogged` | `dotnet test --project tests/Application.Tests -c Release` → passes; V2; V1 |
| T6 | fix(application): skip the payload record when the formatter fails | fix | application | `12` §2 rule 3; #1072 | T5 | `src/Application/Pipeline/TelemetryMiddleware{TRequest,TResult}.cs`, `tests/Application.Tests/Pipeline/LogPayloadTests.cs` | low | 40 | `LogPayloadTests.FormatterThrows_RequestRunsWithoutThePayloadRecord` (a formatter that throws) — fails: the exception reaches the caller. The request's result, its records 1001 and 1002, its span and its duration are as for an unmarked request; no record holds the exception or its message. `OutOfMemoryException` is not caught | `dotnet test --project tests/Application.Tests -c Release` → passes; V2; V1 |
| T7 | fix(application): record a security event without its data when the formatter fails | fix | application | `09` §8 (`data`); `11` §3; #985 | — | `src/Application/Security/SecurityEventWriter.cs`, `tests/Application.Tests/Security/SecurityEventDataTests.cs` | high | 35 | `SecurityEventDataTests.Write_FormatterThrows_RecordsTheEventWithoutData` — fails: the exception reaches the caller of `Write`. The event is written and counted as with no formatter (`Write_NoFormatter_DropsTheData`); no record holds the exception or its message. `OutOfMemoryException` is not caught | `dotnet test --project tests/Application.Tests -c Release` → passes; V2; V1 |
| T8 | test(application): pin that Development without a recorder starts with the warning alone | test | application | `09` §9; plan 0020's T19; #1073 | — | `tests/Application.Tests/Configuration/UnsafeOptionsTests.cs` | low | 25 | `UnsafeOptionsTests.Development_SwitchOnNoRecorder_StartsWithTheWarningOnly` (no `ISecurityEventRecorder` registered) passes at once; its failure is shown by a local break, dropping `&& !development` in `UnsafeOptionsStartupCheck`, reverted | `dotnet test --project tests/Application.Tests -c Release` → passes; `git diff --name-only $BASE...HEAD` lists no file under `src/`; V2; V1 |
| T9 | test(application): cover the upper bound of the Timeout marker | test | application | `04` §3 row 3; plan 0020's T16; #1070 | — | `tests/Application.Tests/Pipeline/TimeoutMiddlewareTests.cs` | low | 15 | `TimeoutMiddlewareTests.Attribute_SecondsAboveTheTimerLimit_Throws` (4 294 968) and `Attribute_TheTimerLimit_IsAccepted` (4 294 967) pass at once; their failure is shown by a local break of `ThrowIfGreaterThan`, reverted | `dotnet test --project tests/Application.Tests -c Release` → passes; `git diff --name-only $BASE...HEAD` lists no file under `src/`; V2; V1 |
| T10 | fix(http): keep the app's wildcard and filter rules for hosting's log records | fix | http | `12` §2 rule 3; #1077; research §3 | — | `src/Http/Logging/HostingLogFilters.cs`, `tests/Http.Tests/Logging/HostingLogTests.cs` | low | 90 | `HostingLogTests.AppWildcardRuleAtNone_KeepsHostingOff` (`Microsoft.AspNetCore.*` at `None`, a request that fails with a hosting warning) — fails: the warning is written. Also `AppFilterFunction_StillApplies` and `AddYafHttp_PathAndQueryOfARequest_AreInNoLogRecord`, unchanged. For each provider and category, the floor is the level of the rule `LoggerRuleSelector` would choose without YAF's rule, with its wildcard matched as the selector matches it, and that rule's filter carries over | `dotnet test --project tests/Http.Tests -c Release` → passes; V2; V1 |
| T11 | fix(http): write a request's buffered debug records when it ends with a server error | fix | http | `12` §2 rule 8; `12` §4; #1086; by the owner's answer to Q1, (a) (2026-12-06) | — | `src/Http/Logging/LogBufferFlushMiddleware.cs`, `src/Http/YafHttpExtensions.cs`, `src/Http/YafExceptionHandler.cs`, `src/Http/Logging/LogBufferingOptions.cs`, `src/Http/Logging/YafHttpLoggingExtensions.cs`, `tests/Http.Tests/Logging/LogBufferingTests.cs`, `docs/articles/observability.md`, `docs/reference/configuration-reference.md` | low | 140 | `LogBufferingTests.Enabled_ServerErrorResult_FlushesItsDebugRecords` (an endpoint that returns a `Failure` result, 500) — fails: the records are dropped. Also `Enabled_UnavailableResult_FlushesThem` (503), `Enabled_ClientError_DropsThem` (400), `Enabled_FailedRequest_FlushesItsDebugRecordsWithTheContextValues` unchanged, and `Enabled_UnhandledException_WritesEachRecordOnce`. `UseYafHttp` installs the flush step when `AddYafHttpLogging` was called; the docs of `Enabled`, the remarks of `AddYafHttpLogging` and the article say "a status of 500 or above"; the reference is regenerated | `dotnet test --project tests/Http.Tests -c Release` → passes; V3; V2; V1 |
| T12 | test(persistence): prove that a missing tenant table fails with the row-level security switch on | test | persistence | `05` §4 item 2 (as amended, plan 0020 Q5); `09` §1 S5; #1083 | — | `tests/Persistence.EfCore.PostgreSql.Tests/Migrator/IsolationCheckTests.cs` | low | 25 | `IsolationCheckTests.SwitchOn_TenantTableMissing_StillFails` (the switch on, a tenant table dropped) passes at once; its failure is shown by a local break, dropping `!missing` in `IsolationCheck`, reverted | `dotnet test --project tests/Persistence.EfCore.PostgreSql.Tests -c Release` (Docker) → passes; `git diff --name-only $BASE...HEAD` lists no file under `src/`; V2; V1 |
| T13 | test(compliance): compare the configuration keys through YAF.Testing approvals | test | testing | `15` §3 (`Approvals`); ADR-0018; #1091 | — | `tests/Compliance.Tests/Compliance.Tests.csproj`, `tests/Compliance.Tests/ConfigurationReferenceTests.cs` | low | 25 | Check first: `grep -c "ApprovedPath" tests/Compliance.Tests/ConfigurationReferenceTests.cs` prints 2. `Keys_MatchApproved` calls `Approvals.Verify(…, "configuration")`; the project references `src/Testing` and sets `DeterministicSourcePaths` to `false`; `configuration.approved.txt` stays byte for byte | `! grep -q "ApprovedPath" tests/Compliance.Tests/ConfigurationReferenceTests.cs && grep -q "Approvals.Verify" tests/Compliance.Tests/ConfigurationReferenceTests.cs && git diff --quiet $BASE -- tests/Compliance.Tests/configuration.approved.txt` exits 0; `dotnet test --project tests/Compliance.Tests -c Release` → passes; V2; V1 |

## Closing summary

| Issue | Items and tickets | Close after this plan? |
|---|---|---|
| #1096 | 1 → T3, T4; 3 → T9; 4 → T2 (Q2); 5 → T5; 6 → T6; 7 → T7; 9 → T8; 10 → T10; 12 → T12; 14 → T11 (Q1); 21 → T1; 23 → T13. Fixed: 8, 13, 17. Dropped: 2, 11, 15, 16, 19, 22 | **No.** Three later points stay, all for M14: items 18, 20 and 24. Close it once the owner has moved them into M14's plan or issues of their own |
