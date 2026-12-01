# 0016 — Maintenance of M3, before M4: plan

**Spec** `specs/0000-framework/` (here `docs/spec/`), as amended by T1: `03` §1 (`ResultFactory`), §2 (catalogues, `YafServiceCode`, `YAF3001`–`YAF3005`), §2.1 (the registry), `04` §5 (dispatcher guarantees 1, 4, 5; "no reflection per call"), §6 (domain events), `05` §1 (typed members), §9 (migrations), `15` §3 (shared fixtures), `18` §4 (open points), ADR-0003, ADR-0029, ADR-0034. Source: issue #603, the follow-up list of plan `specs/0013-thin-slice/plan.md` (M3); issue #469, the follow-up list of plan `specs/0015-factory-throughput/plan.md`; the older open issues #53, #54, #58, #105, #147, #151 and #223; and the owner's request of 2026-11-30 (decision log). No `spec.md`: this is work of the initial build, so the plan cites the specification (`specs/AGENTS.md` rule 2) · **Status** Draft

## Approach

On 2026-11-30 the owner asked for "whatever makes sense prior to m4 - put it into the plan" (decision log, first row). The orchestrator triaged the open follow-up items against `main` at 3a8376d into four verdicts: fixed, drop, later (a milestone or an owner decision) and pre-M4. This plan takes every pre-M4 item and nothing else. `origin/main` is still 3a8376d on 2026-11-30, and the items were re-checked there while this plan was written. Every pre-M4 item is still open, so none is dropped as fixed. The items become 32 tickets in seven groups:

1. **Specification, skills and records (T1–T4).** T1 adds the sentences the specification owes after M3: the history table in `05` §9, the failure of a short-circuited stream in `04` §5 item 5 (plan 0013, deviation 17), the empty-list exception of `ResultFactory.Failure` in `03` §1, the valid `YafServiceCode` (Q5), the new `YAF3005` and how `Error`-typed catalogue fields are listed (Q3), the wording of the `code` argument in `03` §2, and the `[Union]` row of `18` §4, which moves to "Settled elsewhere". T2 corrects two skill examples that mislead agents: the result-conversion row of `yaf-results-and-errors` and the delta example of `yaf-writing-plans`, which lacks the `editorconfig` key. T3 brings plan 0013's record in step with what merged. A planner writes T3, as plan 0012 had a planner write its update of plan 0009. T4 corrects the `YAF3002` fix advice of `docs/articles/analyzers.md`.
2. **Application (T5–T12).** These are defects of the dispatcher and the pipeline that M4's authorization middleware and security events build on:
   - T5: the pipeline builder refuses, when the pipeline is built, an open generic middleware of the wrong shape and a middleware registered twice (Q1).
   - T6: a stream step no longer hangs when a middleware passes `CancellationToken.None`.
   - T7: the dispatcher works out the closed middleware types once per request type, not on every call. It comes after T6, because both change `Dispatcher.cs`.
   - T8: a handler or endpoint registry without a public parameterless constructor throws the documented `InvalidOperationException`.
   - T9: the startup checks run before every other hosted service.
   - T10 is the test-only fix of the flaky test `Publish_StartsADomainEventActivityPerEvent` (#560).
   - T11: a domain event runs through the first registry that handles it, and only that one.
   - T12: `Matches` parses its pattern when the rule is built.
3. **Persistence and HTTP (T13–T16).**
   - T13: `FindAsync` after `RemoveAsync` returns nothing.
   - T14: typed members declared on a base class of a data class are converted.
   - T15 corrects three stale texts.
   - T16: `AddYafHttp` keys its idempotency on a private marker, as persistence does since #535, and tests the error precedence in both orders and for an undefined kind.
4. **Analyzers (T17–T19).** All three are tier high (`src/Analyzers/**`).
   - T17 adds `YAF3005` for a catalogue field the error registry cannot name, and lists `Error`-typed catalogue fields (Q3).
   - T18: an event handler or a struct handler that the handler registry cannot register fails the registration, as a validator already does.
   - T19: `YAF4001` no longer reports an open generic request base such as `AuditedQuery<T> : IQuery<T>`.
5. **Testing helpers and guards (T20–T23).**
   - T20: three helpers refuse input they cannot honour: a database name over 63 bytes, a blank role, and a filler value that overflows a small integer type.
   - T21: the middleware exemption of the shape rule is limited to YAF's own packages, and the fixture assemblies' cache key covers their content.
   - T22: the dependency test lets through only shared-framework ASP.NET Core assemblies, so that a NuGet package such as `Microsoft.AspNetCore.Authentication.JwtBearer` needs its ADR-0003 review.
   - T23 shares one Catalog API host per test collection in the sample, which needs one declared `.editorconfig` section (Q2).
6. **Factory scripts (T24–T31).** All of them are tier high. These are defects in the gates and the run that M4's tier-high pull requests go through:
   - T24: `needs-human` is applied at the fix-round limit, not one round late (#53).
   - T25: the in-flight list stops reading a plan branch as a ticket (#105).
   - T26: the kit scripts wait, time out and stay under GitHub's comment limit (#469 items 2–4, 15, 18).
   - T27: a crashed gates run leaves no older status standing, and transient API errors are retried (#54, #151).
   - T28: `generated_code = true` in `.editorconfig` is a guard finding, and the gates test derives its declared files (#603 item 53, #469 item 16).
   - T29 closes three gaps of the plan gate (#469 items 5–7).
   - T30: the orchestrator's restack and worktree push go through a script that checks its arguments, which replaces the wildcard allows (#469 item 1).
   - T31: the token helper's git credential helper answers for github.com only (#58).
7. **Workflow (T32).** `references` (in the kit, `skills-mirror`) runs on review events too (Q4). T32 starts only after the owner has run the test of a skipped `references` check on a review event, on a throwaway pull request, and recorded the result on #151. It changes `.github/workflows/`, so **the owner pushes it** (`AGENTS.md`, "What waits for the owner").

**Owner decisions.** Five points needed the owner's answer: Q1–Q5 under "Owner's decisions". On 2026-12-01 the owner answered all five as recommended (decision log), and the tickets follow those answers. Only T32 still waits for the owner, for the throwaway-pull-request test of Q4. The plan stays flagged, because it has tier-high tickets and an `editorconfig` entry, so it merges only with the owner's approving review.

**No guard is weakened** beyond the owner's decision on Q2. That is one `CA1515` section for one sample file, declared under ADR-0034. T10 makes the flaky test deterministic and never skips it. T28 and T22 make guards stricter.

**Caching without static state (T7).** `04` §5 says "No reflection per call", and `Dispatcher.Middleware` calls `MakeGenericType` and `IsAssignableFrom` for every step of every call (`src/Application/Registration/Dispatcher.cs`, the method `Middleware`). Hard rule 7 forbids static mutable state, so the cache cannot be a static generic class. It is an internal `MiddlewareCache` held by the singleton `ApplicationRegistrations`, keyed by the request and result types. For each step that applies, it holds the closed type and how the step is made. Middleware still come from the caller's scope, which guarantee 3 of `04` §5 requires. The implementer verifies the dependency-injection members they use against the version pinned in `Directory.Packages.props` and names that version in the pull request (hard rule 10). The evidence is a run of `tests/Benchmarks/Cases/Application/DispatcherBenchmarks.cs` before and after, which today shows 112 B per call.

**What is not planned.**

- The later items of #603 (17) and #469 (7). Among them are the M4 points (#603 items 21, 22, 24, 34; #469 item 14), which M4's plan has to cover.
- A separate identity for automerge (#469 item 2, second half), which is the owner's security call.
- Accepting ADR-0031 (#147), which only the owner does.
- The local reviewer reading the pull request body (#105, #76 item 7), which goes away when the reviews move back to CI.

Files read to decide:

- Instructions and skills: `AGENTS.md` (with the path map), `docs/spec/agents/AGENTS.root.md`, `specs/AGENTS.md`, `docs/spec/factory/.claude/agents/planner.md`, the skills `yaf-writing-plans` (with its template) and `yaf-commits-and-pull-requests`.
- Earlier plans and the triage: `specs/0008-m1-maintenance/plan.md`, `specs/0012-m2-maintenance/plan.md`, `specs/0013-thin-slice/plan.md` (lines 120, 164, 197, 205, 278, 516, 547), `specs/0015-factory-throughput/plan.md`, and the orchestrator's two triage notes of #603, #469 and the older issues (2026-11-30).
- Specification: `03` §1–2, `04` §5, `05` §9, `15` §3, `18` §4.
- The factory kit: `policy.json`, `plan-check.mjs`, `plan-deps.mjs`, `plan-tier.mjs`, `plan-refs.mjs`, `plan.mjs`, `classify.mjs`, `declared.mjs`, `guards.mjs`, `ratelimit.mjs`, `automerge.mjs`, `exit-check.mjs`, `post-review.mjs`, `inflight.mjs`, `docs/spec/factory/.claude/settings.json`, `docs/spec/factory/.claude/commands/factory-run.md`, `.github/workflows/factory-gates.yml` and its kit source.
- Application, at 3a8376d: `src/Application/Pipeline/PipelineBuilder.cs`, `PipelineDescriptor.cs`, `TelemetryMiddleware{TRequest,TResult}.cs`, `ExceptionBoundaryMiddleware{TRequest,TResult}.cs`, `src/Application/Registration/Dispatcher.cs`, `IRequestRunner.cs`, `HandlerStartupCheck.cs`, `src/Application/YafApplicationBuilder.cs`, `YafApplicationServiceCollectionExtensions.cs`, `src/Application/UnitOfWork/DomainEventPublisher.cs`, `src/Application/Validation/RuleBuilder{T,TProperty}.cs`.
- Persistence, HTTP and analyzers, at 3a8376d: `src/Persistence.EfCore/AggregateRepository{TAggregate,TId,TData,TMemento}.cs`, `Conventions/TypedMemberConventions.cs`, `YafDbContext.cs`, `Specifications/SpecificationTranslator.cs`, `Persistence.EfCore.csproj`, `src/Http/YafHttpExtensions.cs`, `src/Http.MinimalApis/EndpointRouteBuilderExtensions.cs`, `src/Analyzers/ErrorCodes/ErrorRegistryGenerator.cs`, `CatalogueAnalyzer.cs`, `src/Analyzers/Handlers/HandlerRegistryGenerator.cs`, `RequestResultAnalyzer.cs`, `src/Analyzers/AnalyzerReleases.Unshipped.md`.
- Testing, the sample and the articles, at 3a8376d: `src/Testing/SyntheticData.cs`, `Mementos/MementoValueFiller.cs`, `Architecture/ShapeRules.cs`, `src/Testing.Integration/YafPostgreSqlFixture.cs`, `tests/Testing.Tests/Architecture/FixtureAssemblies.cs`, `tests/Architecture.Tests/DependencyTests.cs`, `tests/Application.Tests/Pipeline/TelemetryFixtures.cs`, `tests/Application.Tests/UnitOfWork/DomainEventPublisherTests.cs`, `tests/Application.Tests/Errors/ErrorCatalogStartupTests.cs`, `samples/conference/tests/Catalog/Api.IntegrationTests/Sessions/SessionEndpointsTests.cs`, `docs/articles/analyzers.md`, `docs/articles/http-minimal-apis.md`, `.editorconfig`.

### Where each open item goes

| Source | Item | Ticket |
|---|---|---|
| #603 | 1, 2: wrong-shape open generic middleware; the same middleware twice | T5 (Q1) |
| #603 | 3, 4, 13: stream step hang; re-delivery undocumented; unused fixture registrations | T6 |
| #603 | 5: reflection on every call | T7 |
| #603 | 6, 31: `MissingMethodException` instead of the documented exception; registry created before the assembly check | T8 |
| #603 | 7, 51: `yaf.request.name` missing from plan 0013's delta; T82's text on `Program` | T3 |
| #603 | 11: startup checks run in registration order | T9 |
| #603 | 12: `Matches` parses its pattern late | T12 |
| #603 | 16: `FindAsync` after `RemoveAsync` | T13 |
| #603 | 17: domain events run twice with two registries | T11 |
| #603 | 18: flaky `Publish_StartsADomainEventActivityPerEvent` | T10 |
| #603 | 20: base-class members skipped by the typed-member conventions | T14 |
| #603 | 23, 26: "mapped" in `SpecificationTranslator`; stale "no types yet" comments | T15 |
| #603 | 28: `05` §9 names no history table | T1 |
| #603 | 29, 30: fail-open idempotency guard of `AddYafHttp`; one-sided precedence test | T16 |
| #603 | 35: unnameable catalogue fields dropped silently; `Error`-typed fields | T1 (sentence), T17 (Q3) |
| #603 | 36: unnameable event handler dropped; struct handler accepted | T18 |
| #603 | 37: `YAF4001` on an open generic request base | T19 |
| #603 | 40, 43, 45: database names over 63 bytes; blank role; filler message and small-integer overflow | T20 |
| #603 | 41: a shared collection needs a public `[CollectionDefinition]`, which CA1515 refuses | T23 (Q2) |
| #603 | 42: every `Microsoft.AspNetCore.*` allowed; `Single()` on the deps targets | T22 |
| #603 | 47, 48: fixture cache key; middleware exemption by `YAF.` prefix | T21 |
| #603 | 53: plan text, deviation 17 sentence, stale telemetry remark, `generated_code` guard gap | T3 (plan text), T1 (sentence), T5 (remark), T28 (guard) |
| #603 | 54: `ResultFactory` row of `03` §1 omits the empty-list exception | T1 |
| #469 | 1: validating restack command; rebase and push wildcards | T30 |
| #469 | 2: automerge arming has no retry | T26 (the separate identity is not planned) |
| #469 | 3, 4, 15, 18: exit-check comment size and timeout; zero and NaN waits; unused fixture copy; throttle options JSDoc | T26 |
| #469 | 5, 6, 7: glob overlap; `.editorconfig` file or folder; first-cell exemption | T29 |
| #469 | 16: `declaredFiles: []` by hand in the gates test | T28 |
| #469 | 17: delta example without `editorconfig` in the planning skill | T2 |
| #53 | `needs-human` one round late | T24 |
| #54 | crashed gates run leaves older statuses standing | T27 |
| #58 | unscoped git credential helper | T31 |
| #105 | kit 1: plan branch read as a ticket | T25 |
| #147 | F1: wrong anti-pattern row in `yaf-results-and-errors` | T2 |
| #147 | F2: `03` §2 does not define a valid `YafServiceCode` | T1 (Q5) |
| #147 | F3: `[Union]` still open in `18` §4 | T1 |
| #151 | item 2: `references` skipped on review events | T32 (Q4) |
| #151 | comment of 2026-11-24 20:07: transient API error crashes the gates job | T27 |
| #223 | 1, 2: `YAF3002` fix advice; `code` spelled for `Code` | T4 |
| #223 | 3: "its `code` argument" in `03` §2 | T1 |

### Alternatives rejected

| Alternative | Why not |
|---|---|
| One ticket per triage letter (A–Q), as the triage proposed | Some letters held two concerns or crossed a tier boundary. The triage's E (events, regex and the flaky test) is split into T10–T12, so that the flaky test's fix is test-only. Its G is split into T13–T15, and its I into T18 and T19, one diagnostic each, as plan 0008 cut them. Its J is split so that the architecture test (tier high, `tests/Architecture.Tests/**`) is T22 alone |
| Leave out the plan-0013 record update (T3) | The plan's delta would still miss a telemetry tag that `main` emits, and three rows would name tests and types that do not match what merged |
| T7 as a static generic cache, as the triage sketched | Hard rule 7 forbids static mutable state; a cache held by the singleton `ApplicationRegistrations` gives the same reuse |
| T10 by skipping the test, or by turning off the parallel run of `ApplicationServicesTests` | Skipping weakens a guard (hard rule 1). Serialising the tests hides the cause, a process-wide listener that sees other tests' activities. Filtering by a parent activity's trace id fixes the test itself |
| T8 as two tickets (application and minimal APIs) | It is one defect, the same `Activator.CreateInstance` call in two places with the same documented exception. One concern, two small files |
| T16 without the precedence tests (#603 item 30) | They test the mapper whose registration T16 changes, in the same test file. A separate ticket would only queue behind it |
| T23 with CA1515 off for every test project (Q2, option a) | Broader than the one public type a shared collection needs, and the section names globs, so ADR-0034 cannot declare it. It would need the `guard-change` label |
| T28 also flags a hand-written `// <auto-generated/>` header | On neither list. Recorded under risks for the owner |
| T26 with a separate identity for automerge | #469 item 2 leaves that to the owner; the retry removes the stall without it |
| T30 also narrowing the implementer's `git push *` allow | The triage names the rebase allow and the orchestrator's `git -C * push *`. The implementer's push from its own worktree is a different flow, and changing it would need its own check of the implementing skill |
| The two skill fixes (T2) inside T1 | A skill change is not a specification pull request (plan 0007 and plan 0008, decision logs) |
| The new `YAF3005` without a sentence in `03` §2 | `src/AGENTS.md` and `03` §2 list every diagnostic; T1 names it before T17 implements it, as plan 0008 amended the specification before its analyzer tickets |

## Affected packages

| Layer | Package / area | Change |
|---|---|---|
| Core | none | none |
| Domain | none | none |
| Application | `YAF.Application` (`src/Application/`) | The pipeline builder refuses a wrong-shape or duplicate middleware (T5). Stream token linking and remarks (T6). Middleware cache (T7). The documented exception for a registry without a constructor (T8). Startup checks in `StartingAsync` (T9). One registry per domain event (T11). `Matches` builds its `Regex` when the rule is built (T12). The stale remark in `TelemetryMiddleware{TRequest,TResult}` (T5) |
| Infrastructure | none | none |
| Persistence | `YAF.Persistence.EfCore` | `FindAsync` after `RemoveAsync` (T13). Base-class members in the typed-member conventions (T14). Texts (T15) |
| Http | `YAF.Http`, `YAF.Http.MinimalApis` | A private idempotency marker in `AddYafHttp` (T16). The documented exception in `MapEndpoints` (T8) |
| Adapters | none | none |
| Testing (`Testing`, `Testing.Integration`) | `YAF.Testing`, `YAF.Testing.Integration` | `SyntheticData` role check, `MementoValueFiller` message and wrap-around, database name length (T20). The shape rule's exemption names YAF's packages (T21) |
| Analyzers | `Analyzers` (`src/Analyzers/`) | `YAF3005` and `Error`-typed catalogue fields in the error registry (T17). Unregistrable event and struct handlers fail the registration (T18). `YAF4001` skips type-parameter arguments (T19) |
| Sample | `samples/conference/tests/Catalog/Api.IntegrationTests/` | One host per collection (T23) |
| Templates | none | none (M13) |
| Docs | `docs/articles/analyzers.md`, `docs/articles/http-minimal-apis.md`; `docs/spec/` | `YAF3002` advice (T4), `YAF3005` (T17), the shared host (T23). `03`, `04`, `05`, `18` (T1); skills `yaf-results-and-errors`, `yaf-writing-plans` (T2), `yaf-orchestrating-work` (T30) |
| Plans (not a layer) | `specs/0013-thin-slice/plan.md` | The delta, rows and decision-log row of "What T3 changes" (T3) |
| Factory (not a layer) | `docs/spec/factory/.github/factory/`, `docs/spec/factory/.claude/`, `.claude/`, `.github/scripts/`, `.github/workflows/`, `AGENTS.md` | T24–T32 |

## Public API, schema and error-code delta

None in the categories of `factory:delta` but `editorconfig`. No `PublicAPI.*.txt` line changes. The changed members are internal (`Dispatcher`, `HandlerStartupCheck`, `ErrorCatalogStartupCheck`, `DomainEventPublisher`, the repository's private state, the conventions, the analyzers). Otherwise only bodies and XML docs of existing public members change. No error code, configuration key, contract, telemetry name, migration or dependency changes. T3 adds `yaf.request.name` to **plan 0013's** delta, which records a tag `main` already emits, and changes nothing in this plan's.

What a consumer would see, and which no category of the block covers:

- **Changed** `PipelineBuilder.Use`, `InsertAfter` and `InsertBefore` throw `ArgumentException` for an open generic type that does not close `IRequestMiddleware<,>` with its two type parameters in order, and for a type already registered (T5, Q1).
- **Changed** `AddHandlersFrom<TMarker>()` and `MapEndpoints<TMarker>()` throw `InvalidOperationException`, as documented, for a registry without a public parameterless constructor (T8).
- **Changed** `RuleBuilder<T, TProperty>.Matches` throws `ArgumentException` for an invalid pattern when the rule is built, not at validation (T12).
- **Changed** `AggregateRepository<…>.FindAsync` returns `null` for an aggregate removed in the same scope (T13).
- **Changed** `SyntheticData.Email` and `Name` throw `ArgumentException` for a blank role; `YafPostgreSqlFixture.CreateDatabaseAsync` throws `ArgumentException` for a name over 63 bytes (T20).
- **Added** diagnostic `YAF3005` (error, category `YAF.Errors`) (T17). **Changed** the error registry also lists catalogue fields of type `Error` (T17, Q3). The generated handler registry throws at registration for an event handler or a struct handler it cannot register (T18). `YAF4001` no longer reports an open generic request base (T19).
- **Changed** the architecture rule for middleware shape exempts only YAF's own package assemblies (T21).
- **Added** one `.editorconfig` section, declared below (T23, Q2).

Breaking: no. Nothing is released: there is no tag on `origin` and no release job on 2026-11-30 (plan 0008, Approach, "Not a breaking change"). The stricter behaviours refuse only what was already a defect.
New dependency: no.

```factory:delta
{ "publicApi": [], "schema": [], "errorCodes": [], "contracts": [], "configuration": [], "telemetry": [], "dependencies": [], "editorconfig": ["[samples/conference/tests/Catalog/Api.IntegrationTests/CatalogApiHost.cs] dotnet_diagnostic.CA1515.severity = none"] }
```

## Schema and migration plan

None. T1 names in `05` §9 the history table `__ef_migrations_history` that `AddYafPostgres` already configures (plan 0013, decision log of 2026-11-30).

## What T1 writes

Each changed place carries a note `> **Amended 2026-MM-DD**, by the owner's decisions on this plan (`specs/0016-m3-maintenance/plan.md`, decision log): …`, as plan 0008 marked its amendments.

- **`03` §1**, row `ResultFactory.Failure<TResult>(IReadOnlyList<Error>)`: an empty list throws `ArgumentException` (`src/Core/Results/ResultFactory.cs`) (#603 item 54).
- **`03` §2**, the "Default code" bullet: a valid `YafServiceCode` is one segment of `[a-z0-9_]+`, with no dot, as `YAF3004` enforces (Q5; #147 F2).
- **`03` §2**, the analyzer bullet: "its `code` argument" becomes "the `Code` argument of a field initialised by `new ErrorDescriptor(…)`" (#223 item 3). It adds `YAF3005` (error): a catalogue field the generated error registry cannot name, namely a field of a private catalogue or of one inside a generic type, which would be missing from the catalogue (#603 item 35).
- **`03` §2.1**: the registry lists catalogue fields of type `Error` too, each as a descriptor with its message as the template (Q3, option a; #603 item 35).
- **`04` §5** item 5: a middleware that short-circuits a stream query with a failure surfaces as an `InvalidOperationException` naming the error codes. It is thrown when the enumeration reaches the end of the items the pipeline let through, since a stream has no result to carry it (plan 0013, deviation 17; #603 item 53).
- **`05` §9**: under `AddYafPostgres`, EF Core's migration history table is `__ef_migrations_history`, with columns `migration_id` and `product_version`. Changing the name is a breaking change (#603 item 28).
- **`18` §4**: the row "`[Union]` support on `Result`" moves to "Settled elsewhere", citing ADR-0031 and plan 0006 Q3 (#147 F3).

## What T3 changes

In `specs/0013-thin-slice/plan.md`, as on 3a8376d. The keys named here are **plan 0013's** rows.

- Delta: `yaf.request.name` joins the `telemetry` list of the `factory:delta` block (line 164) and the prose list of attributes (line 120) (#603 item 7).
- Row T82 (line 278): `Program.cs` relies on the `public partial class Program` that the Web SDK generates, not on one it declares (#603 item 51).
- The plan-text sub-points of #603 item 53:
  - row T26 (line 205): its metadata-name note, and the words "whatever its accessibility", now that the generator registers what it can name (#536);
  - row T98 (line 197): the publisher holds the concrete `Dispatcher`;
  - row T97 (line 599): type `test` becomes `refactor`;
  - row T100 (line 625): tier `low`, and the dependency T72 → T100;
  - the T47 decision-log row (line 519): its size and test;
  - the T50 row (line 523): its failure mode;
  - row T71: the merged test names `PublicMiddlewareInYaf_IsNoViolation` and `PublicHandlerInYaf_IsAViolation`.
- A decision-log row dated on the day T3 is written. It says that these places now record what merged, and cites this plan.

No other row, no ticket key and no other part of the delta changes. The planner who writes T3 reads the review comments that #603 item 53 cites for the exact wording.

## Test strategy

There are no requirements `R…`. The targets are the sections of `docs/spec/` as amended by T1, and the items of the source issues.

| What must be true | Section / item | Ticket | Level | Test project / check |
|---|---|---|---|---|
| The specification says what M3 built and what this plan adds | `03` §1–2.1, `04` §5, `05` §9, `18` §4; #603 28, 35, 53, 54; #147 F2, F3; #223 3 | T1 | documentation check | T1's verify; the doc reviewer reads it against "What T1 writes" |
| The two skills give correct examples | #147 F1; #469 17 | T2 | documentation check | T2's verify; `sync-references.mjs --check` |
| Plan 0013 records what merged | #603 7, 51, 53 | T3 | documentation check | T3's verify; `validate-instructions.mjs` |
| The analyzers article gives a working fix for `YAF3002` | #223 1, 2 | T4 | documentation check | T4's verify |
| A wrong-shape or duplicate middleware fails when the pipeline is built | `04` §5 guarantee 1 ("never at first use"); #603 1, 2 | T5 | unit | `Application.Tests` |
| A stream ends when the caller stops, whatever token a middleware passes; re-delivery is documented | `04` §5 guarantees 4, 5; #603 3, 4 | T6 | unit | `Application.Tests` |
| The closed middleware types are computed once per request type | `04` §5 ("no reflection per call") | T7 | unit, benchmark evidence | `Application.Tests`; `tests/Benchmarks` |
| A registry without a parameterless constructor throws the documented exception | #603 6, 31 | T8 | unit | `Application.Tests`, `Http.MinimalApis.Tests` |
| The startup checks fail before any other hosted service starts | `04` §5 guarantee 1; #603 11 | T9 | integration (in-process host) | `Application.Tests` |
| The domain event activity test passes under parallel runs | #603 18; #560 | T10 | unit | `Application.Tests` |
| A domain event's handlers run once with two registries | `04` §6; #603 17 | T11 | unit | `Application.Tests` |
| An invalid pattern fails when the rule is built | #603 12 | T12 | unit | `Application.Tests` |
| A removed aggregate is not found again in its scope | `05` §1; #603 16 | T13 | integration (PostgreSQL) | `Persistence.EfCore.PostgreSql.Tests` |
| Typed members on an unmapped base class are converted | `05` §1; #603 20 | T14 | unit (model building) | `Persistence.EfCore.Tests` |
| The texts of the specification translator and the package are accurate | #603 23, 26 | T15 | documentation check | T15's verify |
| `AddYafHttp` registers its services after an app's own mapper; precedence holds in both orders; an undefined kind is 500 | `08` §2; #603 29, 30 | T16 | unit | `Http.Tests` |
| A catalogue field the registry cannot name is reported; `Error` fields are listed | `03` §2–2.1 as amended; #603 35 | T17 | generator | `Analyzers.Tests` |
| An unregistrable event or struct handler fails the registration | `04` §5 guarantee 1; #603 36 | T18 | generator | `Analyzers.Tests` |
| `YAF4001` skips an open generic request base and reports a closed one | #603 37 | T19 | analyzer | `Analyzers.Tests` |
| The helpers refuse input they cannot honour | `15` §3; #603 40, 43, 45 | T20 | unit | `Testing.Tests`, `Testing.Integration.Tests` |
| Only YAF's packages escape the middleware shape rule; the fixture cache follows the image | `15` §4; #603 47, 48 | T21 | unit (architecture rules) | `Testing.Tests` |
| A NuGet `Microsoft.AspNetCore.*` package is not allowed for `YAF.Http` | ADR-0003; #603 42 | T22 | architecture | `Architecture.Tests` |
| The sample's API tests share one host per collection | `15` §3 ("one container and one host per xUnit collection"); #603 41 | T23 | integration (PostgreSQL) | `samples/conference/tests/Catalog/Api.IntegrationTests` |
| `needs-human` comes at the fix-round limit | ADR-0029; #53 | T24 | factory unit | `tests/post-review.test.mjs` |
| A plan branch is not a ticket | #105 | T25 | factory unit | `tests/inflight.test.mjs` |
| No zero or endless waits; the exit comment stays under the limit; arming retries | #469 2–4, 15, 18 | T26 | factory unit | `tests/ratelimit.test.mjs`, `tests/exit-check.test.mjs`, `tests/automerge.test.mjs` |
| A crashed gates run leaves pending statuses; transient errors are retried | #54; #151 | T27 | factory unit | `tests/gates.test.mjs`, `tests/lib.test.mjs` |
| `generated_code = true` is a guard finding | #603 53; #469 16 | T28 | factory unit | `tests/gates.test.mjs` |
| The plan gate sees glob overlap, treats dot files alike and limits the first-cell exemption to Tickets | #469 5–7 | T29 | factory unit | `tests/plan-deps.test.mjs`, `tests/plan-tier.test.mjs`, `tests/plan-refs.test.mjs` |
| Restack and worktree push run only with checked arguments | #469 1 | T30 | factory unit | `tests/worktree-git.test.mjs` |
| The credential helper answers only for github.com | #58 | T31 | script unit | `.github/scripts/tests/factory-token.test.mjs` |
| A review event cannot hide a failed `references` | #151 2 | T32 | throwaway pull request (Q4), workflow run | T32's verify |

**Tests of code that already works** (T16's undefined-kind case, T20's message): a test written for behaviour that already exists passes at once. Its failure is shown by a local break, reverted before the commit, and the pull request names the break and the failure it gave (plans 0008 and 0012).

## Risks and rollback

| Risk | Likelihood | Mitigation | Rollback |
|---|---|---|---|
| Fifteen tier-high tickets wait for the owner | Certain | At most three implementers run (`limits.parallelImplementers`); the low tickets run meanwhile; every tier-high ticket is estimated under 200 lines | — |
| T5 refuses a pipeline an app registers today (the same middleware for commands and for queries) | Low | Nothing is released; `UseDefaults` registers each type once; the message names the type and says to register it once for all requests | Revert T5 |
| T7 changes the hot path of every request | Medium | All dispatcher tests stay; the benchmark is the evidence; the cache key is the request and result type, and middleware still come from the scope | Revert T7 |
| T9 changes the start order of hosted services | Low | The host calls `StartingAsync` on every `IHostedLifecycleService` and rethrows its exceptions before it calls any `StartAsync` (research §1, `Host.StartAsync` of Microsoft.Extensions.Hosting 10.0 and 11.0). A lifecycle service of another library that is registered earlier still runs its own `StartingAsync` first; the checks only read registrations | Revert T9 |
| T10 does not remove all flakiness | Low | The filter by the trace id of a parent activity started by the test excludes every other test's activities; the verify runs the project ten times | Reopen #560 |
| T17 makes a build fail that compiled before (a private catalogue) | Medium | That catalogue's codes were silently missing from `GET /errors` and `errors.approved.txt`; the message says to make the catalogue internal and not generic | Revert T17 |
| T30's narrower allows prompt during an unattended run | Medium | A prompt outside the allow list is the safe failure (`AGENTS.md`, "Unattended runs"); the command lists the script's two forms | Revert T30 |
| T32 waits on the owner twice: for the throwaway test and for the push | Certain | The owner decided both (Q4; `.github/workflows/` needs a person's push); T32 is four lines and blocks no other ticket | — |
| A hand-written `// <auto-generated/>` header still turns the analyzers off for a file without a guard finding | Low | Outside the source lists; for the owner to add to #469 if wanted | — |
| T3 edits a merged plan's Tickets table, which re-runs `factory-tickets.yml` | Medium | `create-tickets.mjs` creates no marker twice and moves no closed issue (plan 0012, Approach) | Revert T3 |

## Verification commands

Git Bash, repository root, on the ticket's branch; `BASE` is `origin/main`.

V1, every ticket: `git diff --name-only $BASE...HEAD` lists only the ticket's touches; `node docs/spec/factory/.github/factory/size.mjs $BASE HEAD` stays at the estimate or below and within 400; `node .github/scripts/sync-references.mjs --check` and `node .github/scripts/validate-instructions.mjs` exit 0.

V2, every code and test ticket, expected 0 warnings, 0 errors, all tests passing (Docker running for the categories Docker and E2E):

    dotnet restore YAF.slnx && dotnet build YAF.slnx -c Release --no-restore && dotnet test --solution YAF.slnx -c Release --no-build

V3, every ticket that changes a factory script, expected all passing with the counts of `$BASE` plus the new tests:

    node --test "docs/spec/factory/.github/factory/tests/*.test.mjs" && node --test ".github/scripts/tests/*.test.mjs"

V4, every ticket that changes a skill, the settings or the command (T2, T30): `node .github/scripts/sync-references.mjs` changes nothing after the commit (the regenerated files are committed).

The whole plan, on `main` after the last ticket: V2; V3; `node docs/spec/factory/.github/factory/plan-check.mjs specs/0016-m3-maintenance/plan.md` exits 0; the latest `ci.yml` and `factory-gates.yml` runs on `main` are green; every item of "Where each open item goes" is closed by its ticket.

## Owner's decisions

The owner answered Q1–Q5 on 2026-12-01, each as recommended (decision log).

| # | Question | Decision |
|---|---|---|
| Q1 | #603 items 1 and 2: a wrong-shape open generic middleware, and the same middleware type registered twice | **Refuse both** with `ArgumentException` while the pipeline is built, also when the two registrations are in different scopes (commands and queries). `PipelineBuilder`'s docs already promise a throw at build, and `04` §5 says "never at first use". With duplicates, an `Insert` would anchor on the first occurrence, which protects nothing when M4's `AuthorizationMiddleware` is added twice (T5) |
| Q2 | #603 item 41: a shared xUnit collection needs a public `[CollectionDefinition]` class, which CA1515 refuses in a test project | **Option (b).** CA1515 is turned off for the sample's `CatalogApiCollection.cs` only, as one section declared under ADR-0034 (the entry in `factory:delta`). T23 is tier medium and needs no label. Each later test project, M4's `YafCollections.Global` suite among them, declares its own file in its own plan |
| Q3 | #603 item 35: catalogue fields of type `Error`, which `YAF3001` accepts (plan 0008, owner's decision 5), are not listed by the error registry | **Option (a).** The registry lists them as descriptors, with their message as the template, and `03` §2.1 says so (T17, T1). Then the catalogue lists every code a client can receive |
| Q4 | #151 item 2: on a `pull_request_review` event `references` is skipped, and a skipped required job counts as success, so a review on a head whose `references` failed might let it merge | **Yes.** `references` (in the kit, `skills-mirror`) runs on review events too (T32). T32 starts only after the owner has run the test and recorded it on #151: a throwaway pull request whose `references` fails, a comment review on it, and whether the merge box turned mergeable. Only the owner can submit that review, because agents are denied review submissions. The owner pushes T32 |
| Q5 | #147 F2: the rule for a valid `YafServiceCode`, which `03` §2 does not state | **Confirmed:** one segment of `[a-z0-9_]+`, with no dot. `YAF3004` already enforces it (`src/Analyzers/ErrorCodes/ErrorCodeAnalyzer.cs`; plan 0006, Q5) and `docs/articles/analyzers.md` documents it. T1 writes it into `03` §2 |

## Research

[research.md](./research.md) records, with sources and versions, the third-party behaviour two tickets rely on:

- §1: the start order of `IHostedLifecycleService` in Microsoft.Extensions.Hosting 10.0 and 11.0 (T9).
- §2: git's URL-scoped credential configuration, the empty-helper reset, the precedence of `GIT_CONFIG_COUNT`, and `git config get --url` (T31).

Everything else relied on is in this repository: the scripts and tests of the factory kit, the generators and analyzers, and the code listed under "Approach". This plan names no library member for T7. Its implementer verifies the dependency-injection members they choose against the version pinned in `Directory.Packages.props`, and names that version in the pull request.

## Decision log

| Date | Decision | Reason | By |
|---|---|---|---|
| 2026-11-30 | **Owner's request:** "whatever makes sense prior to m4 - put it into the plan" | Given to the orchestrator in the owner's own message of 2026-11-30 and relayed to the planner | Human owner, 2026-11-30 |
| 2026-11-30 | Folder `0016-m3-maintenance` | Next free number | Planner |
| 2026-11-30 | Scope: every item the triage marked pre-M4, nothing marked fixed, drop or later | The owner's request; the triage was re-checked at 3a8376d, which is still `origin/main`, and no pre-M4 item was found fixed | Planner |
| 2026-11-30 | Q1–Q5 were put to the owner as recommendations | The owner answers at plan review | Planner |
| 2026-12-01 | **Q1:** the pipeline builder refuses a wrong-shape and a duplicate middleware when the pipeline is built, also across the command and query scopes (T5) | The owner's answer at the plan review of #604, relayed by the orchestrator | Owner, 2026-12-01 |
| 2026-12-01 | **Q2:** option (b), one declared `.editorconfig` section for `CatalogApiCollection.cs` only, under ADR-0034, as in `factory:delta`; T23 is tier medium | As above | Owner, 2026-12-01 |
| 2026-12-01 | **#628, option A:** T23's type and file are named `CatalogApiHost` (`CatalogApiHost.cs`), not `CatalogApiCollection`; T23's Touches, its check and the declared `.editorconfig` path in `factory:delta` follow. The section still turns off CA1515 only, one setting. Q2 above keeps the old name as the owner answered it | CA1711 (`AnalysisMode` All) refuses a type name ending in "Collection", whatever its shape. Option B, adding CA1711 to the declared section, would widen the guard change beyond Q2 (b); option C, keeping the old file name, would break one type per file named after it. The implementer's trial with `CatalogApiHost` passed (7 tests). The owner's choice on 2026-12-01, relayed by the orchestrator on #628 | Owner, 2026-12-01 |
| 2026-12-01 | **#630, option A:** T25 drops the `plan-` exception. The in-flight list reads a branch as a ticket by its listed type and a number without a leading zero, so `spec/0016-x` stays out, and a numbered plan branch such as `docs/603-plan-…` is read as ticket 603 by its name. T25's failing test becomes `inflight_LeadingZeroNumber_IsNotATicket` | A branch named `<type>/<n>-plan-…` can be a real ticket: `docs/608-plan-0013-record` was ticket #608 (T3), and the exception dropped it from a live run. No rule on the name alone can tell the two apart; plan branches named as the skill says (`spec/NNNN-…`) stay out. Option B, checking each issue's `factory` label, costs lines and API calls; option C loses ticket branches. The owner's choice on 2026-12-01, relayed by the orchestrator on #630 | Owner, 2026-12-01 |
| 2026-12-01 | **Q3:** option (a), the error registry lists `Error`-typed catalogue fields, and `03` §2.1 says so (T17, T1) | As above | Owner, 2026-12-01 |
| 2026-12-01 | **#622, option A:** T17 also touches `tests/Testing.Tests/ErrorCatalogAssertTests.cs`, `ResultAssertTests.cs` and `StateMachineAssertTests.cs`, to make their nested catalogues `internal` (one word each, about 3 lines). The codes stay distinct, such as `tests.result_assert_tests.session_full`. T17's estimate rises from 140 to 145, as measured (139 plus about 3) | T17's `YAF3005` correctly reports those private nested catalogues: 7 errors fail the solution build. Making them internal is what the new rule asks of any catalogue; the diagnostic is not suppressed. Option B, a separate ticket first, adds a pull request for three words. The owner's choice on 2026-12-01, relayed by the orchestrator on #622 | Owner, 2026-12-01 |
| 2026-12-01 | **Q4:** yes, `references` runs on review events (T32). T32 waits until the owner has run the throwaway-pull-request test of a skipped `references` check on a review event | As above | Owner, 2026-12-01 |
| 2026-12-01 | **Q5:** confirmed, a valid `YafServiceCode` is one segment of `[a-z0-9_]+`, with no dot (T1) | As above | Owner, 2026-12-01 |
| 2026-12-01 | T31 checks the helper's scope with `git config get --url=<URL> credential.helper`, not `--get-urlmatch` | The git-config manual of 2.56.1 lists `--get-urlmatch` as a deprecated mode replaced by `git config get --url=` (research §2); the repository's machines run git 2.55 | Planner |
| 2026-11-30 | The flaky test is fixed in its own test-only ticket (T10), by filtering on the trace id of a parent activity the test starts | A fix in the test itself; no skip (hard rule 1); T11 then adds its test to the same file | Planner |
| 2026-11-30 | T7's cache lives in an instance held by `ApplicationRegistrations`, not in a static class | Hard rule 7 (no static mutable state) | Planner |
| 2026-11-30 | T18 makes a struct handler fail the registration, like an unnameable one | A struct cannot satisfy the `AddScoped` class constraint, so today the generated code does not compile; one rule for every handler the registry cannot register | Planner |
| 2026-12-01 | **#623, option A:** T18 also touches `tests/Application.Tests/Contracts/RequestContractTests.cs`, to make its private helper `AnyDomainEventHandler` nameable (about 2 lines, with the change at line 37 that CA1859 then asks for). T18's estimate rises from 55 to 110, as measured (107 plus about 2) | T18's rule correctly refuses that private helper, which fails `RegistrationTests.AddHandlersFrom_ReadsTheAssemblysRegistry`. Option B, narrowing the rule for interface events, was arbitrary and would leave the silent omission in place. The owner's choice on 2026-12-01, relayed by the orchestrator on #623 | Owner, 2026-12-01 |
| 2026-11-30 | T22 tolerates a runtime-specific target in `deps.json` by choosing the target without a `/` | The `Single()` on `targets` (#603 item 42) fails when a runtime identifier is set | Planner |
| 2026-11-30 | T30 narrows `git rebase *` and the orchestrator's `git -C * push *`, and leaves the implementer's `git push *` | The two allows the triage names; changing the implementer's push needs its own check (alternatives) | Planner |
| 2026-11-30 | #469 item 2: only the retry is planned (T26); a separate identity for automerge is not | An identity is the owner's security call (#469) | Planner |
| 2026-11-30 | Not planned: ADR-0031's acceptance (#147), the local reviewer reading the pull request body (#105), and the later items of #603 and #469 | Owner decisions or later milestones (triage) | Planner |
| 2026-11-30 | The `T<n>` keys in "What T3 changes" are plan 0013's | `plan-check.mjs` notes them as keys this plan does not have, or as citations of its own keys; the section says whose they are | Planner |

## Deviations from the specification

None. T1 amends the specification before the tickets that follow it: T17 waits for T1.

## Tickets

T1–T6, T8–T10, T12–T16, T18–T26 and T30–T31 can start at once; at most three implementers run at the same time. T7 follows T6 (`Dispatcher.cs`). T11 follows T10 (`DomainEventPublisherTests.cs`). T17 follows T1 (the specification names `YAF3005`) and T4 (`analyzers.md`). T27 follows T26, because its retry builds on T26's waits. T28 follows T27 (`tests/gates.test.mjs`), and T29 follows T27 (`lib.mjs`). **T32 has a precondition outside the table: it starts only after the owner has run the throwaway-pull-request test of Q4 and recorded it on #151.** Every tier-high ticket waits for the owner's approving review; T1 and T2 are code-owned. **T32 changes `.github/workflows/`: its implementer commits without pushing, and the owner pushes it** (`yaf-orchestrating-work` rule 17). T3 is written by a planner, not an implementer, since it edits a plan.

| Key | Title | Type | Area | Requirements | Depends on | Touches | Tier | Size | Failing test first | Verify |
|---|---|---|---|---|---|---|---|---|---|---|
| T1 | docs(specs): add the sentences M3 owes the specification | docs | specs | "What T1 writes"; #603 items 28, 35, 53 (deviation 17), 54; #147 F2 (Q5), F3; #223 item 3; Q3 | — | `docs/spec/spec/03-results-and-errors.md`, `docs/spec/spec/04-application.md`, `docs/spec/spec/05-persistence.md`, `docs/spec/spec/18-build-plan.md` | high | 16 | `grep -c "0016-m3-maintenance" docs/spec/spec/03-results-and-errors.md docs/spec/spec/04-application.md docs/spec/spec/05-persistence.md docs/spec/spec/18-build-plan.md` prints 0 for each, and `grep -c "__ef_migrations_history" docs/spec/spec/05-persistence.md` prints 0 | `d=docs/spec/spec; test "$(grep -l "0016-m3-maintenance" $d/03-results-and-errors.md $d/04-application.md $d/05-persistence.md $d/18-build-plan.md \| wc -l)" = 4 && grep -q "__ef_migrations_history" $d/05-persistence.md && grep -q "YAF3005" $d/03-results-and-errors.md && grep -q "InvalidOperationException" $d/04-application.md && ! grep -q "^. .\[Union\]. support" $d/18-build-plan.md && grep "^Settled elsewhere" $d/18-build-plan.md \| grep -q "Union" && grep "^Settled elsewhere" $d/18-build-plan.md \| grep -q "ADR-0031"` exits 0 (an amendment note in each of the four files; no `[Union]` row left in the table of §4; the "Settled elsewhere" sentence names it and ADR-0031); V1 |
| T2 | docs(agents): correct two misleading skill examples | docs | agents | #147 F1 (`03` §1, ADR-0031: `[Union]` converts from an interface type); #469 item 17 (the template's eight delta keys) | — | `docs/spec/agents/skills/yaf-results-and-errors/SKILL.md`, `docs/spec/agents/skills/yaf-writing-plans/SKILL.md` | high | 6 | `grep -c "C# defines no implicit conversion from an interface type" docs/spec/agents/skills/yaf-results-and-errors/SKILL.md` prints 1, and `grep -c '"editorconfig"' docs/spec/agents/skills/yaf-writing-plans/SKILL.md` prints 0 | `! grep -q "C# defines no implicit conversion from an interface type" docs/spec/agents/skills/yaf-results-and-errors/SKILL.md && grep -q '"editorconfig": \[\]' docs/spec/agents/skills/yaf-writing-plans/SKILL.md` exits 0; V4; V1 |
| T3 | docs(specs): bring plan 0013's record in step with what merged | docs | specs | #603 items 7, 51, 53 (plan text); `yaf-writing-plans` rule 12; "What T3 changes" | — | `specs/0013-thin-slice/plan.md` | low | 30 | `grep -c '"yaf.request.name"' specs/0013-thin-slice/plan.md` prints 0, and `grep -c "0016-m3-maintenance" specs/0013-thin-slice/plan.md` prints 0 | `p=specs/0013-thin-slice/plan.md; grep -q '"yaf.request.name"' $p && grep -q "PublicMiddlewareInYaf_IsNoViolation" $p && grep -q "0016-m3-maintenance" $p && grep -qi "Web SDK" $p` exits 0; `node docs/spec/factory/.github/factory/plan-check.mjs specs/0013-thin-slice/plan.md` reports no new problem; `node .github/scripts/validate-instructions.mjs` exits 0; V1 |
| T4 | docs: give the fix for a duplicate code of a descriptor created with new | docs | docs | #223 items 1, 2 (`ErrorDescriptor(string Code, …)`) | — | `docs/articles/analyzers.md` | low | 6 | `grep -c ".code. argument" docs/articles/analyzers.md` prints 3 (lines 73, 101 and 105 spell the parameter in lower case), and the `YAF3002` "How to fix it" (line 76) offers no change of the `Code` argument | `f=docs/articles/analyzers.md; ! grep -q ".code. argument" $f && test "$(grep -c ".Code. argument" $f)" -ge 4` exits 0 (lines 73, 76, 101, 105); V1 |
| T5 | fix(application): refuse wrong-shape and duplicate middleware when the pipeline is built | fix | application | `04` §5 guarantee 1; #603 items 1, 2 (Q1), 53 (the remark of `TelemetryMiddleware{TRequest,TResult}` that names the exception boundary as the logger) | — | `src/Application/Pipeline/PipelineBuilder.cs`, `src/Application/Pipeline/TelemetryMiddleware{TRequest,TResult}.cs`, `tests/Application.Tests/Pipeline/PipelineBuilderTests.cs` | low | 50 | `PipelineBuilderTests.Use_OpenGenericWithOneTypeParameter_Throws` (`OneParameterMiddleware<TRequest> : IRequestMiddleware<TRequest, Result>`) — fails: accepted, then throws per request. Also `Use_OpenGenericWithSwappedTypeParameters_Throws`, `Use_SameMiddlewareTwice_Throws`, `ForQueries_MiddlewareAlreadyRegisteredForCommands_Throws` | `dotnet test --project tests/Application.Tests -c Release` → passes; `! grep -q "exception boundary inside this step logs it" "src/Application/Pipeline/TelemetryMiddleware{TRequest,TResult}.cs"` exits 0; V2; V1 |
| T6 | fix(application): end a stream when a middleware passes no cancellation token | fix | application | `04` §5 guarantees 4, 5; #603 items 3, 4, 13 | — | `src/Application/Registration/Dispatcher.cs`, `src/Application/Registration/IRequestRunner.cs`, `tests/Application.Tests/Dispatching/StreamTests.cs`, `tests/Application.Tests/Dispatching/DispatchFixtures.cs` | low | 45 | `StreamTests.Stream_MiddlewarePassesNoToken_CallerStopsAfterTheFirstItem_Completes` (a middleware calls `next(CancellationToken.None)`; the caller breaks after one item; disposal completes within 5 s) — fails: hangs on `demand.WaitAsync`. The remarks of `IRequestRunner.StreamAsync` say that a middleware that calls `next` again re-delivers the items; the three unused `PingQuery` registrations of `DispatchFixtures` go | `dotnet test --project tests/Application.Tests -c Release` → passes; `grep -q "again" src/Application/Registration/IRequestRunner.cs` exits 0; V2; V1 |
| T7 | perf(application): resolve the middleware types once per request type | perf | application | `04` §5 ("No reflection per call"; the allocation goal); #603 item 5; Approach, "Caching without static state" | T6 | `src/Application/Registration/Dispatcher.cs`, `src/Application/Registration/ApplicationRegistrations.cs`, `src/Application/Registration/MiddlewareCache.cs`, `tests/Application.Tests/Dispatching/MiddlewareCacheTests.cs` | low | 75 | `MiddlewareCacheTests.StepsFor_SameRequestTypeTwice_ReturnsTheSameSteps` and `StepsFor_CommandAndQuery_ApplyTheirScopes` — fail to compile: `MiddlewareCache` does not exist. The dispatcher tests keep passing | `dotnet test --project tests/Application.Tests -c Release` → passes; `! grep -q "MakeGenericType" src/Application/Registration/Dispatcher.cs` exits 0; `dotnet run --project tests/Benchmarks -c Release -- --filter "*Dispatcher*"` before and after, numbers in the pull request; V2; V1 |
| T8 | fix: throw the documented exception for a registry without a parameterless constructor | fix | application | #603 items 6 (F1 and the Nit), 31 | — | `src/Application/YafApplicationBuilder.cs`, `tests/Application.Tests/Registration/RegistrationTests.cs`, `src/Http.MinimalApis/EndpointRouteBuilderExtensions.cs`, `tests/Http.MinimalApis.Tests/Endpoints/MapEndpointsTests.cs` | low | 45 | `RegistrationTests.CreateRegistry_NoParameterlessConstructor_ThrowsInvalidOperationException` and `MapEndpointsTests.CreateRegistry_NoParameterlessConstructor_ThrowsInvalidOperationException`, through the internal step that creates the registry from the attribute's type — fail: `MissingMethodException`. Also `RegistrationTests.AddHandlersFrom_SameAssemblyTwice_CreatesTheRegistryOnce` (the assembly is checked before the registry is created) | `dotnet test --project tests/Application.Tests -c Release` and `dotnet test --project tests/Http.MinimalApis.Tests -c Release` → pass; V2; V1 |
| T9 | fix(application): run the startup checks before other hosted services | fix | application | `04` §5 guarantee 1 ("at startup"); #603 item 11 | — | `src/Application/Registration/HandlerStartupCheck.cs`, `src/Application/Errors/ErrorCatalogStartupCheck.cs`, `tests/Application.Tests/Registration/StartupCheckOrderTests.cs` | low | 50 | `StartupCheckOrderTests.Start_DuplicateHandler_FailsBeforeAnEarlierHostedServiceStarts` (a hosted service registered before `AddYafApplication` records its start; two registries handle one request) — fails: the earlier service starts first. Also `Start_DuplicateErrorCode_FailsBeforeAnEarlierHostedServiceStarts`. Both checks implement `IHostedLifecycleService` and check in `StartingAsync` | `dotnet test --project tests/Application.Tests -c Release` → passes; V2; V1 |
| T10 | test(application): isolate the domain event activity test from parallel publishers | test | application | #603 item 18; #560; hard rule 1 (no skip) | — | `tests/Application.Tests/UnitOfWork/DomainEventPublisherTests.cs` | low | 10 | Check first: `grep -c "TraceId" tests/Application.Tests/UnitOfWork/DomainEventPublisherTests.cs` prints 0. The test starts a parent `Activity` itself and keeps only the activities of its trace id; its name and assertions stay | `grep -q "TraceId" tests/Application.Tests/UnitOfWork/DomainEventPublisherTests.cs && ! grep -qE "Skip\|Explicit" tests/Application.Tests/UnitOfWork/DomainEventPublisherTests.cs` exits 0; `for i in 1 2 3 4 5 6 7 8 9 10; do dotnet test --project tests/Application.Tests -c Release --no-build \|\| exit 1; done` exits 0; V2; V1 |
| T11 | fix(application): publish each domain event through one registry only | fix | application | `04` §6 (handlers run once, in registration order); #603 item 17 | T10 | `src/Application/UnitOfWork/DomainEventPublisher.cs`, `tests/Application.Tests/UnitOfWork/DomainEventPublisherTests.cs`, `tests/Application.Tests/UnitOfWork/DomainEventPublisherFixtures.cs` | low | 40 | `DomainEventPublisherTests.Publish_TwoRegistriesHandleTheEvent_RunsEachHandlerOnce` (two hand-built registries in the fixtures handle `SessionScheduled`) — fails: each handler runs twice | `dotnet test --project tests/Application.Tests -c Release` → passes; V2; V1 |
| T12 | fix(application): parse a validation pattern when the rule is built | fix | application | #603 item 12 (`Matches`); the nested null path stays documented (#496) | — | `src/Application/Validation/RuleBuilder{T,TProperty}.cs`, `tests/Application.Tests/Validation/ValidatorTests.cs` | low | 15 | `ValidatorTests.Matches_InvalidPattern_ThrowsWhenTheRuleIsBuilt` (`"[a-"`) — fails: no exception until a value is validated. `Matches` builds one `Regex` with the culture-invariant option and the one-second timeout, and documents the `ArgumentException` | `dotnet test --project tests/Application.Tests -c Release` → passes; V2; V1 |
| T13 | fix(persistence): find no aggregate after removing it in the same scope | fix | persistence | `05` §1 (repository); #603 item 16 | — | `src/Persistence.EfCore/AggregateRepository{TAggregate,TId,TData,TMemento}.cs`, `tests/Persistence.EfCore.PostgreSql.Tests/Repositories/AggregateRepositoryTests.cs` | low | 30 | `AggregateRepositoryTests.Find_AfterRemoveInTheSameScope_ReturnsNull` — fails: the tracked `Deleted` data object is loaded again and the aggregate returned | `dotnet test --project tests/Persistence.EfCore.PostgreSql.Tests -c Release` (Docker) → passes; V2; V1 |
| T14 | fix(persistence): convert typed members declared on a base class of a data class | fix | persistence | `05` §1 (typed ids, smart enumerations, `Money`, `Period`, `DateRange`); #603 item 20 | — | `src/Persistence.EfCore/Conventions/TypedMemberConventions.cs`, `src/Persistence.EfCore/YafDbContext.cs`, `tests/Persistence.EfCore.Tests/Conventions/` | low | 60 | `ConventionTests.TypedIdOnUnmappedBaseClass_HasTheConverter` and `MoneyOnUnmappedBaseClass_IsAComplexProperty` (a data class derives from an abstract class, not an entity, that declares them; the base class may live in another assembly) — fail: `DeclaredOnly` skips them. The remarks of `YafDbContext.ConfigureConventions` say which assemblies are scanned | `dotnet test --project tests/Persistence.EfCore.Tests -c Release` → passes; V2; V1 |
| T15 | docs(persistence): correct three stale texts | docs | persistence | #603 items 23 (the member check is by public property, not by the EF model), 26 | — | `src/Persistence.EfCore/Specifications/SpecificationTranslator.cs`, `src/Persistence.EfCore/Persistence.EfCore.csproj`, `tests/Persistence.EfCore.Tests/PersistenceAssemblyTests.cs` | low | 8 | `grep -c "not a mapped property" src/Persistence.EfCore/Specifications/SpecificationTranslator.cs` prints 2; `grep -c "Empty until" src/Persistence.EfCore/Persistence.EfCore.csproj` prints 1; `grep -c "has no type yet" tests/Persistence.EfCore.Tests/PersistenceAssemblyTests.cs` prints 1 | `! grep -q "mapped property" src/Persistence.EfCore/Specifications/SpecificationTranslator.cs && ! grep -q "Empty until" src/Persistence.EfCore/Persistence.EfCore.csproj && ! grep -q "has no type yet" tests/Persistence.EfCore.Tests/PersistenceAssemblyTests.cs` exits 0; `dotnet test --project tests/Persistence.EfCore.Tests -c Release` → passes; V2; V1 |
| T16 | fix(http): register the HTTP services once by a marker of their own | fix | http | `08` §2 (precedence); #603 items 29, 30; the marker of #535 | — | `src/Http/YafHttpExtensions.cs`, `tests/Http.Tests/ProblemDetails/ProblemDetailsMapperTests.cs` | low | 55 | `ProblemDetailsMapperTests.AddYafHttp_AppMapperRegisteredFirst_StillRegistersTheHttpServices` (the app's mapper stays; options, the exception handler and the JSON options are registered) — fails: returns early. Also every precedence case in the reverse order, and `Map_UndefinedKind_Returns500`, shown failing by a local break of the fail-closed branch, reverted | `dotnet test --project tests/Http.Tests -c Release` → passes; `! grep -q "ServiceType == typeof(IProblemDetailsMapper)" src/Http/YafHttpExtensions.cs` exits 0; V2; V1 |
| T17 | feat(analyzers): report catalogue fields the error registry cannot list | feat | analyzers | `03` §2–2.1 as amended by T1 (`YAF3005`; `Error` fields, Q3); #603 item 35; `01` §2.1 (numbering) | T1, T4 | `src/Analyzers/ErrorCodes/ErrorRegistryGenerator.cs`, `src/Analyzers/AnalyzerReleases.Unshipped.md`, `tests/Analyzers.Tests/ErrorCodes/ErrorRegistryGeneratorTests.cs`, `docs/articles/analyzers.md`, `tests/Testing.Tests/ErrorCatalogAssertTests.cs`, `tests/Testing.Tests/ResultAssertTests.cs`, `tests/Testing.Tests/StateMachineAssertTests.cs` | high | 145 | `ErrorRegistryGeneratorTests.PrivateCatalogueField_ReportsYAF3005` and `CatalogueFieldInGenericType_ReportsYAF3005` — fail: the field is left out silently. Also `ErrorTypedCatalogueField_IsListed` — fails: not in the registry | `dotnet test --project tests/Analyzers.Tests -c Release` → passes; `grep -q "^YAF3005 . YAF.Errors . Error" src/Analyzers/AnalyzerReleases.Unshipped.md && grep -q "YAF3005" docs/articles/analyzers.md` exits 0; V2; V1 |
| T18 | fix(analyzers): fail the registration for handlers the registry cannot register | fix | analyzers | `04` §5 guarantee 1; #603 item 36 (validators already fail closed) | — | `src/Analyzers/Handlers/HandlerRegistryGenerator.cs`, `tests/Analyzers.Tests/Handlers/HandlerRegistryGeneratorTests.cs`, `tests/Application.Tests/Contracts/RequestContractTests.cs` | high | 110 | `HandlerRegistryGeneratorTests.UnnameableEventHandler_RegistrationThrowsNamingIt` — fails: the handler is left out silently. Also `StructHandler_RegistrationThrowsNamingIt` — fails: the generated `AddScoped` does not compile | `dotnet test --project tests/Analyzers.Tests -c Release` → passes; V2; V1 |
| T19 | fix(analyzers): skip open generic request bases in YAF4001 | fix | analyzers | #603 item 37 | — | `src/Analyzers/Handlers/RequestResultAnalyzer.cs`, `tests/Analyzers.Tests/Handlers/RequestResultTests.cs` | high | 20 | `RequestResultTests.OpenGenericRequestBase_ReportsNothing` (`AuditedQuery<T> : IQuery<T>`) — fails: `YAF4001` is reported. `ClosedRequestOverOpenBase_NonResult_ReportsYAF4001` still passes | `dotnet test --project tests/Analyzers.Tests -c Release` → passes; V2; V1 |
| T20 | fix(testing): refuse input the test helpers cannot honour | fix | testing | `15` §3; #603 items 40 (PostgreSQL truncates names at 63 bytes), 43, 45 | — | `src/Testing.Integration/YafPostgreSqlFixture.cs`, `tests/Testing.Integration.Tests/PostgreSqlFixtureTests.cs`, `src/Testing/SyntheticData.cs`, `tests/Testing.Tests/SyntheticDataTests.cs`, `src/Testing/Mementos/MementoValueFiller.cs`, `tests/Testing.Tests/Mementos/MementoValueFillerTests.cs` | low | 50 | `PostgreSqlFixtureTests.CreateDatabase_NameOver63Bytes_Throws`; `SyntheticDataTests.Email_BlankRole_Throws`, `Name_BlankRole_Throws`; `MementoValueFillerTests.Fill_ByteMembersBeyond255_Wraps` (an `OverflowException` today) — all fail. Also `Unfillable_GenericType_ReadableName` (`IList<string>`, not `` IList`1 ``) | `dotnet test --project tests/Testing.Tests -c Release` and `dotnet test --project tests/Testing.Integration.Tests -c Release` → pass; V2; V1 |
| T21 | fix(testing): exempt only YAF's own packages from the middleware shape rule | fix | testing | `15` §4; plan 0013 deviation 20; #603 items 48, 47 (the cache key of the fixture assemblies these tests compile) | — | `src/Testing/Architecture/ShapeRules.cs`, `tests/Testing.Tests/Architecture/YafArchitectureShapeTests.cs`, `tests/Testing.Tests/Architecture/FixtureAssemblies.cs` | low | 30 | `YafArchitectureShapeTests.PublicMiddlewareInAppAssemblyNamedYafDot_IsAViolation` (assembly `YAF.Contoso`) — fails: exempt by the `YAF.` prefix. `PublicMiddlewareInYaf_IsNoViolation` still passes. `FixtureAssemblies` adds a format-version constant to its hash parts | `dotnet test --project tests/Testing.Tests -c Release` → passes; V2; V1 |
| T22 | test: allow only shared-framework ASP.NET Core assemblies for the HTTP packages | test | architecture | ADR-0003 (new dependency needs an ADR); #603 item 42 | — | `tests/Architecture.Tests/DependencyTests.cs` | high | 25 | `DependencyTests.HttpDependencies_AspNetCoreNuGetPackage_IsRefused` (the predicate given `Microsoft.AspNetCore.Authentication.JwtBearer` as a `deps.json` package) — fails: allowed by the prefix. `DeclaredDependencies` chooses the target without a runtime identifier instead of `Single()` | `dotnet test --project tests/Architecture.Tests -c Release` → passes; V2; V1 |
| T23 | test(sample): share one Catalog API host per test collection | test | sample | `15` §3 (one host per collection, own tenant per test); #603 item 41; Q2 (b); ADR-0034 (the declared section) | — | `.editorconfig`, `samples/conference/tests/Catalog/Api.IntegrationTests/CatalogApiHost.cs`, `samples/conference/tests/Catalog/Api.IntegrationTests/Sessions/SessionEndpointsTests.cs`, `docs/articles/http-minimal-apis.md` | medium | 50 | Check first: `CatalogApiHost.cs` (a public `[CollectionDefinition]` class `CatalogApiHost`, the host and its own collection fixture; no name ending in "Collection", which CA1711 refuses) fails the build with CA1515 until its declared section is added. Then `SessionEndpointsTests` takes the shared host and a new tenant and user per test; its three tests keep their names and the regions `start-app`, `create-then-get`, `not-found` stay | `grep -qF "[samples/conference/tests/Catalog/Api.IntegrationTests/CatalogApiHost.cs]" .editorconfig && test "$(git diff $BASE -- .editorconfig \| grep -c '^+[^+#]')" = 2` exits 0 (the header and the one setting); `dotnet test --project samples/conference/tests/Catalog/Api.IntegrationTests -c Release` (Docker) → passes; V2; V1 |
| T24 | ci: apply needs-human at the fix-round limit | ci | factory | ADR-0029 (two fix rounds); #53; `inflight.mjs` `nextAction` | — | `docs/spec/factory/.github/factory/post-review.mjs`, `docs/spec/factory/.github/factory/tests/post-review.test.mjs` | high | 12 | `postReview_ThirdFailedReviewWithTwoFixRounds_AppliesNeedsHuman` — fails: the label comes only on the fourth | `grep -q "rounds > policy.limits.fixRounds)" docs/spec/factory/.github/factory/post-review.mjs` exits 0; V3; V1 |
| T25 | ci: read only ticket branches as tickets in the in-flight list | ci | factory | #105 (kit 1); branch names of `yaf-commits-and-pull-requests` | — | `docs/spec/factory/.github/factory/inflight.mjs`, `docs/spec/factory/.github/factory/tests/inflight.test.mjs` | high | 12 | `inflight_LeadingZeroNumber_IsNotATicket` (`spec/0016-x` keeps its number out: a leading zero, and `spec` is no ticket type) — fails: `spec/0016-x` reads as issue 16. `feat/123-x` still reads as 123, and `docs/603-plan-0016-x` as 603 | V3; V1 |
| T26 | ci: keep the kit scripts from spinning, hanging or overrunning | ci | factory | #469 items 2 (retry only), 3, 4, 15, 18 | — | `docs/spec/factory/.github/factory/ratelimit.mjs`, `docs/spec/factory/.github/factory/automerge.mjs`, `docs/spec/factory/.github/factory/exit-check.mjs`, `docs/spec/factory/.github/factory/project.mjs`, `docs/spec/factory/.github/factory/tests/ratelimit.test.mjs`, `docs/spec/factory/.github/factory/tests/exit-check.test.mjs`, `docs/spec/factory/.github/factory/tests/automerge.test.mjs` | high | 110 | `waitFor_RetryAfterZero_WaitsAtLeastASecond`, `waitFor_RetryAfterNotANumber_BacksOff`, `withRetry_CountsElapsedTimeWithNow`; `exitCheck_LongOutputs_CommentStaysUnder60000Characters` (with a mark where it was cut), `exitCheck_CommandOverItsTimeout_IsReportedAsTimedOut`; `automerge_ArmRateLimitedOnce_RetriesAndArms` — all fail. The unused copy in `exit-check.test.mjs` goes; `project.mjs` documents that its throttle options apply on first use only | V3; V1 |
| T27 | ci: leave no stale gate status after a crashed gates run | ci | factory | #54; #151 (comment of 2026-11-24 20:07); `withRetry` of T26 | T26 | `docs/spec/factory/.github/factory/gates.mjs`, `docs/spec/factory/.github/factory/lib.mjs`, `docs/spec/factory/.github/factory/tests/gates.test.mjs`, `docs/spec/factory/.github/factory/tests/lib.test.mjs` | high | 110 | `gates_Start_PostsPendingForEveryGateContext` (the seven contexts on the head before any check runs); `statusBody_Pending_IsAccepted`; `api_ServerErrorOnce_Retries`, `api_EmptyOrInvalidJsonOnce_Retries`, `api_NotFound_DoesNotRetry` — fail: nothing is posted first and `api()` does not retry | V3; V1 |
| T28 | ci: report generated_code settings as a guard change | ci | factory | #603 item 53 (`.editorconfig` `[**/Migrations/*.cs] generated_code = true`); #469 item 16; ADR-0026 | T27 | `docs/spec/factory/.github/factory/guards.mjs`, `docs/spec/factory/.github/factory/tests/gates.test.mjs` | high | 25 | `findGuardChanges_GeneratedCodeTrueAdded_IsAFinding` — fails: no pattern. The test `declaredGuardFiles_DeclarationOnlyInTheHeadPlan_IsNone` derives its `declaredFiles` from `declaredGuardFiles` instead of `[]` by hand | V3; V1 |
| T29 | ci: close three gaps in the plan gate's checks | ci | factory | #469 items 5, 6, 7; ADR-0029 (parallel tickets touch disjoint files) | T27 | `docs/spec/factory/.github/factory/plan-deps.mjs`, `docs/spec/factory/.github/factory/plan-tier.mjs`, `docs/spec/factory/.github/factory/plan-refs.mjs`, `docs/spec/factory/.github/factory/lib.mjs`, `docs/spec/factory/.github/factory/tests/plan-deps.test.mjs`, `docs/spec/factory/.github/factory/tests/plan-tier.test.mjs`, `docs/spec/factory/.github/factory/tests/plan-refs.test.mjs` | high | 60 | `overlaps_GlobAndFolderWithACommonPrefix_Overlap`, `overlaps_TwoGlobsWithACommonPrefix_Overlap`, `overlaps_DotFileIsAFile` (`.editorconfig` against `.editorconfig/x`, one shared `isFolder` in `lib.mjs`), `planRefs_FirstCellOfAnotherTable_IsACitation` — fail | `node docs/spec/factory/.github/factory/plan-check.mjs specs/0016-m3-maintenance/plan.md` exits 0; V3; V1 |
| T30 | ci: restack and push worktrees through a validating script | ci | factory | #469 item 1; `yaf-orchestrating-work` (rows `restack`, `push-owed`); `AGENTS.md`, "Unattended runs" | — | `docs/spec/factory/.github/factory/worktree-git.mjs`, `docs/spec/factory/.github/factory/tests/worktree-git.test.mjs`, `docs/spec/factory/.claude/settings.json`, `.claude/settings.json`, `docs/spec/factory/.claude/commands/factory-run.md`, `.claude/commands/factory-run.md`, `docs/spec/agents/skills/yaf-orchestrating-work/SKILL.md` | high | 190 | In the new `tests/worktree-git.test.mjs`: `restack_WorktreeNotListed_Refuses`, `restack_OntoNotFortyHex_Refuses`, `restack_BranchNotATicketBranch_Refuses`, `restack_Conflict_AbortsAndExits1`, `push_ExtraArgument_Refuses` (`-c`, `--receive-pack`, `--force`) — fail: the module does not exist. The allows `git rebase *` and `git -C * push *` (Bash and PowerShell) are replaced by `git rebase origin/main` and the script's two forms | `! grep -qE '"(Bash\|PowerShell)\(git rebase \*\)"' docs/spec/factory/.claude/settings.json && ! grep -q -- "-- git -C \* push \*" docs/spec/factory/.claude/settings.json && grep -q "worktree-git.mjs restack" docs/spec/factory/.claude/commands/factory-run.md` exits 0; V3; V4; V1 |
| T31 | ci: answer only github.com with the token helper's git credential | ci | factory | #58; `AGENTS.md`, "What the setup does not give" | — | `.github/scripts/factory-token.mjs`, `.github/scripts/tests/factory-token.test.mjs`, `AGENTS.md` | high | 25 | `childEnv_CredentialHelper_IsScopedToGitHubCom` (both `GIT_CONFIG_KEY_0` and `_1` are `credential.https://github.com.helper`) — fails: `credential.helper` | `! grep -q "answers any host (#58)" AGENTS.md` exits 0; under the helper's environment, `git config get --all --url=https://example.com credential.helper` lists none of its entries and `git config get --all --url=https://github.com credential.helper` lists the empty reset and the token helper (research §2; output in the pull request); V3; V1 |
| T32 | ci: run the references check on review events | ci | factory | #151 item 2; Q4 (owner, 2026-12-01). **Precondition:** the owner has run the throwaway-pull-request test of a skipped `references` check on a review event and recorded it on #151; `AGENTS.md`, "What waits for the owner" | — | `.github/workflows/factory-gates.yml`, `docs/spec/factory/.github/workflows/factory-gates.yml` | high | 4 | The owner's throwaway pull request with a failing `references`, after a comment review, turns mergeable (recorded on #151 before the ticket starts) | `! grep -A2 "^  references:" .github/workflows/factory-gates.yml \| grep -q "if: github.event_name == 'pull_request'" && ! grep -A2 "^  skills-mirror:" docs/spec/factory/.github/workflows/factory-gates.yml \| grep -q "if: github.event_name == 'pull_request'"` exits 0; after **the owner's push**, a comment review on the throwaway pull request leaves `references` failed; V1 |

## Closing summary

| Issue | Items and tickets | Close after this plan? |
|---|---|---|
| #603 | 1, 2 → T5; 3, 4, 13 → T6; 5 → T7; 6, 31 → T8; 7, 51 → T3; 11 → T9; 12 → T12; 16 → T13; 17 → T11; 18 → T10; 20 → T14; 23, 26 → T15; 28, 54 → T1; 29, 30 → T16; 35 → T1, T17; 36 → T18; 37 → T19; 40, 43, 45 → T20; 41 → T23; 42 → T22; 47, 48 → T21; 53 → T1, T3, T5, T28. Fixed before this plan: 15, 52, 56, 57. Dropped by the triage: 33, 44, 55, 58, 59 | **No.** 17 later items stay: M4 21, 22, 24, 34; M5 8, 9; M9 32, 39; M15 14, 25, 27, 46, 50; the owner's 10, 19, 38, 49. Close it once the owner has moved them into the plans of those milestones or into issues of their own |
| #469 | 1 → T30; 2 (retry), 3, 4, 15, 18 → T26; 5, 6, 7 → T29; 16 → T28; 17 → T2. Dropped by the triage: 19, 20 | **No.** 7 later items stay: 8, 9, 10, 13 (owner), 11, 12 (M14), 14 (M4's plan); also the second half of item 2, a separate identity for automerge |
| #53 | `needs-human` one round late → T24 | Yes |
| #54 | crashed gates run → T27 | Yes |
| #58 | unscoped credential helper → T31 | Yes |
| #105 | kit 1 → T25; the rest dropped or fixed by the triage | **No.** The local reviewer cannot read the pull request body (comment 1, also #76 item 7); the owner may move it to an issue of its own and close #105 |
| #147 | F1 → T2; F2 → T1 (Q5); F3 → T1 | Yes, once the owner accepts ADR-0031 or moves that to its own issue |
| #151 | item 2 → T32 (Q4); comment of 2026-11-24 20:07 → T27; items 1 and 3 and the other comments fixed by #273 and #285 | Yes, after T32 merges |
| #223 | 1, 2 → T4; 3 → T1; 4, 5 dropped by the triage | Yes |
