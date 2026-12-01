# 0017 — Cleanup before M4: plan

**Spec** `specs/0000-framework/` (here `docs/spec/`): `01` §2 ("Namespaces follow folders"), `03` §2 and §5 (the analyzer wording), `04` §5 item 1 (startup checks), `05` §1 and §3 (repository), `15` §3 and §4 (test helpers, architecture rules), ADR-0001 and `adr/AGENTS.md` rule 2 (who accepts an ADR), ADR-0029 (factory). Sources: issue #673 and its triage of 2026-12-01, the follow-up list of plan `specs/0016-m3-maintenance/plan.md`; #603 item 10 and the owner's comment there; #469 item 13 and the owner's comment there; #147. No `spec.md`: this is work of the initial build, so the plan cites the specification (`specs/AGENTS.md` rule 2) · **Status** Draft

## Approach

On 2026-12-01 the owner asked for one more small cleanup before M4 (decision log, first row). This plan takes the items that #673's triage put into plan 0017, plus three decisions the owner took that day: accept ADR-0031 (#147), move `ApplicationErrors` into the namespace of its folder (#603 item 10), and record in plan 0015 the authorizations and the rule that #469 item 13 names. Every item was checked again against `origin/main` at d8fa6b7 while this plan was written. None is fixed there, but one is narrower than the triage said: see #648 below. The items become 13 tickets in five groups.

1. **Application (T1, T2).**
   - T1 moves `ApplicationErrors` from `YAF.Application.UnitOfWork` to `YAF.Application.Errors`, the namespace of `src/Application/Errors/` (`01` §2). This changes public API: four lines of `src/Application/PublicAPI.Unshipped.txt` and the `using` of every file that names the type. No error code changes, because every field carries an explicit `[ErrorCode]`. On d8fa6b7 the type is named in `src/Application/` (the class itself, `ExceptionBoundaryMiddleware{TRequest,TResult}.cs`, and the crefs of `ConcurrencyConflictException.cs`, `DependencyUnavailableException.cs` and `IUnitOfWork.cs`), in `src/Persistence.EfCore/UnitOfWork/EfUnitOfWork{TContext}.cs` and `src/Testing/FakeUnitOfWork.cs`, in seven test files and in one sample test. `src/Http` does not name it, although the triage of #603 expected it to. The articles name it only as `ApplicationErrors.DomainEventDepthExceeded`, without a namespace, so they stay as they are. The implementer runs `git grep -n ApplicationErrors` again and adds any file it finds that this list misses, as a deviation on the ticket.
   - T2 makes the startup checks run once (#614). `HandlerStartupCheck` and `ErrorCatalogStartupCheck` check in `StartingAsync` and again in `StartAsync`. The second run exists only because three tests in `RegistrationTests.cs` call `StartAsync` directly. The host of Microsoft.Extensions.Hosting calls `StartingAsync` on every lifecycle service before any `StartAsync` (plan 0016, research §1). So the tests move to `StartingAsync`, and `StartAsync` returns a completed task. The remarks that promise a repeat "for a caller that starts it as a plain `IHostedService`" go.
2. **Persistence and Testing (T3, T4).**
   - T3 (#644): `ListAsync` returns an aggregate the scope removed. The context still tracks that aggregate's data object as `Deleted`, `ListAsync` remembers it again, and a later `FindAsync` returns it. That breaks the `<returns>` of `FindAsync` that plan 0016's T13 wrote. `ListAsync` leaves out every row whose tracked entry is `Deleted`, as `FindAsync` does. The same ticket corrects "not a mapped property" in the two `<exception>` docs of that file and in `docs/articles/persistence.md` (#646). The check is by public property (`SpecificationTranslator`'s remarks, corrected by plan 0016's T15). Plan 0016's T5 took a stale remark into a code ticket on the same file in the same way.
   - T4 (#652): `MementoValueFiller.Readable` cuts the name at its backtick. A nested type of a generic type, such as `Holder<T>.Item`, is generic but has no backtick in its name, so it throws `ArgumentOutOfRangeException` instead of the intended assertion. The fix cuts only when the name has a backtick.
3. **Wording that M4's agents read (T5, T6).**
   - T5 is tier low. It corrects:
     - the `UsePipeline` docs, which leave out the `ArgumentException` for a step registered twice (#638);
     - the summary of `MiddlewareCache`, which claims "no reflection per call" although `ActivatorUtilities.GetServiceOrCreateInstance` still creates every unregistered middleware per call (#648, see below);
     - the `YAF.` prefix exemption in `docs/articles/testing.md` and in the remarks of `YafArchitectureRuleSet` (#651);
     - YAF4001's "not reported" list in `docs/articles/analyzers.md`, which lacks open generic request bases (#654).
   - T6 is tier high and code-owned. It corrects in `03`: the circular sentence of §2 (#656), and "the four diagnostics (`YAF3001`–`YAF3004`)" of §5, now five.
4. **Decision records and agent instructions (T7–T9, T13).**
   - T7 sets ADR-0031 to Accepted and drops "(Proposed)" from its row in `docs/spec/adr/README.md` (#147). That also settles #656's second point: `18` §4 cites ADR-0031 under "Settled elsewhere" while it is still Proposed. `adr/AGENTS.md` rule 2 says that only a human sets Accepted. The owner decided it on 2026-12-01, and the owner's approving review of T7's pull request is the act, as for ADR-0034 in #420.
   - T8 adds exits 2 and 3 to the `restack` and `push-owed` rows of `yaf-orchestrating-work`, as `factory-run.md` defines them (#662).
   - T9 settles #635 without a new allow (alternatives).
   - T13 adds plan 0015's missing decision-log rows (#469 item 13). Like plan 0016's T3, a planner writes it, since it edits a plan.
5. **Factory kit (T10–T12).** All three are tier high.
   - T10 (#668): `api()` tries a transient failure once more, whatever the method. A 5xx after GitHub stored a POST therefore duplicates it, and `create-tickets.mjs` creates the epic and every ticket by POST. The one more try is kept for the idempotent methods (`GET`, `HEAD`, `PUT`, `DELETE`; RFC 9110 §9.2.2), and for the POSTs whose repeat is harmless, which `api()` recognises by their endpoint ("Kit POSTs and the retry" below). Every other POST is tried once. The wait on a rate limit stays for every method, because GitHub refuses such a request before it acts on it.
   - T11 (#665): when every check is green, `nextAction` says "GitHub merges" without looking at whether automatic merge is armed. It reads `auto_merge` from the pull request that the REST list already returns (Research). When the key is there and `null` it gives `human`, with the reason "the checks are green, but automatic merge is not armed", because nothing would merge the pull request on its own. A tier-high pull request that the owner has not approved never reaches that row: an earlier row of `nextAction` gives it `human` with "tier high: waiting for a human maintainer's approval of the head commit", and a flagged plan gets "a flagged plan: waiting for a human maintainer's approval". So a pull request that the workflow disarmed because it waits for approval keeps its own reason. T11 changes only the last row, and its tests pin both earlier reasons for an unarmed pull request.
   - T12 (status race): `status.mjs set` reads the issue first and refuses a closed one, unless the status is `Done`.

**#648, narrower than the triage said.** The words "how the step is made" are not in `MiddlewareCache.cs` on d8fa6b7. They are in plan 0016's Approach (line 48), the text of a finished plan, which #673's triage leaves as it is (#636, #653, #660). What is still wrong in the code is the summary's "no reflection per call". T5 rewords it: the cache holds the closed types, so the dispatcher closes no generic type per call, and a middleware not registered as a service is still created with its services on every call. Caching an `ObjectFactory` is not planned. #648's review notes that `ActivatorUtilities.CreateFactory` chooses constructors differently, which would change behaviour, so it stays a question for later.

**Kit POSTs and the retry (T10).** Each POST the kit sends on d8fa6b7, and whether a repeat after a transient error is harmless:

| Caller | Endpoint | Repeat harmless? | After T10 |
|---|---|---|---|
| `setStatus` (`lib.mjs`; every gate status of `gates.mjs`) | `repos/…/statuses/<sha>` | Yes: the newest status of a context counts, and a second identical one changes nothing | retried |
| `setCheck` (`lib.mjs`; `gates.mjs` lines 60 and 192–193, `post-review.mjs` line 119) | `repos/…/check-runs` | Yes: a second check run of the same name on the commit supersedes the first, and the newest one counts (`inflight.mjs` `newestChecks`, the ruleset) | retried |
| `gates.mjs` line 130, `post-review.mjs` line 116 | `repos/…/issues/<n>/labels` | Yes: adding a label the issue already has changes nothing | retried |
| `post-review.mjs` line 136 | `repos/…/pulls/<n>/requested_reviewers` | Yes: a reviewer already requested stays requested | retried |
| `create-tickets.mjs` lines 97, 111; `digest.mjs` line 40 | `repos/…/issues` | No: a second epic, ticket or digest issue (#668) | tried once |
| `post-review.mjs` line 113; `digest.mjs` line 41 | `repos/…/issues/<n>/comments` | No: a second comment | tried once |
| `create-tickets.mjs` line 86 | `repos/…/labels` (creates a label) | No: the repeat is refused because the label exists, and the caller already catches the error | tried once |
| `create-tickets.mjs` lines 114, 118 | `…/sub_issues`, `…/dependencies/blocked_by` | No: the repeat is refused because the link exists, and the caller already warns and goes on | tried once |

`api()` decides by method and endpoint, not by a flag that each caller passes. No caller changes, and a new caller of a safe endpoint keeps the retry without having to remember a flag. The gates job, which crashed in #151, posts only to the first three endpoints, so every call it makes keeps the retry.

**#635, without a new allow.** A stacked implementer has no reason to rebase. Its base is the dependency's branch at the commit of the `stacked-on` marker. That branch does not move while the stacked ticket is written: `yaf-orchestrating-work` rule 3 holds a fix round on the dependency until the stacked implementer is done. After the dependency merges, the orchestrator rebases the stacked branch onto `main` with `worktree-git.mjs restack`. Rule 13 of `yaf-implementing-tickets` ("rebase … on the branch you are stacked on") is what made the implementer run `git rebase origin/<branch>`. T9 changes rule 13 and the matching line of the skill's checklist: a stacked ticket does not rebase, and an ordinary ticket rebases on `origin/main`, which stays pre-approved. Neither settings file changes.

**Owner decisions.** All three are taken (decision log, 2026-12-01). The plan is flagged: it declares a public API change, and nine tickets are tier high.

**No guard is weakened.** T2 removes a repeated run of the checks, not a check: the host still runs each check once, before any hosted service starts. T10 narrows a retry. T9 adds no permission.

Files read to decide:

- Instructions and skills: `AGENTS.md` (with the path map, "Running the factory locally", "Token economy"), `docs/spec/agents/AGENTS.root.md`, `AGENTS.nested.md` (`adr/`, `specs/`), `docs/spec/factory/.claude/agents/planner.md`, the skills `yaf-writing-plans` (with its template), `yaf-commits-and-pull-requests`, `yaf-implementing-tickets` (rule 13, checklist), `yaf-orchestrating-work` (rows `restack`, `push-owed`, rule 3).
- Plans and issues: `specs/0016-m3-maintenance/plan.md`, `specs/0015-factory-throughput/plan.md` (decision log), `specs/0013-thin-slice/plan.md` (`factory:exit` block); #673 with its triage, #603 (item 10, triage, owner's comment), #469 (item 13, triage, owner's comment), #147, #400, #416, #420, #468 (comments and reviews), #635, #648 and #668.
- Specification and records: `01` §2, `03` §2 and §5, `05` §1 and §3, `18` §4, `docs/spec/adr/0031-results-and-error-catalogue-revised.md`, `docs/spec/adr/README.md`.
- Code at d8fa6b7: `src/Application/Errors/` (all files), `src/Application/PublicAPI.Unshipped.txt`, `src/Application/YafApplicationBuilder.cs`, `src/Application/Registration/HandlerStartupCheck.cs`, `MiddlewareCache.cs`, `Dispatcher.cs`, `src/Persistence.EfCore/AggregateRepository{TAggregate,TId,TData,TMemento}.cs`, `Specifications/SpecificationTranslator.cs`, `src/Testing/Mementos/MementoValueFiller.cs`, `src/Testing/YafArchitectureRuleSet.cs`, `src/Testing/Architecture/ShapeRules.cs`, `src/Analyzers/Handlers/RequestResultAnalyzer.cs`; tests `tests/Application.Tests/Registration/RegistrationTests.cs`, `tests/Application.Tests/Errors/ErrorCatalogStartupTests.cs`, `tests/Persistence.EfCore.PostgreSql.Tests/Paging/PagingTests.cs`, `Repositories/CourseScope.cs`, `tests/Testing.Tests/Mementos/MementoValueFillerTests.cs`; articles `docs/articles/persistence.md`, `testing.md`, `analyzers.md`.
- Factory kit: `policy.json`, `lib.mjs`, `inflight.mjs`, `status.mjs`, `project.mjs`, `worktree-git.mjs`, `create-tickets.mjs`, `delta.mjs`, `plan-forms.mjs`, `plan-tier.mjs`, `plan-check.mjs`, `exit-check.mjs`, `classify.mjs`, `tests/inflight.test.mjs`, `docs/spec/factory/.claude/settings.json`, `.claude/settings.json`, `docs/spec/factory/.claude/commands/factory-run.md`.

### Where each item goes

| Source | Item | Ticket |
|---|---|---|
| #603 | 10: `ApplicationErrors` in namespace `YAF.Application.UnitOfWork` (owner, 2026-12-01) | T1 |
| #673 | #614: startup checks run in `StartingAsync` and `StartAsync` | T2 |
| #673 | #644: `ListAsync` returns an aggregate the scope removed | T3 |
| #673 | #646: "not a mapped property" in the repository and `persistence.md` | T3 |
| #673 | #652: `Readable` and a nested type of a generic type | T4 |
| #673 | #638, #648, #651, #654: code docs and articles | T5 |
| #673 | #656, first point: `03` §2 circular sentence, §5 "four diagnostics" | T6 |
| #673 | #656, second point: `18` §4 cites a Proposed ADR-0031 | T7 |
| #147 | ADR-0031 Proposed → Accepted (owner, 2026-12-01) | T7 |
| #673 | #662: `restack` and `push-owed` rows describe only exit 1 | T8 |
| #673 | #635: the rebase prompt for stacked implementers | T9 |
| #673 | #668: `api()` retries non-idempotent requests | T10 |
| #673 | #665: the in-flight list misreads unarmed automatic merge | T11 |
| #673 | status race: `status.mjs set` on a closed issue | T12 |
| #469 | 13: plan 0015's decision log (owner, 2026-12-01) | T13 |

### Alternatives rejected

| Alternative | Why not |
|---|---|
| T1 with a type forwarder or an `[Obsolete]` copy left in `YAF.Application.UnitOfWork` | Nothing has been released: `origin` has no tag on 2026-12-01, and the lines are in `PublicAPI.Unshipped.txt`. A forwarder would keep the mismatch that #603 item 10 is about |
| T2 with a flag, so that the second call returns at once | That is mutable state in a singleton for a case the host never produces. A `StartAsync` that does nothing is simpler and gives the same result |
| T2 left as it is, with both runs | The checks read every registry twice on every start, and the remarks promise a fallback that no host on .NET 11 needs |
| T3 filtering removed ids in the query, so that the page stays full | Until the unit of work saves, the removed row is still in the store, and offsets count the store's rows. Leaving the row out after the query keeps the offsets and adds no query parameter. The page's limit is a maximum already (`05` §3) |
| T3 without the #646 wording | The two `<exception>` lines belong to `ListAsync` and `AnyAsync`, in the file T3 changes. A ticket of its own would only wait behind T3 |
| T5 split per item | Four small corrections of code docs and articles, about 15 lines, all tier low. Plan 0016's T15 grouped three stale texts in the same way |
| T6 inside T5 | `docs/spec/` is tier high and code-owned. Keeping it apart lets T5 merge on its own |
| T7 inside T6 | An ADR's status and a spec sentence are separate records with separate approvals. T7 also closes #147 |
| T9 by allowing `git rebase origin/*`, Bash and PowerShell | In a Claude Code permission rule `*` also matches `origin/x --exec <command>`, which reopens #469 item 1 that plan 0016's T30 closed |
| T9 as a third form of `worktree-git.mjs` (`rebase <worktree> <branch>`), pre-approved for the implementer | It adds code and a permission for a rebase that the stacking rules make unnecessary: the base does not move while the stacked ticket is written |
| T10 with no retry for any POST | The gates job posts by POST: every gate status (`setStatus`), the not-applicable review check and the merge-group checks (`setCheck`), and the tier label. #151 (comment of 2026-11-24 20:07) is a gates run that crashed on a transient error. A repeat of those POSTs is harmless ("Kit POSTs and the retry"), so they keep the retry |
| T10 with an `idempotent` option that each safe caller passes | Five call sites would have to pass it, and a new caller of a safe endpoint would lose the retry if it forgot to. The endpoint already tells whether a repeat is harmless |
| T10 also retrying `PATCH` | `PATCH` is not idempotent by definition (RFC 9110 §9.2.2). The kit's only `PATCH`, the review summary in `post-review.mjs`, replaces a whole body and does not need the retry |
| T11 with action `wait` and the new reason | The loop would wait forever on a pull request that nothing merges. `human` lists it for the owner |
| T12 also checking again after the write | `project.mjs` writes through `gh project item-edit`, with no condition on the issue's state. A check right before the write closes the window that #637 hit (a retry that finished late). A check after it would need a second write to undo the first |
| T13 written by an implementer | It edits a plan. Plan 0016's T3 and plan 0012 had a planner write such updates |
| Caching an `ObjectFactory` per middleware (#648, suggested fix) | `ActivatorUtilities.CreateFactory` picks constructors differently from `GetServiceOrCreateInstance` (review of #648), so behaviour could change. That needs its own look, not a wording ticket |

## Affected packages

| Layer | Package / area | Change |
|---|---|---|
| Core | none | none |
| Domain | none | none |
| Application | `YAF.Application` | `ApplicationErrors` moves to `YAF.Application.Errors` (T1). The startup checks run once (T2). `UsePipeline` and `MiddlewareCache` docs (T5) |
| Infrastructure | none | none |
| Persistence | `YAF.Persistence.EfCore` | `ListAsync` leaves out removed aggregates, and two doc lines (T3). A `using` in `EfUnitOfWork{TContext}.cs` (T1) |
| Http | none | none: no file in `src/Http*` names `ApplicationErrors` on d8fa6b7 |
| Adapters | none | none |
| Testing (`Testing`, `Testing.Integration`) | `YAF.Testing` | `Readable` (T4). `YafArchitectureRuleSet` remarks (T5). A `using` in `FakeUnitOfWork.cs` (T1) |
| Analyzers | none | none |
| Sample | `samples/conference/tests/Catalog/Application.Tests/` | A `using` in `ErrorCatalogueApprovalTests.cs` (T1) |
| Templates | none | none (M13) |
| Docs | `docs/articles/`; `docs/spec/` | `persistence.md` (T3); `testing.md`, `analyzers.md` (T5). `03` (T6); ADR-0031 and the ADR index (T7); skills `yaf-orchestrating-work` (T8), `yaf-implementing-tickets` (T9) |
| Plans (not a layer) | `specs/0015-factory-throughput/plan.md` | Decision-log rows (T13) |
| Factory (not a layer) | `docs/spec/factory/.github/factory/` | `lib.mjs` (T10), `inflight.mjs` (T11), `status.mjs` (T12) and their tests |

## Public API, schema and error-code delta

- **Added** in `src/Application/PublicAPI.Unshipped.txt` (T1):
  - `YAF.Application.Errors.ApplicationErrors`
  - `static readonly YAF.Application.Errors.ApplicationErrors.ConcurrencyConflict -> YAF.Core.Results.ErrorDescriptor!`
  - `static readonly YAF.Application.Errors.ApplicationErrors.DependencyUnavailable -> YAF.Core.Results.ErrorDescriptor!`
  - `static readonly YAF.Application.Errors.ApplicationErrors.DomainEventDepthExceeded -> YAF.Core.Results.ErrorDescriptor!`
- **Removed** the same four lines with `YAF.Application.UnitOfWork.ApplicationErrors` (T1). `delta.mjs` never covers a removed line, so T1 is tier high whatever this block declares.
- **Changed**, with no line in an approved file:
  - `AggregateRepository<…>.ListAsync` leaves out aggregates removed in the same scope, so a page can hold fewer than its limit (T3).
  - `HandlerStartupCheck` and `ErrorCatalogStartupCheck` check only in `StartingAsync`. Both are internal (T2).

No error code changes: the three fields keep their `[ErrorCode]` codes, and no `errors.approved.txt` names the type. No schema, contract, configuration key, telemetry name or dependency changes.

Breaking: no, by the rule plan 0008 applied: nothing is released (no tag on `origin` on 2026-12-01), and the moved lines are unshipped. T1's title carries no `!`. The owner reads it at the approval of T1, which is tier high.
New dependency: no.

```factory:delta
{ "publicApi": ["YAF.Application.Errors.ApplicationErrors", "static readonly YAF.Application.Errors.ApplicationErrors.ConcurrencyConflict", "static readonly YAF.Application.Errors.ApplicationErrors.DependencyUnavailable", "static readonly YAF.Application.Errors.ApplicationErrors.DomainEventDepthExceeded"], "schema": [], "errorCodes": [], "contracts": [], "configuration": [], "telemetry": [], "dependencies": [], "editorconfig": [] }
```

## Schema and migration plan

None.

## What T13 adds

T13 adds four rows to the decision log of `specs/0015-factory-throughput/plan.md`, after its last row, dated on the day T13 is written. None of the four records was made by the owner's own login in those threads. The factory app relayed the owner's decisions on #400 and #416, and the owner approved #420 and #468 with reviews that have no text. The rows quote the relays as relays, and name the approvals and the owner's confirmation of 2026-12-01:

1. **Round 3 of #420, beyond the cap of 2 fix rounds.** The relay on #400, 2026-11-27 07:30 UTC: "**Round 3:** authorized beyond the cap of 2. Amend the spec lines that ADR-0034 contradicts (17 §2.2, §6 and 18 rule 10) in this pull request." The owner approved #420 at 07:47 UTC on 2026-11-27.
2. **Round 4 of #420.** The same relay: "**Round 4:** authorized. Amend the remaining closed list of plan-flag reasons (17 §2.2 plan-gate row, 18 rule 3), name ADR-0029 §7, require an unchanged `.editorconfig` preamble, and bring 17 §6's `Directory.*.props` in line with CODEOWNERS."
3. **The escalation rule of #468 (T21).** The relay on #416, 2026-11-27 10:45 UTC: "When every pull-request row fails with the error of one worktree row on two passes in a row, that worktree's ticket gets `needs-human`." The rule is a deviation of #468 that plan 0015 did not declare, and the relay asks the owner to confirm it in the approving review. The owner approved #468 at 10:46 UTC on 2026-11-27.
4. **Confirmation.** On 2026-12-01 the owner confirmed all three: "#469: do as you recommend" (owner's message to the orchestrator; recorded on #469 on 2026-12-01 at 14:04 UTC: "the owner confirms the round 3 and round 4 authorizations for #420 and the escalation rule of #468").

The `By` cell of rows 1–3 is "Human owner, 2026-11-27 (confirmed 2026-12-01)", and of row 4 "Human owner, 2026-12-01". Each row cites this plan. Nothing else in plan 0015 changes.

## Test strategy

There are no requirements `R…`. The targets are the sections cited above and the items of the source issues.

| What must be true | Section / item | Ticket | Level | Test project / check |
|---|---|---|---|---|
| `ApplicationErrors` is in the namespace of its folder, with its codes unchanged | `01` §2; #603 10 | T1 | unit | `Application.Tests` (`ApplicationErrorsTests`); the sample's approval test |
| Each startup check runs once, before any hosted service starts | `04` §5 item 1; #614 | T2 | unit, integration (in-process host) | `Application.Tests` (`RegistrationTests`, `ErrorCatalogStartupTests`, `StartupCheckOrderTests`) |
| A page leaves out an aggregate the scope removed, and it is not found again | `05` §1, §3; #644 | T3 | integration (PostgreSQL) | `Persistence.EfCore.PostgreSql.Tests` (`PagingTests`) |
| The repository docs and the article say "public property" | #646 | T3 | documentation check | T3's verify |
| An unfillable member whose type is nested in a generic type gets the intended assertion | `15` §3; #652 | T4 | unit | `Testing.Tests` (`MementoValueFillerTests`) |
| The code docs and articles match the code | #638, #648, #651, #654 | T5 | documentation check | T5's verify; the docs build |
| `03` reads correctly and counts five diagnostics | `03` §2, §5; #656 | T6 | documentation check | T6's verify |
| ADR-0031 is Accepted | #147; #656 | T7 | documentation check | T7's verify |
| The orchestrating skill states all exits of `worktree-git.mjs` | #662 | T8 | documentation check | T8's verify; V4 |
| A stacked implementer runs no rebase that would prompt | #635 | T9 | documentation check | T9's verify; V4 |
| A non-idempotent request is not repeated after a transient error | #668 | T10 | factory unit | `tests/lib.test.mjs` |
| Green checks with unarmed automatic merge are reported as such | #665 | T11 | factory unit | `tests/inflight.test.mjs` |
| `status.mjs set` refuses a closed issue | status race (#637) | T12 | factory unit | `tests/status.test.mjs` |
| Plan 0015 records the owner's authorizations | #469 13 | T13 | documentation check | T13's verify; `plan-check.mjs` on plan 0015 |

**Tests of code that already works:** none planned. Every failing test named in the Tickets table fails on d8fa6b7 for the reason given there.

## Risks and rollback

| Risk | Likelihood | Mitigation | Rollback |
|---|---|---|---|
| T1 misses a file that names `ApplicationErrors`, and the build breaks | Low | The build fails at once (V2); the implementer greps again and records any extra file as a deviation | Revert T1 |
| T1 runs at the same time as a ticket that adds a `using YAF.Application.UnitOfWork` for the type | Low | No other ticket of this plan names the type; T2's files do not | Rebase |
| T2: a host that calls `StartAsync` without `StartingAsync` would skip the checks | Low | The host in Microsoft.Extensions.Hosting 10.0 and 11.0 calls `StartingAsync` on every `IHostedLifecycleService` first (plan 0016, research §1); `StartupCheckOrderTests` runs the real host | Revert T2 |
| T3: a caller that counts on a full page sees fewer rows in the scope that removed one | Low | `Take` already makes the limit a maximum; the docs of `ListAsync` say so | Revert T3 |
| T10 drops a retry that a POST caller needed | Low | Every kit POST is listed under "Kit POSTs and the retry". The gates job's statuses, check runs and label keep the retry, and so do `post-review.mjs`'s check, label and review request. Only the POSTs that create an issue or a comment, or that are refused when repeated, are tried once, and they fail loudly rather than duplicate | Revert T10 |
| T11 lists a pull request for the owner while the arming workflow is still running | Medium | The `human` row clears on the next tick once `auto_merge` is set; the reason says what is missing | Revert T11 |
| T12 makes a tick report a failure when an issue closed during the tick | Low | The refusal names the closed issue; `status.mjs sync` moves it to Done | Revert T12 |
| Nine tier-high tickets wait for the owner | Certain | All nine are small (at most 60 lines); the four tier-low tickets run meanwhile | — |
| T13 edits a merged plan, which re-runs `factory-tickets.yml` | Low | Only the decision log changes, not the Tickets table; `create-tickets.mjs` creates no marker twice and moves no closed issue (plan 0012, Approach) | Revert T13 |

## Verification commands

Git Bash, repository root, on the ticket's branch; `BASE` is `origin/main`.

V1, every ticket: `git diff --name-only $BASE...HEAD` lists only the ticket's touches; `node docs/spec/factory/.github/factory/size.mjs $BASE HEAD` stays at the estimate or below and within 400; `node .github/scripts/sync-references.mjs --check` and `node .github/scripts/validate-instructions.mjs` exit 0.

V2, every code and test ticket, expected 0 warnings, 0 errors, all tests passing (Docker running for the categories Docker and E2E):

    dotnet restore YAF.slnx && dotnet build YAF.slnx -c Release --no-restore && dotnet test --solution YAF.slnx -c Release --no-build

V3, every ticket that changes a factory script, expected all passing with the counts of `$BASE` plus the new tests:

    node --test "docs/spec/factory/.github/factory/tests/*.test.mjs" && node --test ".github/scripts/tests/*.test.mjs"

V4, every ticket that changes a skill (T8, T9): `node .github/scripts/sync-references.mjs` changes nothing after the commit (the regenerated files are committed).

The whole plan, on `main` after the last ticket: `node docs/spec/factory/.github/factory/exit-check.mjs specs/0017-pre-m4-cleanup/plan.md --post` runs the block below, checks that every ticket is closed and that the `ci.yml` run of the commit passed, and posts the result on the epic.

```factory:exit
{
  "criteria": [
    {"text":"ApplicationErrors is in YAF.Application.Errors, with its codes unchanged (#603 item 10; T1)","checks":["V2","E1"]},
    {"text":"The startup checks run once, in StartingAsync (#614; T2)","checks":["V2","E2"]},
    {"text":"A page leaves out an aggregate the scope removed; the docs say public property (#644, #646; T3)","checks":["V2","E3"]},
    {"text":"A member whose type is nested in a generic type gets the intended assertion (#652; T4)","checks":["V2","E4"]},
    {"text":"The wording M4's agents read is correct (#638, #648, #651, #654, #656, #662; T5, T6, T8)","checks":["E5","E6","E8"]},
    {"text":"ADR-0031 is Accepted (#147; T7)","checks":["E7"]},
    {"text":"A stacked implementer needs no rebase allow, and none was added (#635; T9)","checks":["E9"]},
    {"text":"The kit retries only requests whose repeat is harmless, reports unarmed automatic merge, and refuses to set the status of a closed issue (#668, #665, status race; T10-T12)","checks":["V3"]},
    {"text":"Plan 0015 records the owner's authorizations (#469 item 13; T13)","checks":["E10"]},
    {"text":"The plan still passes the plan gate's checks","checks":["PC"]}
  ],
  "checks": [
    {"id":"V2","title":"restore, build and all tests, with Docker","run":"dotnet restore YAF.slnx && dotnet build YAF.slnx -c Release --no-restore && dotnet test --solution YAF.slnx -c Release --no-build","expect":0},
    {"id":"V3","title":"factory kit and script tests","run":"node --test \"docs/spec/factory/.github/factory/tests/*.test.mjs\" && node --test \".github/scripts/tests/*.test.mjs\"","expect":0},
    {"id":"E1","title":"namespace of ApplicationErrors and its tests","run":"grep -q '^namespace YAF.Application.Errors;' src/Application/Errors/ApplicationErrors.cs && ! git grep -q 'UnitOfWork.ApplicationErrors' -- src tests samples && dotnet test --solution YAF.slnx -c Release --no-build --filter-query \"/*/*/ApplicationErrorsTests/*\"","expect":0},
    {"id":"E2","title":"startup checks once","run":"! grep -q 'StartAsync(CancellationToken cancellationToken) => Check()' src/Application/Registration/HandlerStartupCheck.cs src/Application/Errors/ErrorCatalogStartupCheck.cs && dotnet test --solution YAF.slnx -c Release --no-build --filter-query \"/*/*/RegistrationTests/*\" && dotnet test --solution YAF.slnx -c Release --no-build --filter-query \"/*/*/StartupCheckOrderTests/*\"","expect":0},
    {"id":"E3","title":"paging after a removal, and the wording","run":"! grep -q 'mapped property' 'src/Persistence.EfCore/AggregateRepository{TAggregate,TId,TData,TMemento}.cs' docs/articles/persistence.md && dotnet test --solution YAF.slnx -c Release --no-build --filter-query \"/*/*/PagingTests/*\"","expect":0},
    {"id":"E4","title":"MementoValueFillerTests","run":"dotnet test --solution YAF.slnx -c Release --no-build --filter-query \"/*/*/MementoValueFillerTests/*\"","expect":0},
    {"id":"E5","title":"code docs and articles","run":"! grep -q 'whose name starts with' docs/articles/testing.md && ! grep -q '<c>YAF.</c> may be public' src/Testing/YafArchitectureRuleSet.cs && ! grep -q 'no reflection per call' src/Application/Registration/MiddlewareCache.cs && grep -qi 'twice' src/Application/YafApplicationBuilder.cs && sed -n '/^## YAF4001/,/^## YAF4/p' docs/articles/analyzers.md | grep -qi 'open generic'","expect":0},
    {"id":"E6","title":"03 wording","run":"f=docs/spec/spec/03-results-and-errors.md; ! grep -q 'four diagnostics' $f && ! grep -q 'The code of such a field is the' $f && grep -q 'five diagnostics' $f","expect":0},
    {"id":"E7","title":"ADR-0031 accepted","run":"grep -q '^> \\*\\*Status\\*\\* Accepted' docs/spec/adr/0031-results-and-error-catalogue-revised.md && ! grep '^| \\[0031\\]' docs/spec/adr/README.md | grep -q 'Proposed'","expect":0},
    {"id":"E8","title":"exits of worktree-git.mjs in the orchestrating skill","run":"f=docs/spec/agents/skills/yaf-orchestrating-work/SKILL.md; grep '^ *| .restack. |' $f | grep -qi 'exit 2' && grep '^ *| .push-owed. |' $f | grep -qi 'exit 2'","expect":0},
    {"id":"E9","title":"stacked implementers do not rebase; no rebase wildcard","run":"f=docs/spec/agents/skills/yaf-implementing-tickets/SKILL.md; ! grep -q 'or on the branch you are stacked on' $f && grep -q 'worktree-git.mjs restack' $f && ! grep -q 'git rebase origin/\\*' docs/spec/factory/.claude/settings.json .claude/settings.json","expect":0},
    {"id":"E10","title":"plan 0015's decision log","run":"p=specs/0015-factory-throughput/plan.md; test \"$(grep -c '0017-pre-m4-cleanup' $p)\" -ge 4","expect":0},
    {"id":"PC","title":"plan-check of this plan","run":"node docs/spec/factory/.github/factory/plan-check.mjs specs/0017-pre-m4-cleanup/plan.md --base HEAD","expect":0}
  ]
}
```

## Research

Third-party behaviour the tickets rely on:

- **The start order of `IHostedLifecycleService`** in Microsoft.Extensions.Hosting 10.0 and 11.0 (T2), as plan 0016's research §1 records it.
- **The idempotent HTTP methods** (T10) are those of RFC 9110 §9.2.2: `GET`, `HEAD`, `OPTIONS`, `TRACE`, `PUT`, `DELETE`. The kit uses `GET`, `PUT` and `DELETE` of them.
- **`auto_merge` on each item of the REST list `GET /repos/{owner}/{repo}/pulls`** (T11), which `inflight.mjs` reads at line 251.
  - **Reference.** GitHub's REST reference, "List pull requests" (<https://docs.github.com/en/rest/pulls/pulls#list-pull-requests>, the `pull-request-simple` schema), read on 2026-12-01, lists `auto_merge` ("Auto merge") as a required property of each item. Its fields are `enabled_by`, `merge_method`, `commit_title` and `commit_message`. The page is written for API version 2026-03-10, and asking for `apiVersion=2022-11-28` showed the same property.
  - **Observed.** The reference does not mark the property as nullable. On 2026-12-01, with header `X-GitHub-Api-Version: 2022-11-28`, `gh api "repos/wtf-corp/yaf-backend-framework/pulls?state=all&per_page=3"` returned the `auto_merge` key on every item: an object on #674, which is armed, and `null` on #672 and #671. The orchestrator ran the same call that day and saw the same. `gh api` sends no version header unless told to, so GitHub answers it with its default, 2022-11-28. That is the version the kit uses.
  - **The single pull request.** `automerge.mjs` reads the same field from `GET /repos/{owner}/{repo}/pulls/{n}` (lines 65 and 92). #665's `autoMergeRequest` is a GraphQL field and is no evidence for the REST list.
  - **Fail-safe.** T11 reads the merge as not armed only when the key is present and `null`. When the key is missing, the pull request keeps the reason it has today, "the checks are green: GitHub merges". A change of the list's shape therefore cannot hand every green pull request to the owner. T11 pins this with `pullRequestRow_NoAutoMergeKey_KeepsGitHubMerges`. T11 needs no extra call per pull request, so the REST budget does not change.

Everything else is in this repository: the code and kit scripts listed under "Approach".

## Decision log

| Date | Decision | Reason | By |
|---|---|---|---|
| 2026-12-01 | **Owner's request:** "let's do the 0017 plan and clean things up" | Given to the orchestrator in the owner's own message of 2026-12-01 and relayed to the planner | Human owner, 2026-12-01 |
| 2026-12-01 | **#147:** "#147: ok". ADR-0031 is accepted; T7 changes its status to Accepted and closes #147 | The owner's answer to the orchestrator's recommendation, recorded on #147 on 2026-12-01 ("accept ADR-0031") | Human owner, 2026-12-01 |
| 2026-12-01 | **#603 item 10:** "#603: let's fix it before m4". `ApplicationErrors` moves to `YAF.Application.Errors` with its public API lines and usings (T1) | Recorded on #603 on 2026-12-01; `01` §2 "Namespaces follow folders" | Human owner, 2026-12-01 |
| 2026-12-01 | **#469 item 13:** "#469: do as you recommend". The owner confirms the round 3 and round 4 authorizations for #420 and the escalation rule of #468; T13 adds the rows to plan 0015 ("What T13 adds") | Recorded on #469 on 2026-12-01 | Human owner, 2026-12-01 |
| 2026-12-01 | Folder `0017-pre-m4-cleanup` | Next free number | Planner |
| 2026-12-01 | Scope: the items #673's triage put into plan 0017, plus the three decisions above; nothing the triage drops (#636, #653, #660, #671) or defers to M15 (#639, #643, #659) | The owner's request; each item re-checked at d8fa6b7 | Planner |
| 2026-12-01 | #648: only the summary of `MiddlewareCache` is corrected (T5); "how the step is made" is plan 0016's text, left as it is; no `ObjectFactory` cache | The phrase is not in the code on d8fa6b7; finished-plan text is dropped by #673's triage; `CreateFactory` could change constructor choice | Planner |
| 2026-12-01 | #635 is settled by the skill, not by a permission: a stacked ticket does not rebase (T9) | Its base does not move while it is written (`yaf-orchestrating-work` rule 3); any pattern for `git rebase origin/<branch>` would also match injected options (#469 item 1) | Planner |
| 2026-12-01 | T10 retries `GET`, `HEAD`, `PUT` and `DELETE`, and a POST to a status, a check run, an issue's labels or a pull request's requested reviewers; no other POST | RFC 9110 §9.2.2; each kit POST was checked ("Kit POSTs and the retry"; review F1 of #674); #151 saw the gates job crash on a transient error | Planner |
| 2026-12-01 | T11's generic reason applies only to a pull request that no earlier row catches; a tier-high pull request waiting for approval keeps "tier high: waiting for a human maintainer's approval of the head commit" | The earlier rows of `nextAction` come first (review F3 of #674) | Planner |
| 2026-12-01 | T11 gives `human` for green checks with unarmed automatic merge | Nothing merges such a pull request on its own; `wait` would loop | Planner |
| 2026-12-01 | T11 reads `auto_merge` from the REST list it already fetches, and only a present `null` counts as not armed | GitHub's REST reference and a call with API version 2022-11-28 (Research; review F1 of #674); no extra call per pull request, and a missing key keeps today's reason | Planner |
| 2026-12-01 | T12 refuses a closed issue unless the status is `Done`, with exit 2 as the kit's other refusals | `status.mjs sync` sets `Done` on closed tickets; a refusal is not a crash | Planner |
| 2026-12-01 | T2: `StartAsync` returns a completed task; the three tests call `StartingAsync` | The host always calls `StartingAsync` first; no flag or state is needed | Planner |
| 2026-12-01 | T3: removed rows are left out after the query, not in it | Offsets keep counting the store's rows until the unit of work saves | Planner |
| 2026-12-01 | T1 is not marked breaking (`!`) | Nothing is released and the lines are unshipped, as plan 0008 ruled; the owner reads it at T1's approval | Planner |
| 2026-12-01 | T13 quotes the factory app's relays and names the owner's approving reviews, as no comment by the owner's login exists on #400, #416, #420 or #468 | The rows must not attribute words to the owner that are a relay | Planner |
| 2026-12-01 | This plan has a `factory:exit` block, which plan 0016 lacked | So that `exit-check.mjs` can prove the cleanup at its end; the block flags the plan, which is flagged anyway | Planner |

## Deviations from the specification

None. T6 corrects wording in `03` without changing what it requires. T7 is the acceptance that `adr/AGENTS.md` rule 2 leaves to a human, and the owner's approving review of T7 is that act.

## Tickets

No ticket depends on another and no two tickets share a file, so all thirteen can start at once, at most three at a time. Each tier-high ticket (T1, T6–T12) waits for the owner's approving review; T6, T7, T8 and T9 are code-owned. T13 is written by a planner, not an implementer, since it edits a plan. No ticket changes `.github/workflows/`. T1 is declared above the floor that `plan-check.mjs` computes (medium) on purpose: it removes four lines from `PublicAPI.Unshipped.txt`, and `delta.mjs` reports a removed line as uncovered, which makes the pull request tier high. The keys T15, T21 and T30 named outside this table are those of plans 0016 and 0015, as the text says.

| Key | Title | Type | Area | Requirements | Depends on | Touches | Tier | Size | Failing test first | Verify |
|---|---|---|---|---|---|---|---|---|---|---|
| T1 | refactor(application): move ApplicationErrors to the namespace of its folder | refactor | application | `01` §2; #603 item 10 (owner, 2026-12-01); `yaf-public-api-change` | — | `src/Application/Errors/ApplicationErrors.cs`, `src/Application/PublicAPI.Unshipped.txt`, `src/Application/Pipeline/ExceptionBoundaryMiddleware{TRequest,TResult}.cs`, `src/Application/UnitOfWork/ConcurrencyConflictException.cs`, `src/Application/UnitOfWork/DependencyUnavailableException.cs`, `src/Application/UnitOfWork/IUnitOfWork.cs`, `src/Persistence.EfCore/UnitOfWork/EfUnitOfWork{TContext}.cs`, `src/Testing/FakeUnitOfWork.cs`, `tests/Application.Tests/Errors/ApplicationErrorsTests.cs`, `tests/Application.Tests/Errors/ErrorCatalogProviderTests.cs`, `tests/Persistence.EfCore.PostgreSql.Tests/ConcurrencyTests.cs`, `tests/Persistence.EfCore.PostgreSql.Tests/ForgedVersionTests.cs`, `tests/Persistence.EfCore.PostgreSql.Tests/UnitOfWork/EfUnitOfWorkTests.cs`, `tests/Testing.Tests/FakeUnitOfWorkTests.cs`, `samples/conference/tests/Catalog/Application.Tests/ErrorCatalogueApprovalTests.cs` | high | 30 | `ApplicationErrorsTests.ApplicationErrors_IsInTheNamespaceOfItsFolder` (`typeof(ApplicationErrors).Namespace` is `YAF.Application.Errors`) — fails: `YAF.Application.UnitOfWork`. The existing code tests of the three fields keep passing unchanged | `grep -q "^namespace YAF.Application.Errors;" src/Application/Errors/ApplicationErrors.cs && ! git grep -q "UnitOfWork.ApplicationErrors" -- src tests samples` exits 0; `dotnet test --project tests/Application.Tests -c Release` → passes; V2; V1 |
| T2 | fix(application): run each startup check once | fix | application | `04` §5 item 1; #614 | — | `src/Application/Registration/HandlerStartupCheck.cs`, `src/Application/Errors/ErrorCatalogStartupCheck.cs`, `tests/Application.Tests/Registration/RegistrationTests.cs`, `tests/Application.Tests/Errors/ErrorCatalogStartupTests.cs` | low | 35 | `RegistrationTests.Startup_StartAsyncAlone_DoesNotCheck` (two registries handle `PingQuery`; `StartAsync` completes, `StartingAsync` throws) — fails: `StartAsync` checks again. Also `ErrorCatalogStartupTests.Startup_StartAsyncAlone_DoesNotCheck`, over the duplicate fixtures the class loads. The three tests that call `check.StartAsync` call `StartingAsync`; the remarks of both checks drop the repeat | `! grep -q "StartAsync(CancellationToken cancellationToken) => Check()" src/Application/Registration/HandlerStartupCheck.cs src/Application/Errors/ErrorCatalogStartupCheck.cs` exits 0; `dotnet test --project tests/Application.Tests -c Release` → passes; V2; V1 |
| T3 | fix(persistence): leave removed aggregates out of a page | fix | persistence | `05` §1, §3; #644; #646 | — | `src/Persistence.EfCore/AggregateRepository{TAggregate,TId,TData,TMemento}.cs`, `tests/Persistence.EfCore.PostgreSql.Tests/Paging/PagingTests.cs`, `docs/articles/persistence.md` | low | 40 | `PagingTests.List_AfterRemoveInTheSameScope_LeavesItOut` (one `CourseList` in one scope removes a course, pages all courses, then finds the removed one) — fails: the page holds the removed course and `FindAsync` returns it. The `<returns>` of `ListAsync` says the scope's removals are left out; "not a mapped property" becomes "not a public property" in both `<exception>` lines and in `persistence.md` | `! grep -q "mapped property" "src/Persistence.EfCore/AggregateRepository{TAggregate,TId,TData,TMemento}.cs" docs/articles/persistence.md` exits 0; `dotnet test --project tests/Persistence.EfCore.PostgreSql.Tests -c Release` (Docker) → passes; V2; V1 |
| T4 | fix(testing): name a nested type of a generic type in the filler's message | fix | testing | `15` §3; #652 | — | `src/Testing/Mementos/MementoValueFiller.cs`, `tests/Testing.Tests/Mementos/MementoValueFillerTests.cs` | low | 20 | `MementoValueFillerTests.Unfillable_NestedTypeOfGenericType_ReadableName` (a member of type `Holder<string>.Item`, a nested class with no type parameters of its own) — fails: `ArgumentOutOfRangeException` from `Readable` instead of `YafAssertionException` naming the member | `dotnet test --project tests/Testing.Tests -c Release` → passes; V2; V1 |
| T5 | docs: correct four code docs and article passages that M3 left stale | docs | docs | #638 (`04` §5 item 1), #648, #651 (`15` §4), #654 | — | `src/Application/YafApplicationBuilder.cs`, `src/Application/Registration/MiddlewareCache.cs`, `src/Testing/YafArchitectureRuleSet.cs`, `docs/articles/testing.md`, `docs/articles/analyzers.md` | low | 16 | Check first: `grep -c "whose name starts with" docs/articles/testing.md` prints 1; `grep -c "<c>YAF.</c> may be public" src/Testing/YafArchitectureRuleSet.cs` prints 1; `grep -ci "twice" src/Application/YafApplicationBuilder.cs` prints 0; `grep -c "no reflection per call" src/Application/Registration/MiddlewareCache.cs` prints 1; YAF4001's section of `analyzers.md` names no open generic base | `! grep -q "whose name starts with" docs/articles/testing.md && ! grep -q "<c>YAF.</c> may be public" src/Testing/YafArchitectureRuleSet.cs && ! grep -q "no reflection per call" src/Application/Registration/MiddlewareCache.cs && grep -qi "twice" src/Application/YafApplicationBuilder.cs && sed -n '/^## YAF4001/,/^## YAF4/p' docs/articles/analyzers.md \| grep -qi "open generic"` exits 0; `dotnet docfx docs/docfx.json --warningsAsErrors` exits 0; V2; V1 |
| T6 | docs(specs): correct two sentences of the results specification | docs | specs | `03` §2 (the `Code` argument), §5 (five diagnostics); #656 | — | `docs/spec/spec/03-results-and-errors.md` | high | 5 | `grep -c "The code of such a field is the" docs/spec/spec/03-results-and-errors.md` prints 1, and `grep -c "four diagnostics" docs/spec/spec/03-results-and-errors.md` prints 1. §2 reads "The code of a field initialised by `new ErrorDescriptor(…)` is its `Code` argument, so it needs no `YafServiceCode`"; §5 reads "the five diagnostics (`YAF3001`–`YAF3005`)"; one amendment note cites this plan | `f=docs/spec/spec/03-results-and-errors.md; ! grep -q "The code of such a field is the" $f && ! grep -q "four diagnostics" $f && grep -q "five diagnostics" $f && grep -q "0017-pre-m4-cleanup" $f` exits 0; V1 |
| T7 | docs(adr): accept ADR-0031 | docs | adr | #147 (owner, 2026-12-01); `adr/AGENTS.md` rules 1, 2; #656 (`18` §4) | — | `docs/spec/adr/0031-results-and-error-catalogue-revised.md`, `docs/spec/adr/README.md` | high | 2 | `grep -c "^> \*\*Status\*\* Proposed" docs/spec/adr/0031-results-and-error-catalogue-revised.md` prints 1, and the `[0031]` row of `docs/spec/adr/README.md` ends in "(Proposed)". Only the status line and the index row change; the pull request body has `Closes #147` besides the ticket | `grep -q "^> \*\*Status\*\* Accepted" docs/spec/adr/0031-results-and-error-catalogue-revised.md && ! grep "^\| \[0031\]" docs/spec/adr/README.md \| grep -q "Proposed"` exits 0; `git diff $BASE -- docs/spec/adr/0031-results-and-error-catalogue-revised.md \| grep -c "^[-+][^-+]"` prints 2; V1 |
| T8 | docs(agents): state every exit of worktree-git in the orchestrating skill | docs | agents | #662; `factory-run.md` (restack: exits 1, 2, 3; push-owed: exits 2, 3) | — | `docs/spec/agents/skills/yaf-orchestrating-work/SKILL.md` | high | 4 | Check first: `grep -ci "exit 2" docs/spec/agents/skills/yaf-orchestrating-work/SKILL.md` prints 0. The `restack` row adds exit 2 (a refused argument, or an origin that is not HTTPS) and exit 3 (a failed fetch, or a rebase that stopped without a conflict): report it, no fix round; the `push-owed` row adds exit 2 or 3: report it | `f=docs/spec/agents/skills/yaf-orchestrating-work/SKILL.md; grep "^ *\| .restack. \|" $f \| grep -qi "exit 2" && grep "^ *\| .push-owed. \|" $f \| grep -qi "exit 2"` exits 0; V4; V1 |
| T9 | docs(agents): leave the rebase of a stacked ticket to the orchestrator | docs | agents | #635; `yaf-orchestrating-work` rule 3 and row `restack`; #469 item 1 (no rebase wildcard) | — | `docs/spec/agents/skills/yaf-implementing-tickets/SKILL.md` | high | 6 | Check first: `grep -c "or on the branch you are stacked on" docs/spec/agents/skills/yaf-implementing-tickets/SKILL.md` prints 1. Rule 13 and the checklist say: rebase on `origin/main`; a ticket stacked on another's branch does not rebase, as its base does not move while it is written, and the orchestrator restacks it with `worktree-git.mjs restack` once the dependency has merged | `f=docs/spec/agents/skills/yaf-implementing-tickets/SKILL.md; ! grep -q "or on the branch you are stacked on" $f && grep -q "worktree-git.mjs restack" $f && git diff --quiet $BASE -- docs/spec/factory/.claude/settings.json .claude/settings.json` exits 0; V4; V1 |
| T10 | ci: retry only GitHub requests whose repeat is harmless | ci | factory | #668; RFC 9110 §9.2.2; #151 (comment of 2026-11-24 20:07); "Kit POSTs and the retry" | — | `docs/spec/factory/.github/factory/lib.mjs`, `docs/spec/factory/.github/factory/tests/lib.test.mjs` | high | 50 | `api_PostToIssuesServerErrorOnce_DoesNotRetry` and `api_PostToCommentsServerErrorOnce_DoesNotRetry` (one call, the error thrown) — fail: called twice. Also `api_PostToIssueLabelsServerErrorOnce_Retries`, `api_PostToRequestedReviewersServerErrorOnce_Retries`, `api_PutServerErrorOnce_Retries` and `api_DeleteServerErrorOnce_Retries`, which pass before and after and pin the retry that stays. The existing tests stay as they are: `api_ServerErrorOnce_Retries` posts to `statuses/abc` and `api_EmptyOrInvalidJsonOnce_Retries` posts to `check-runs`, both safe endpoints, so both keep their two calls; no assertion changes | `git diff $BASE -- docs/spec/factory/.github/factory/tests/lib.test.mjs \| grep -c "^-[^-]"` prints 0 (no existing line removed); V3; V1 |
| T11 | ci: report green checks without armed automatic merge | ci | factory | #665; `inflight.mjs` `nextAction`; kit README step 8 | — | `docs/spec/factory/.github/factory/inflight.mjs`, `docs/spec/factory/.github/factory/tests/inflight.test.mjs` | high | 35 | `nextAction_GreenNotArmed_IsHuman` (reason "the checks are green, but automatic merge is not armed") and `pullRequestRow_AutoMergeNull_IsNotArmed` — fail: "the checks are green: GitHub merges". Also `nextAction_TierHighNotApprovedNotArmed_WaitsForApproval` and `nextAction_FlaggedPlanNotArmed_WaitsForApproval`, which pass before and after and pin the earlier reasons. Also `pullRequestRow_NoAutoMergeKey_KeepsGitHubMerges` (an item without the key, Research). The tests that expect "GitHub merges" pass `armed: true` / an `auto_merge` object | V3; V1 |
| T12 | ci: refuse to set the status of a closed issue | ci | factory | status race of #673 (#637 moved back to In progress); `status.mjs set` | — | `docs/spec/factory/.github/factory/status.mjs`, `docs/spec/factory/.github/factory/tests/status.test.mjs` | high | 35 | In the new `tests/status.test.mjs`: `setRefusal_ClosedIssueInProgress_Refuses`, `setRefusal_ClosedIssueDone_IsAllowed`, `setRefusal_OpenIssue_IsAllowed` — fail: no such function. `set` reads the issue with `api()` before it writes, prints the refusal and exits 2 | V3; V1 |
| T13 | docs(specs): record the owner's authorizations in plan 0015 | docs | specs | #469 item 13 (owner, 2026-12-01); "What T13 adds"; `yaf-writing-plans` rule 12 | — | `specs/0015-factory-throughput/plan.md` | low | 8 | `grep -c "0017-pre-m4-cleanup" specs/0015-factory-throughput/plan.md` prints 0 | `p=specs/0015-factory-throughput/plan.md; test "$(grep -c "0017-pre-m4-cleanup" $p)" -ge 4 && grep -q "#416" $p && grep -q "#400" $p` exits 0; `node docs/spec/factory/.github/factory/plan-check.mjs specs/0015-factory-throughput/plan.md` reports no problem; `node .github/scripts/validate-instructions.mjs` exits 0; V1 |

## Closing summary

| Issue | Items and tickets | Close after this plan? |
|---|---|---|
| #673 | #614 → T2; #644, #646 → T3; #652 → T4; #638, #648, #651, #654 → T5; #656 → T6, T7; #662 → T8; #635 → T9; #668 → T10; #665 → T11; status race → T12. Dropped by the triage: #636, #653, #660, #671, the note on tests that called GitHub | **No.** #639, #643 and #659 stay for M15; close it once the owner has moved them |
| #147 | ADR-0031 accepted → T7 | Yes, by T7 |
| #603 | 10 → T1 | **No.** Its other later items stay (M4: 21, 22, 24, 34; M5, M9, M15; the owner's 19, 38, 49) |
| #469 | 13 → T13 | **No.** 11 and 12 (M14) and 14 (M4's plan) stay |
