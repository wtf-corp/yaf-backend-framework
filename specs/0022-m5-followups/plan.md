# 0022 — Follow-ups of M5 maintenance: plan

**Spec** `specs/0000-framework/` (here `docs/spec/`): `11` §2–3 (classification, `IRedactingFormatter`), `12` §2 rule 3 (names, not values: no path or query in a log record), ADR-0018, ADR-0029. Source: issue #1125, the follow-ups of plan `specs/0021-m5-maintenance/plan.md` (epic #1096), with the pull requests it cites (#1113, #1116, #1117, #1118, #1124); and the owner's request of 2026-12-07 (decision log). No `spec.md`: this is work of the initial build, so the plan cites the specification (`specs/AGENTS.md` rule 2) · **Status** Draft

## Approach

On 2026-12-07 the owner asked to triage #1125 and to address before M6 what makes sense to address (decision log, first row). Every item of #1125 was checked against `main` at 8b66408 and given one of three verdicts: now, drop, or elsewhere (not this repository's code). The 10 items give 5 "now", 4 "drop" and 1 "elsewhere" ("Where each item goes"). The "now" items become three tickets:

1. **T1, HTTP: YAF's rule for hosting's and routing's records always wins** (#1125 item 1). Tier low: `src/Http/Logging/` is no sensitive path.
2. **T2, HTTP: YAF's rule reads a provider's rules under both its names** (#1125 item 2). Tier low.
3. **T3, Infrastructure: the redacting formatter erases a scalar whose text fails, and runs no getter past its budget** (#1125 items 3, 4 and 5). Tier high: `src/Infrastructure/Redaction/` is a sensitive path.

**T1: why YAF's rule loses today, and the rule that cannot.** `HostingLogFilters` adds, for each provider named in a rule and for no provider, one rule per category, written as the category itself (`Microsoft.AspNetCore.Hosting.Diagnostics`, 40 characters). `LoggerRuleSelector` keeps the rule with the longest category among those that match, and the last one of equal length (research §1). An app rule `Microsoft.AspNetCore.Hosting.Diagnostics*` (41 characters) matches the category too and wins, so hosting's `Information` records, which hold the path and query, are written again. The fix the orchestrator proposed, writing YAF's rule as the category followed by `*`, is not enough: the selector does not check that the text before the `*` and the text after it do not overlap, so `Microsoft.AspNetCore.Hosting.Diagnostics*s` (42 characters) matches the category and beats a rule of 41. The longest rule that can match a category `C` is `C*C`, a prefix of `C`, the `*` and a suffix of `C`, both whole (research §1). T1 writes YAF's rule as `C*C`. No app rule can be longer, and a tie goes to the last rule, which is YAF's: `HostingLogFilters` is a post-configure step and adds its rules after the app's. Neither category has a proper prefix that is also a suffix, so `C*C` matches no other real category (research §1). The same holds for the routing matcher's category. The level and filter of YAF's rule do not change: they still come from `Select`, run on the app's rules alone and with the exact category, so the rule the app would have chosen is still the one whose level and filter carry over. Nothing else changes: YAF's rule was meant to win already; T1 makes it win against every rule.

**T2: one provider, two names.** `LoggerRuleSelector` matches a rule's provider by the provider's full type name or by its alias (`[ProviderAlias]`), so one provider can be named in the rules both ways (research §2). `HostingLogFilters` sees only the names. It computes one rule for the alias from the rules written with the alias, and one for the full name from those written with the full name, and adds both; both match the provider and are as long as each other, so the one added last applies, with only half of the app's rules behind it. With `AddFilter("Fake", "Microsoft.AspNetCore", LogLevel.None)` before `AddFilter<FakeLoggerProvider>(null, LogLevel.Trace)`, the selector without YAF would turn hosting off for the fake provider, and with YAF hosting's warnings come back. Nothing below YAF's level comes back (each of YAF's rules keeps YAF's level as its floor), so no path or query reaches a log; what is lost is what the app turned off, which plan 0021's T10 (#1077) promised to keep. T2 gives `HostingLogFilters` the registered logger providers (`IEnumerable<ILoggerProvider>`). For each provider it chooses the app's rule as the selector does, with the provider's full name and its alias, and adds YAF's rule under the full name. A name in the rules that belongs to no registered provider (one added later through `ILoggerFactory.AddProvider`) is handled as today, and so is the rule without a provider. The registered providers exist before the filter options are first read, because both logger factories take them as their first parameter (research §3).

**T3: the formatter's last gaps.** Plan 0021 decided that YAF's formatter is total over its input (its decision log, 2026-12-06). Three points of #1125 remain:

- Item 3: `RedactingFormatter.Text` calls `ITypedId.Value`, `IFormattable.ToString` and `ToString()` without a guard. The generated typed ids do not throw (`src/Analyzers/TypedIds/TypedIdSource.cs`), but `ITypedId` can be implemented by hand (`tests/Core.Tests/Ids/SampleId.cs` does), and `Uri`, a scalar here, is not sealed. A value whose text fails is written as an erased value, as a getter that throws is. The redactor's own failure stays out of this: plan 0021's T6 and T7 guard the callers against it.
- Item 4: the branches where `GetEnumerator` throws and where the enumerator's `Dispose` throws have no test. Both tests pass at once; their failure is shown by a local break.
- Item 5: once the budget is spent, `WriteMembers` still calls each remaining getter and drops the result, because `Write` checks the budget only after the value is read. T3 checks the budget before the getter. The output does not change; a getter that is costly or has side effects no longer runs past the budget.

These three change one method each in one file, with the tests in one test file; split, they would be three pull requests of about 40 lines in the same files, each waiting for the owner. They are one ticket.

**What is not planned** ("Where each item goes", verdicts drop and elsewhere):

- Item 6: the test's `RecordingLoggerProvider` duplicates one in `ExceptionBoundaryTests.cs`. Moving it changes no behaviour and touches two passing test files (`AGENTS.md`, "Surgical changes").
- Item 7: the size estimates of plan 0021 ran about 1.5 times low for code with tests. Nothing to build; this plan's estimates allow for it (decision log).
- Item 8: the factory app's GraphQL rate limit. Not this plan: it is the factory kit's (`docs/spec/factory/`, code-owned) and the owner's to raise as a factory issue if they want it changed.
- Item 9: `factory/guards` flagged a skill that quotes `<NoWarn>` and `#pragma warning disable`; the owner merged #1116. Letting the guard skip quoted examples would loosen a guard (hard rule 1), and the label is the owner's decision by plan 0021's Q2. No change.
- Item 10: a rebase run without the token helper. `AGENTS.md` already says that a commit goes through the helper, and a rebase or an amend commits. It is the orchestrator's briefing, not a repository change.

**No guard is weakened.** No test is skipped, no assertion loosened, no analyzer suppressed. T1 and T2 make YAF's logging rule win where it lost and read the app's rules as the selector reads them; T3 erases where the formatter threw, and calls fewer getters.

Files read to decide:

- Instructions and skills: `AGENTS.md` (path map, "Running the factory locally", "Token economy"), `docs/spec/agents/AGENTS.root.md`, `docs/spec/factory/.claude/agents/planner.md`, the skills `yaf-writing-plans` (with its template) and `yaf-commits-and-pull-requests`.
- Plans and issues: `specs/0021-m5-maintenance/plan.md` and `research.md` (all); #1125.
- Code at 8b66408: `src/Http/Logging/HostingLogFilters.cs`, `src/Http/Logging/YafHttpLoggingExtensions.cs`, `src/Http/YafHttpExtensions.cs` (the registration of `HostingLogFilters`), `src/Http/Http.csproj`; `tests/Http.Tests/Logging/HostingLogTests.cs`; `src/Infrastructure/Redaction/RedactingFormatter.cs`, `tests/Infrastructure.Tests/Redaction/RedactingFormatterTests.cs`; `src/Core/Ids/ITypedId.cs`, `src/Analyzers/TypedIds/TypedIdSource.cs`, `tests/Core.Tests/Ids/SampleId.cs`; `docs/articles/` (no article describes either rule or limit).
- Factory kit: `policy.json` (sensitive paths), `plan-check.mjs`.

### Where each item goes

The items of #1125, in its order. Ticket keys of plan 0021 are named as such.

| # | Item of #1125 | Verdict | Ticket or reason |
|---|---|---|---|
| 1 | #1117 (plan 0021's T10): an app rule longer than YAF's exact category wins, and hosting's records with the path and query come back | now | T1. YAF's rule becomes `C*C`; the proposed `C*` is beaten by `C*s` (research §1) |
| 2 | An app that names one provider by its alias and its full name is not handled | now | T2. Confirmed: the YAF rule added last wins with half of the app's rules behind it; YAF's floor holds, the app's own settings do not (research §2) |
| 3 | `RedactingFormatter` does not catch a failure while turning a scalar into text | now | T3 |
| 4 | No test for `GetEnumerator` or the enumerator's `Dispose` throwing | now | T3, tests that pass at once, shown by a local break |
| 5 | Past the budget, `WriteMembers` still calls every getter | now | T3 |
| 6 | The test's `RecordingLoggerProvider` duplicates another | drop | No behaviour changes ("What is not planned") |
| 7 | Plan 0021's estimates ran about 1.5 times low | drop | A note for planners; applied here (decision log) |
| 8 | The factory app runs out of GraphQL; it cannot re-run a workflow | elsewhere | The factory kit's; the owner's to raise as a factory issue |
| 9 | `factory/guards` flagged quoted examples in a skill (#1116) | drop | Merged by the owner; skipping quoted text would loosen a guard |
| 10 | A rebase without the token helper left the user as committer (#1124) | drop | Orchestrator procedure; `AGENTS.md` already covers it |

### Alternatives rejected

| Alternative | Why not |
|---|---|
| T1 with YAF's rule as `C*` (the orchestrator's proposal) | `C*s` and any other `C*<suffix of C>` is longer and wins (research §1) |
| T1 with a filter on YAF's rule that drops records below YAF's level | A filter applies only when its rule wins, and the rule loses to the longer one |
| T1 computing, per host, a YAF pattern just longer than the longest app rule that matches | More code for the same result as the constant `C*C`, and wrong again if a rule is added by a later post-configure step |
| T1 by removing or rewriting the app's rules that match the category | Those rules apply to other categories too; YAF would change the app's settings beyond the two categories |
| T2 by guessing an alias from a full name (`…ConsoleLoggerProvider` → `Console`) | Aliases are declared, not derived; a guess is wrong for any provider that does not follow the pattern |
| T2 by finding the provider type from its full name in the loaded assemblies | Reflection over every assembly, by name, for what the container already holds |
| T2 dropped as an accepted limit | It is the guarantee of plan 0021's T10 (#1077), the fix is small, and the owner asked to address what makes sense before M6 |
| T1 and T2 as one ticket | Two concerns: T1 closes a leak of personal data, T2 keeps an app's own settings; T1 should not wait on T2's new dependency on the providers |
| T3 catching the redactor's failure too | The callers guard it (plan 0021's T6, T7); in the formatter it would hide a redactor that is misconfigured behind erased values |
| T3 as three tickets | About 40 lines each in the same two files, each waiting for the owner; one concern, the formatter running value code it cannot survive or does not need |

## Affected packages

| Layer | Package / area | Change |
|---|---|---|
| Core | none | none |
| Domain | none | none |
| Application | none | none |
| Infrastructure | `YAF.Infrastructure` | The redacting formatter: a scalar whose text fails, the budget checked before a getter (T3) |
| Persistence | none | none |
| Http | `YAF.Http` | `HostingLogFilters`: the pattern of YAF's rule (T1); the providers' two names (T2) |
| Adapters | none | none |
| Testing (`Testing`, `Testing.Integration`) | none | none |
| Analyzers | none | none |
| Sample | none | none |
| Templates | none | none |
| Docs | none | none (no article describes the rule or the formatter's limits; the class comments do) |
| Tests (not a layer) | `tests/` | `Http.Tests` (T1, T2), `Infrastructure.Tests` (T3) |

## Public API, schema and error-code delta

None. `HostingLogFilters` and `RedactingFormatter` are internal; `HostingLogFilters` gains a constructor parameter, filled by the container.

- **Changed**, with no line in an approved file:
  - YAF's rules for hosting's and routing's categories are written `C*C`, and win against every app rule (T1).
  - They choose the app's rule with the provider's full name and alias, and are added under the full name for every registered provider (T2).
  - The redacting formatter writes an erased value for a scalar whose text fails, and calls no getter once its budget is spent (T3).

No error code, contract, configuration key, telemetry name, migration or dependency changes.

Breaking: no. Nothing is released: `origin` has no tag on 2026-12-07.
New dependency: no.

```factory:delta
{ "publicApi": [], "schema": [], "errorCodes": [], "contracts": [], "configuration": [], "telemetry": [], "dependencies": [], "editorconfig": [] }
```

## Schema and migration plan

None.

## Test strategy

There are no requirements `R…`. The targets are the sections cited above and the items of #1125.

| What must be true | Section / item | Ticket | Level | Test project / check |
|---|---|---|---|---|
| No app rule lets hosting's `Information` records or the routing matcher's `Debug` records back in | `12` §2 rule 3; #1125 item 1 | T1 | integration (in-process host) | `Http.Tests` |
| An app's rules for one provider apply under either of its names | #1077; #1125 item 2 | T2 | integration (in-process host) | `Http.Tests` |
| A scalar whose text fails is erased, and the rest is written | `11` §3; #1125 item 3 | T3 | unit | `Infrastructure.Tests` |
| A failing `GetEnumerator` or `Dispose` keeps the formatter going | `11` §3; #1125 item 4 | T3 | unit | `Infrastructure.Tests` |
| No getter runs past the budget | `11` §3; #1125 item 5 | T3 | unit | `Infrastructure.Tests` |

**Tests of code that already works** (T3's two tests of item 4, T2's test of a rule under the alias alone): a test written for behaviour that already exists passes at once. Its failure is shown by a local break, reverted before the commit, and the pull request names the break and the failure it gave (plans 0008, 0012, 0016, 0019 and 0021).

## Risks and rollback

| Risk | Likelihood | Mitigation | Rollback |
|---|---|---|---|
| T1's `C*C` matches a category other than the two | Very low | Only a category that starts and ends with the whole name, at least twice its length (research §1); the class comment says so | Revert T1 |
| A later post-configure step of the app adds a rule as long as `C*C` after YAF's | Very low | That is the app overriding YAF on purpose, in code; it is so today with any rule | — |
| T2's dependency on the providers forms a cycle with a provider that reads the filter options | Low | Both factories build the providers first (research §3); a cycle fails at startup, never silently; V2 starts every host of the solution | Revert T2 |
| T2 misses a provider added through `ILoggerFactory.AddProvider` | Certain, by design | Such a provider is handled by its names in the rules, as today; the class comment says so | — |
| T3 erases a scalar an app expected in clear | Low | Only where producing its text throws; before, the whole call threw | Revert T3 |

## Verification commands

Git Bash, repository root, on the ticket's branch; `BASE` is `origin/main`.

V1, every ticket: `git diff --name-only $BASE...HEAD` lists only the ticket's touches; `node docs/spec/factory/.github/factory/size.mjs $BASE HEAD` stays near the estimate and within 400.

V2, every ticket, expected 0 warnings, 0 errors, all tests passing (Docker running for the categories Docker and E2E):

    dotnet restore YAF.slnx && dotnet build YAF.slnx -c Release --no-restore && dotnet test --solution YAF.slnx -c Release --no-build

The whole plan, on `main` after the last ticket: `node docs/spec/factory/.github/factory/exit-check.mjs specs/0022-m5-followups/plan.md --post` runs the block below, checks that every ticket is closed and that the `ci.yml` run of the commit passed, and posts the result on the epic.

```factory:exit
{
  "criteria": [
    {"text":"The full solution passes with and without Docker","checks":["X2","X3"]},
    {"text":"No app rule, under either name of a provider, lets hosting's or routing's records back in (#1125 items 1 and 2; T1, T2)","checks":["E1"]},
    {"text":"The redacting formatter erases a scalar whose text fails and calls no getter past its budget (#1125 items 3 to 5; T3)","checks":["E2"]},
    {"text":"The plan still passes the plan gate's checks","checks":["PC"]}
  ],
  "checks": [
    {"id":"X2","title":"restore, build and all tests, with Docker","run":"dotnet restore YAF.slnx && dotnet build YAF.slnx -c Release --no-restore && dotnet test --solution YAF.slnx -c Release --no-build","expect":0},
    {"id":"X3","title":"all tests without Docker","run":"dotnet test --solution YAF.slnx -c Release --no-build --filter-not-trait \"Category=Docker\"","expect":0},
    {"id":"E1","title":"the hosting log tests","run":"dotnet test --solution YAF.slnx -c Release --no-build --filter-query \"/*/*/HostingLogTests/*\"","expect":0},
    {"id":"E2","title":"the formatter's tests","run":"dotnet test --solution YAF.slnx -c Release --no-build --filter-query \"/*/*/RedactingFormatterTests/*\"","expect":0},
    {"id":"PC","title":"plan-check of this plan","run":"node docs/spec/factory/.github/factory/plan-check.mjs specs/0022-m5-followups/plan.md --base HEAD","expect":0}
  ]
}
```

## Owner's decisions

None open. The plan is flagged for the owner by T3 (tier high) and the `factory:exit` block.

## Research

[research.md](./research.md) records:

- §1: how `LoggerRuleSelector` matches a category with a `*` and breaks ties, in `Microsoft.Extensions.Logging` 11.0.0 and in `ExtendedLoggerFactory`'s copy (T1).
- §2: how a provider's alias is found and matched (T2).
- §3: when the registered providers exist relative to the filter options (T2).

Everything else relied on is in this repository: the code listed under "Approach".

## Decision log

| Date | Decision | Reason | By |
|---|---|---|---|
| 2026-12-07 | **Owner's request:** "triage 1125, if it makes sense to address them before moving to m6, let's do so, otherwise m6" | Given to the orchestrator in the owner's own message of 2026-12-07 and relayed to the planner | Human owner, 2026-12-07 |
| 2026-12-07 | Folder `0022-m5-followups`, branch `docs/1125-m5-followups` | Next free number; the branch name is the orchestrator's brief | Planner |
| 2026-12-07 | Scope: every item of #1125, each triaged against 8b66408 ("Where each item goes"); 5 now, 4 drop, 1 elsewhere. None is left for M6 | Each "now" item is small and closes a gap in a guarantee plan 0021 made; the rest change no behaviour of the framework | Planner |
| 2026-12-07 | T1 writes YAF's rule as `C*C`, not `C*` as the orchestrator proposed | The selector lets prefix and suffix overlap, so `C*<suffix>` beats `C*`; `C*C` is the longest rule that can match (research §1) | Planner |
| 2026-12-07 | Item 2 is a defect and gets its own ticket, T2, after T1 | Confirmed with the fake provider's alias `Fake` (research §2). Split from T1 because T1 closes a leak and T2 adds a dependency on the providers | Planner |
| 2026-12-07 | Items 3, 4 and 5 are one ticket, T3 | One file and its tests, one concern; three tier-high pull requests would each wait for the owner | Planner |
| 2026-12-07 | Estimates are about 1.5 times what the bare change counts, tests included | #1125 item 7: plan 0021's estimates for code with tests ran about 1.5 times low | Planner |
| 2026-12-07 | The keys T6, T7 and T10, wherever the text says "plan 0021's", are plan 0021's | `plan-check.mjs` may note them as keys this plan does not have; the text says whose they are | Planner |

## Deviations from the specification

None.

## Tickets

T1 and T3 can start at once. T2 follows T1 (same files). No two tickets that may run at once share a file. T3 waits for the owner's approving review; T1 and T2 merge on green checks and the review. No ticket changes `.github/workflows/`.

| Key | Title | Type | Area | Requirements | Depends on | Touches | Tier | Size | Failing test first | Verify |
|---|---|---|---|---|---|---|---|---|---|---|
| T1 | fix(http): make YAF's rule for hosting's log records win against every app rule | fix | http | `12` §2 rule 3; #1068; #1125 item 1; research §1 | — | `src/Http/Logging/HostingLogFilters.cs`, `tests/Http.Tests/Logging/HostingLogTests.cs` | low | 80 | `HostingLogTests.AppRuleLongerThanTheHostingCategory_KeepsInformationOff` (`AddFilter<FakeLoggerProvider>("Microsoft.AspNetCore.Hosting.Diagnostics*", LogLevel.Trace)`; hosting's logger enabled at `Information` and `Warning`) — fails: `Information` is enabled. Also `AppRuleOfTheLongestMatchingLength_KeepsInformationOff` (the category, `*`, the category: the tie YAF's rule wins by being last), `AppRuleLongerThanTheRoutingCategory_KeepsDebugOff` (`"Microsoft.AspNetCore.Routing.Matching.DfaMatcher*r"`, `Debug` off, `Information` on) and `AppRuleLongerThanTheCategory_PathAndQueryAreInNoLogRecord` (`"Microsoft.AspNetCore.Hosting.Diagnostics*s"` at `Trace`, a request with the e-mail in path and query, `LogAssert.ContainsNo`). The helper `HostingEnabled` takes the category. YAF's rule is added as `$"{category}*{category}"`; `Select` still runs on the app's rules with the exact category. The class comment says why the rule has that form. The existing tests pass unchanged | `dotnet test --project tests/Http.Tests -c Release` → passes; V2; V1 |
| T2 | fix(http): read an app's log rules for a provider under its alias and its full name | fix | http | #1077; #1125 item 2; research §2, §3 | T1 | `src/Http/Logging/HostingLogFilters.cs`, `tests/Http.Tests/Logging/HostingLogTests.cs` | low | 110 | `HostingLogTests.AppRulesNamingTheProviderByAliasAndFullName_KeepHostingOff` (`AddFilter("Fake", "Microsoft.AspNetCore", LogLevel.None)`, then `AddFilter<FakeLoggerProvider>(null, LogLevel.Trace)`; hosting's logger at `Warning`) — fails: `Warning` is enabled. Also `AppFilterFunctionUnderTheAlias_StillApplies` (the same with a filter function that returns false; fails too) and `AppRuleUnderTheAliasOnly_StillApplies` (passes at once; shown by a local break that ignores the alias, reverted). `HostingLogFilters` takes `IEnumerable<ILoggerProvider>`; for each provider it chooses the app's rule with the provider's full type name or its `[ProviderAlias]` (read as `ProviderAliasUtilities` reads it, research §2) and adds YAF's rule under the full name; names that belong to no registered provider, and the rule without a provider, are handled as before. The class comment names the limit: a provider added through `ILoggerFactory.AddProvider` is seen by its names in the rules only. `LogBufferingTests` (the extended logger factory) pass unchanged | `dotnet test --project tests/Http.Tests -c Release` → passes; V2 (every host of the solution starts); V1 |
| T3 | fix(infrastructure): erase a scalar whose text fails and call no getter past the formatter's budget | fix | infrastructure | `11` §3 (`IRedactingFormatter`); `12` §2 rule 3; plan 0021's T3 (#1113); #1125 items 3, 4, 5 | — | `src/Infrastructure/Redaction/RedactingFormatter.cs`, `tests/Infrastructure.Tests/Redaction/RedactingFormatterTests.cs` | high | 120 | `RedactingFormatterTests.Format_TypedIdWhoseValueThrows_IsErased` (a hand-written `ITypedId` whose `Value` throws, next to a `[PublicData]` member) — fails: the exception leaves `Format`. Also `Format_UriWhoseTextThrows_IsErased` (a `[PublicData]` member of a `Uri` subclass whose `ToString` throws; fails too), `Format_BeyondTheBudget_CallsNoFurtherGetter` (a getter that counts its calls, after a member that spends the budget; fails: it is called), and `Format_GetEnumeratorThatThrows_WritesAnEmptyArray` and `Format_EnumeratorDisposeThatThrows_KeepsTheElements` (pass at once; shown by a local break that removes each `try`, reverted). The member or element after a failing one is still written; no text of an exception is written. Every call of `Text` is guarded and a failure writes an erased value; the redactor's failure is not caught here. `WriteMembers` writes an erased value without calling the getter once the budget is spent. `OutOfMemoryException` is not caught. The class comment says both | `dotnet test --project tests/Infrastructure.Tests -c Release` → passes; V2; V1 |

## Closing summary

| Issue | Items and tickets | Close after this plan? |
|---|---|---|
| #1125 | 1 → T1; 2 → T2; 3, 4, 5 → T3. Dropped: 6, 7, 9, 10. Elsewhere: 8 (the factory kit, the owner's) | **Yes**, once T1–T3 have merged. Item 8 is the owner's to raise in the factory if they want it |
