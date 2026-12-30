# 0041 — Follow-ups of M9, first part: plan

**Spec** `specs/0000-framework/` (here `docs/spec/`): `04` §3 and §6, `05` §3 and §5, `06` §5, `07` §3, `08` §1–3, §6 and §7 items 1 and 6, `09` §3, `12` §1, `15` §5; ADR-0029. Source: follow-up issue #2261 of plan `specs/0038-m9-http-breadth/plan.md` (epic #2122) with the owner's triage of 2026-12-30. No `spec.md`: this is work of the initial build (`specs/AGENTS.md` rule 2) · **Status** Draft · **Model** Opus, chosen by the owner on 2026-12-30

## Approach

#2261 collects what the reviews of plan 0038 left below Major. The owner's triage of 2026-12-30 puts every item under "Correctness", "Tests missing" and "Articles and docs" in this plan, to run before plans 0039 and 0040, as plans 0034 and 0035 ran for M8. Six design choices are questions for the owner (Q1–Q6). A Nit is fixed only by a ticket that edits its file for another reason. The others are closed as accepted. Each item was checked against `origin/main` at f2d777ca. 33 tickets, in layer order:

1. **Application (T1–T5).** The idempotency step hashes a request as `06` §5 writes instants, and copes with an unsupplied `Optional<T>` (T1). A replay of a `Result` without a value gets a test (T2). The startup check refuses fields and accepts computed properties (T3). The step becomes public, per Q6 (T4). `StoredIdempotencyResult` gets tests (T5).
2. **Persistence (T6–T9).** The idempotency store forgets the rows of an earlier unit of work (T6). It deletes an expired row under the key's lock, per Q2, so that the purge cannot make a command fail (T7). Its refusals get tests (T8). The cursor no longer overflows at the largest limit (T9).
3. **HTTP (T10–T17).** A rate limit gets a cap (T10). A failed-credential permit is reserved before the check, per Q3 (T11). CORS `*` next to other origins fails the start, per Q4 (T12). A `500` without HSTS is documented, per Q5 (T13). A list refuses a filter given twice, per Q1 (T14), and accepts the tenant's query parameter (T15). Tests are added for conditional `GET` (T16) and the two header checks at the edge (T17).
4. **Controllers and analyzers (T18–T23).** A controller answers an unsupported content type as minimal APIs do (T18) and binds `ListQuery` (T19). The registry refusal gets a test (T20). The generator skips the members of `object` and `Dispose` (T21) and reads only its own syntax trees (T22). YAF8001 looks inside arrays, generic arguments and `Nullable<T>` (T23).
5. **Testing (T24–T28).** The CORS startup guard tells "not registered" from "never read" (T24). The oversized-body case of `Limits<,>` sends a control body at the limit (T25). The seeded page-size case runs on the parity app (T26). A test without Docker fails when a parity case is not forwarded (T27). The parity app validates the item's name (T28).
6. **Specification, articles and XML docs (T29–T33).**

**Out of scope**, by the triage: the build time of `YAF.Application` (#2235), and what plans 0039 and 0040 carry (plan 0038, "What this plan does not build"). Plan 0040's articles stay HTTP: `http-controllers.md`, `http-conventions.md`, `http-minimal-apis.md`. The articles here are `testing.md`, `analyzers.md`, `application-pipeline.md`, `cron-jobs.md` and `observability.md`.

**How the questions bind the tickets.** Each ticket that follows a question says "per Qn", follows the recommendation, and says what changes under another answer. A different answer is written into the ticket at the review, before the merge. Two answers change a tier: Q5 (b) makes T13 tier high and code-owned, as it adds a note to `08` §1. Q6 (b) removes the only public API entry of the delta, and T4 becomes a tier-low docs ticket.

**Files read to decide:** the files each ticket touches, and also `IdempotencyStartupCheck.cs`, `StoredIdempotencyResult.cs`, `EfProcessStateStore.cs`, `YafIdempotencyPersistenceExtensions.cs`, `IIdempotencyStatements.cs`, `EfUnitOfWork{TContext}.cs`, `PagingOptions.cs`, `InMemoryRateLimitStore.cs`, `RateLimitingSetup.cs`, `RateLimitingOptions.cs`, `TenantResolution.cs`, `TenantResolutionOptions.cs`, `YafExceptionHandler.cs`, `OptionalJsonConverterFactory.cs`, `EnvelopeSerializer.cs`, `DispatchedRequestConvention.cs`, `YafControllerBase.cs`, `ListQuery.cs`, `ListItemsQuery.cs`, `ItemsController.cs`, `ListItemsEndpoint.cs`, `TestAppLimits.cs`, the IntegrationTestApp's notes, `HttpParity{TEntryPoint,TDbContext}*.cs`, `MinimalApisParity.cs`, `PostgreSqlFixtureTests.cs`, `policy.json`, `ci.yml`, `configuration.approved.txt`; `08` §1–3, `15` §5; plans 0035 and 0038; #2261 and the comments of the 32 tickets it names.

### Where each item goes

"Now" names the ticket. "Accepted" is a Nit that no ticket of this plan edits for another reason, closed as the triage says.

| # | Item of #2261 | Checked at f2d777ca | Verdict |
|---|---|---|---|
| 1 | #2140: `Take(limit + 1)` overflows at `int.MaxValue` | holds (`CursorQueryableExtensions.cs`, line 44) | now: T9 |
| 2 | #2150: above about 1.2 billion permits the bucket throws at run time | holds (research §2) | now: T10 |
| 3 | #2152: a parallel burst validates more than five bad credentials | holds: `Check` reads, `Count` adds after the refusal | Q3; now: T11 |
| 4 | #2148: `*` next to another origin allows only the others | holds (`CorsSetup.cs`, lines 28 and 32) | Q4; now: T12 |
| 5 | #2137: the purge can delete a row a running command replaces | holds: the purge takes no key lock, and the store updates the expired row it read | Q2; now: T7 |
| 6 | #2134: a row still tracked from a rolled-back unit of work replays | holds: `ClaimAsync` reads through the tracker and `RequireUnitOfWork` detaches nothing | now: T6 |
| 7 | #2130: the hash lacks the UTC milliseconds of `06` §5; an unsupplied `Optional<T>` throws | holds: the hash uses the stored result's options, and the `Optional<T>` converter lives in `YAF.Http` | now: T1 |
| 8 | #2130: a result with only fields, or a get-only property no constructor sets, replays with data missing | half holds: get-only properties are refused at start; public fields are not, and the serializer neither writes nor reads them | now: T3 |
| 9 | #2130: the start refuses computed get-only properties | holds (`IdempotencyStartupCheck.cs`, line 172) | now: T3 |
| 10 | #2130: `IdempotencyMiddleware` is `internal` | holds; every other default step is public | Q6; now: T4 |
| 11 | #2161: `ToString` overrides and `Dispose` taken for actions; `GetSemanticModel` on a foreign tree | holds (`ControllerActionGenerator.cs`, lines 101 and 122) | now: T21, T22 |
| 12 | #2162: YAF8001 misses `Session[]`, `List<Session>`, `AggregateVersion?` | holds: `IsDataAccess` reads the named type only | now: T23 |
| 13 | #2157: a controller's 415 has no code; the remark on copied JSON options is too broad | holds: MVC's `UnsupportedContentTypeFilter` (research §1); the summary says the settings of minimal APIs, the remarks list six | now: T18 |
| 14 | #2156: a repeated filter is joined as `"a,b"` | holds (`ListQueryMiddleware.cs`, line 30); a repeated `after` too | Q1; now: T14 |
| 15 | #2156: `ListQuery` has no controller binder | holds: `ItemsController` reads the feature | now: T19 |
| 16 | #2156: a `[ListQuery]` endpoint refuses `tenantId` in the query | holds, though tenant resolution reads that parameter (`TenantResolution.cs`, line 84) | now: T15 |
| 17 | #2164: no validator for `Name` in the parity app | holds | now: T28 |
| 18 | #2147: a `500` over HTTPS has no HSTS header | holds, by `08` §1's order | Q5; now: T13 |
| 19 | #2174: `AnOversizedBodyIsRefused` passes without a limit when `{}` is refused | holds: one refusal code for both causes | now: T25 |
| 20 | #2175: `CorsRegistered` cannot tell "not registered" from "never inspected" | holds (line 180) | now: T24 |
| 21 | #2174: no test runs the seeded path or `SeedListAsync` | holds: the test app has no `[ListQuery]` endpoint; the parity app has one in each host | now: T26 |
| 22 | #2168: nothing fails when a parity case is not forwarded | holds | now: T27 |
| 23 | #2153: no HEAD, weak tag or tag list in `ConditionalGetTests` | holds | now: T16 |
| 24 | #2155: no test with two `Idempotency-Key` headers or an empty one | holds | now: T17 |
| 25 | #2150: no test of the startup validation of the limits | holds | now: T10 |
| 26 | #2134: no tests for an expired row, outside a unit of work, another context, `idempotency-statements` | holds | now: T7 (expired row), T8 (the rest) |
| 27 | #2130: no test of a `Result` without a value | holds | now: T2 |
| 28 | #2126: no test of `StoredIdempotencyResult`'s members and guard | holds | now: T5 |
| 29 | #2159: no test of an invalid `[YafControllerActions]` type | holds | now: T20 |
| 30 | #2154: `IfMatchRequired_ComesAfterAuthorization` passes either way | holds | now: T17 |
| 31 | #2140: `Contain("WHERE")` always holds | holds | now: T9 |
| 32 | #2173: the TLS host-name match was probed only on Windows | confirmed on Linux: CI run 52719056886 of `main` at f2d777ca, job `build-test` on `ubuntu-latest`, ran `Testing.Integration.Tests` with Docker (209 passed). The fixture's start fails when the host is not in the certificate, so every Docker test of that job proves the match | no ticket |
| 33 | #2174, #2175: `testing.md` lacks `Limits<,>`, `TransportSecurity<,>` and the CORS guard | holds | now: T30 |
| 34 | #2246: `testing.md`, line 147, on TLS outside Development | holds | now: T30 |
| 35 | #2179: `observability.md`, line 13, lacks `traceresponse` | holds | now: T32 |
| 36 | #2161: `analyzers.md` lacks YAF8001–YAF8003 | holds | now: T31 |
| 37 | #2132: `application-pipeline.md` lacks `InvalidCursorException` | holds (line 68) | now: T32 |
| 38 | #2130: `application-pipeline.md` lacks `IdempotencyMiddleware` | holds (line 74) | now: T4 |
| 39 | #2137: `cron-jobs.md` lacks `yaf.idempotency.purge` | holds (lines 92–98) | now: T32 |
| 40 | #2141: the remarks of `AddYafDbContext` do not name the `[JsonColumn]` convention | holds | now: T33 |
| 41 | #2152: the XML doc of `PermitsPerMinute` misdescribes `FailedCredentials` | holds (`configuration-reference.md`, line 221) | now: T10 |
| 42 | #2174: `15-testing.md`, line 128, holds a rule of 2026-12-29 under "Amended 2026-12-23" | holds | now: T29 |
| 43 | #2170: the XML doc of `NoTokenIs401` promises an unchecked "not created" | holds (`.Access.cs`, line 22) | now: T33 |
| 44 | Nit #2149: "Cors" recorded without `AddCors` | holds | accepted |
| 45 | Nit #2139: `SortMap<TRow>.Add` accepts a comma | holds | accepted |
| 46 | Nit #2134: the idempotency entries inside the Jobs block of `PublicAPI.Unshipped.txt` | holds | accepted |
| 47 | Nit #2130: the reflection walk runs for every command type | holds | now: T1, which edits the step |
| 48 | Nit #2166: a redundant `using ParityApp;` | holds | accepted |
| 49 | Nit #2170: `NewUser` repeats `NewCaller` | holds; `NewCaller` is in a file no ticket edits | accepted |
| 50 | Nit #2176: the header comment of `TestAppApiKeyAttacks.cs` | holds | accepted |
| 51 | Nit #2246: `Dispose_RemovesTheCertificateFiles` without `try`/`finally` | holds | accepted |
| 52 | Nit #2247: the literal `"Staging"` | holds | accepted |
| 53 | Nit #2173: a stray comma in plan 0038 | holds | accepted: that plan is finished |
| 54 | Operations: the build time of `YAF.Application` (#2235) | — | out of scope (triage) |

### Alternatives rejected

| Alternative | Why not |
|---|---|
| T1: give the stored result the hash's options too | A stored result would come back with its instants in UTC and lose their offsets. `06` §5 is the form of messages, and a replay must give what the handler returned |
| T1: hash with `YAF.Http`'s JSON options | `YAF.Application` does not reference `YAF.Http`, and a job or message can send an idempotent command too |
| T3: refuse every get-only property | That is the rule the third review found too wide: `Total => Items.Count` replays correctly |
| T9: lower the upper bound of `Paging:MaxLimit` | That would change a validated range to hide one `+ 1`. The fix is local |
| T10: a cap of 600 000 000, the exact limit | 1 000 000 is a round value, far above any real limit, and is what `YafWebApplicationFactory` sets (research §2) |
| T25: only a remark that the case can pass for the wrong reason | Then an app whose first JSON endpoint refuses `{}` still gets a green case that proves nothing. The control body makes the case honest, and it skips with a reason when it cannot see the limit |
| T26: a `[ListQuery]` endpoint in the test app | The parity app has one in each host already, with a sort map and a cursor behind it |
| T27: one shared base class for both forwarding classes | xUnit runs public classes only, and CA1515 keeps the hosts internal (the owner's decision on #2168). A reflection test checks the two lists instead |

## Affected packages

| Layer | Package / area | Change |
|---|---|---|
| Core | none | none |
| Domain | none | none |
| Application | `YAF.Application` | The idempotency step's hash (T1), public type (T4, per Q6); its startup check (T3) |
| Infrastructure | none | none |
| Persistence | `YAF.Persistence.EfCore` | The idempotency store (T6, T7); the cursor's fetch size (T9); the remarks of `AddYafDbContext` (T33) |
| Http | `YAF.Http`, `YAF.Http.Controllers` | The rate limit's cap and doc (T10); failed-credential throttling (T11); CORS validation (T12); remarks on HSTS (T13); the list query check (T14, T15); controllers: 415 (T18), `ListQuery` binding (T19) |
| Adapters | none | none |
| Testing (`Testing`, `Testing.Integration`) | `YAF.Testing.Integration` | `StartupGuards<,>` (T24), `Limits<,>` (T25), an XML doc of `HttpParity<,>` (T33) |
| Analyzers | `YAF.Analyzers` | `ControllerActionGenerator` (T21, T22), `EndpointInjectionAnalyzer` (T23) |
| Sample | none | none |
| Templates | none: none exist before M13 | none |
| Docs | `docs/spec/`, `docs/articles/`, `docs/reference/` | `15` §5 (T29); `testing.md`, `analyzers.md`, `application-pipeline.md`, `cron-jobs.md`, `observability.md` (T4, T30–T32); the regenerated configuration reference (T10, T12) |
| Tests | `Application.Tests`, `Persistence.EfCore.Tests`, `Persistence.EfCore.PostgreSql.Tests`, `Http.Tests`, `Http.Controllers.Tests`, `Analyzers.Tests`, `Testing.Integration.Tests`, `Http.Parity.Tests`, the parity app | Every ticket but the docs tickets |

## Public API, schema and error-code delta

- **Added** `YAF.Application.Pipeline.IdempotencyMiddleware<TRequest, TResult>`, public sealed, with its constructor and `InvokeAsync`, as the other default steps (T4, per Q6 (a)). The parity app, a test fixture with no approved file, gets two error codes of its own for the item's name (T28).
- **Changed**, with no approved file changed:
  - `RateLimiting:<rule>:PermitsPerMinute` accepts at most 1 000 000 (T10).
  - `Cors:AllowedOrigins` with `*` next to another entry fails the start in every environment (T12, per Q4).
  - A `[ListQuery]` endpoint refuses a filter or `after` given more than once with `core.request.malformed` (T14, per Q1), and accepts the tenant's query parameter (T15).
  - A controller answers an unsupported content type with `400` `core.request.malformed` in place of MVC's `415` (T18).
  - The idempotency hash of a request with an instant or an `Optional<T>` changes (T1). Nothing is released before `1.0.0`, so no stored key is affected.
- **Removed** none.

Breaking: no. Nothing is released before `1.0.0`.
New dependency: no.

Under Q6 (b) the `publicApi` entry is removed before the merge.

```factory:delta
{ "publicApi": ["YAF.Application.Pipeline.IdempotencyMiddleware*"], "schema": [], "errorCodes": [], "contracts": [], "configuration": [], "telemetry": [], "dependencies": [], "editorconfig": [] }
```

## Schema and migration plan

None. T7 changes which statements the store runs on `yaf_idempotency`, not the table.

## Test strategy

| What must be true | Section | Ticket | Level | Test project |
|---|---|---|---|---|
| One instant with two offsets is one request; an unsupplied optional hashes, and differs from a supplied null | `04` §6; `06` §5 | T1 | unit | `Application.Tests` |
| A `Result` without a value is stored as null and replayed as a success | `04` §6 | T2 | unit | `Application.Tests` |
| A result that cannot be read back fails the start; a computed property does not | `04` §6 | T3 | unit | `Application.Tests` |
| Every default step can be named as an anchor | `04` §3 | T4 | unit | `Application.Tests` |
| `StoredIdempotencyResult` keeps its members and refuses a blank classification | `04` §6 | T5 | unit | `Application.Tests` |
| Two units of work in one scope; an expired row purged while a command runs | `04` §6; `05` §5; `07` §3 | T6, T7 | integration (PostgreSQL) | `Persistence.EfCore.PostgreSql.Tests` |
| The store and its registration refuse what they document | `04` §6 | T8 | unit | `Persistence.EfCore.Tests` |
| The largest limit pages; the second page's SQL holds the keyset comparison | `05` §3 | T9 | integration (PostgreSQL) | `Persistence.EfCore.PostgreSql.Tests` |
| Limits outside the range fail the start | `08` §6 | T10 | integration (test host) | `Http.Tests` |
| A burst validates at most the limit; a valid credential returns its permit | `09` §3 | T11 | integration (test host) | `Http.Tests` |
| `*` mixed with origins fails the start | `08` §6, §7 item 6 | T12 | integration (test host) | `Http.Tests` |
| Repeated names are refused; the tenant's parameter is accepted | `08` §3 | T14, T15 | integration (test host) | `Http.Tests` |
| HEAD, weak tags, tag lists; the If-Match order; repeated and empty keys | `08` §1, §3 | T16, T17 | integration (test host) | `Http.Tests` |
| A controller answers 415 as minimal APIs do, binds `ListQuery`, refuses a bad registry | `08` §2, §3, §7 item 1 | T18–T20 | integration (test host) | `Http.Controllers.Tests` |
| No false YAF8002; no exception on a foreign tree; YAF8001 through wrappers | `08` §2 | T21–T23 | unit (analyzer) | `Analyzers.Tests` |
| The CORS guard fails when it read nothing; the body limit is seen or skipped | `15` §5 | T24, T25 | integration (Docker) | `Testing.Integration.Tests` |
| The seeded page-size case runs, not skipped, on both styles | `15` §5; `05` §3 | T26 | integration (Docker) | `Http.Parity.Tests` |
| Every parity case runs on both hosts | `08` §7 item 1 | T27 | unit (reflection) | `Http.Parity.Tests` |
| A bad item name is `400` in both styles | `08` §2 | T28 | integration (Docker) | `Http.Parity.Tests` |
| Specification, articles and XML docs say what is built | `15` §5; `18` §1 | T29–T33 | documentation check | each ticket's verify |

T2, T5, T8, T16, T17, T20 and T27 change tests only and pass on correct code. Each is shown failing by a local break, which is reverted before the commit and named in the pull request. T24 and T25 change a suite of `YAF.Testing.Integration`; the break that shows them failing is in the test app and is reverted the same way.

## Risks and rollback

| Risk | Likelihood | Mitigation | Rollback |
|---|---|---|---|
| T3 brings back the slow build of #2235: the walk is the recursion CA1508 analysed | Medium | The walk stays a class, as its comment says. The pull request gives the build time of `src/Application` before and after; if it grows by more than a minute, the ticket stops with `needs-human` | Revert T3 |
| T7's delete changes what a replay or a conflict answers | Low | The claim deletes only a row that has expired, and only of its own key, under that key's lock; the existing claim and rollback tests stay as they are | Revert T7 |
| T11 counts a request that ends with an exception as a failure | Low | Intended: it fails closed. The XML docs say so. A valid credential gives its permit back | Revert T11 |
| T12 stops a developer's host that merges `*` over a list by index | Medium | The message names the key and says that `*` must be the only entry | Revert T12 |
| T16 finds that HEAD, a weak tag or a tag list does not behave as `08` §3 says | Low | The ticket stops with `needs-human` and the failing case; no assertion is fitted to the code | — |
| T25 skips the oversized case on an app whose first JSON endpoint refuses `{}` | Certain for such apps | Intended: the skip names the reason. The test app's `POST /notes` accepts `{}`, so the case still runs there | Revert T25 |
| T26 finds that a host does not clamp or refuse a huge limit | Low | That is a defect of the list: the ticket stops with `needs-human` and the failing request | — |
| T28 changes a parity case that sends a name the validator refuses | Low | The suite runs in V2; a case that relied on a database error is named on the ticket | Revert T28 |

## Verification commands

Git Bash, repository root, on the ticket's branch; `BASE` is `origin/main`.

V1, every ticket: `git diff --name-only $BASE...HEAD` lists only the ticket's touches; `node docs/spec/factory/.github/factory/size.mjs $BASE HEAD` stays within 400 and near the estimate; `node .github/scripts/sync-references.mjs --check` and `node .github/scripts/validate-instructions.mjs` exit 0.

V2, every ticket that changes code, tests or XML docs of the solution, with Docker running, expected 0 errors, no warning, all tests passing:

    dotnet restore YAF.slnx && dotnet build YAF.slnx -c Release --no-restore && dotnet test --solution YAF.slnx -c Release --no-build --max-parallel-test-modules 1

V3, every ticket that changes an article (T4, T30–T32): the DocFX site does not exist yet, so every included file and region is checked:

    for a in docs/articles/*.md; do
      grep -o '\[!code-[a-z]*\[\]([^)]*)' "$a" | sed 's/.*(\(.*\))/\1/' | while IFS='#' read -r file region; do
        test -f "docs/articles/$file" || { echo "$a: no file $file"; exit 1; }
        test -z "$region" || grep -q "#region $region" "docs/articles/$file" || { echo "$a: no region $region in $file"; exit 1; }
      done || exit 1
    done

V4, every ticket that changes an XML doc read by the generated references (T10, T12, T33): `dotnet run --project tools/Compliance -c Release -- check` exits 0.

The whole plan, on `main` after the last ticket: `node docs/spec/factory/.github/factory/exit-check.mjs specs/0041-m9-first-followups/plan.md --post`.

```factory:exit
{
  "criteria": [
    {"text":"The full solution passes, one test project at a time","checks":["X2"]},
    {"text":"Idempotency: the hash, the startup check, the public step and the store's tests pass (T1-T8)","checks":["E1","E2","E3"]},
    {"text":"Cursor paging pages at the largest limit (T9)","checks":["E2"]},
    {"text":"The HTTP pipeline and controllers pass their tests (T10-T20)","checks":["E4","E5"]},
    {"text":"The endpoint analyzers pass their tests (T21-T23)","checks":["E6"]},
    {"text":"The security suites pass on the test app, and the parity suite with its Limits and forwarding tests on both hosts (T24-T28)","checks":["E7","E8"]},
    {"text":"Generated references are in sync","checks":["G1"]},
    {"text":"This plan still passes the plan gate's checks","checks":["PC"]}
  ],
  "checks": [
    {"id":"X2","title":"restore, build and all tests, with Docker","run":"dotnet restore YAF.slnx && dotnet build YAF.slnx -c Release --no-restore && dotnet test --solution YAF.slnx -c Release --no-build --max-parallel-test-modules 1","expect":0},
    {"id":"E1","title":"Application.Tests","run":"dotnet test --project tests/Application.Tests -c Release --no-build","expect":0},
    {"id":"E2","title":"idempotency and paging on PostgreSQL","run":"dotnet test --project tests/Persistence.EfCore.PostgreSql.Tests -c Release --no-build --filter-query \"/*/*/Idempotency*/*\" && dotnet test --project tests/Persistence.EfCore.PostgreSql.Tests -c Release --no-build --filter-query \"/*/*/CursorPagingTests/*\"","expect":0},
    {"id":"E3","title":"Persistence.EfCore.Tests","run":"dotnet test --project tests/Persistence.EfCore.Tests -c Release --no-build","expect":0},
    {"id":"E4","title":"Http.Tests","run":"dotnet test --project tests/Http.Tests -c Release --no-build","expect":0},
    {"id":"E5","title":"Http.Controllers.Tests","run":"dotnet test --project tests/Http.Controllers.Tests -c Release --no-build","expect":0},
    {"id":"E6","title":"Analyzers.Tests","run":"dotnet test --project tests/Analyzers.Tests -c Release --no-build","expect":0},
    {"id":"E7","title":"the security suites on the test app","run":"dotnet test --project tests/Testing.Integration.Tests -c Release --no-build --filter-query \"/*/*/TestAppStartupGuards/*\" && dotnet test --project tests/Testing.Integration.Tests -c Release --no-build --filter-query \"/*/*/TestAppLimits/*\"","expect":0},
    {"id":"E8","title":"the parity project","run":"dotnet test --project tests/Http.Parity.Tests -c Release --no-build","expect":0},
    {"id":"G1","title":"generated references","run":"dotnet run --project tools/Compliance -c Release -- check","expect":0},
    {"id":"PC","title":"plan-check of this plan","run":"node docs/spec/factory/.github/factory/plan-check.mjs specs/0041-m9-first-followups/plan.md --base HEAD","expect":0}
  ]
}
```

## Owner's questions

Six are open, for the owner to answer at this plan's review. Each ticket is written for the recommendation.

| # | Question | Options | Recommendation | Tickets | Answer |
|---|---|---|---|---|---|
| Q1 | **A filter given twice** (#2156). `?status=a&status=b` reaches the endpoint as the one value `"a,b"`, which cannot be told apart from a value with a comma. A repeated `after` becomes a cursor that does not decode | (a) Refuse a filter or `after` given more than once with `400` `core.request.malformed`, as `limit` is refused. (b) Keep the joining and document it in `ListQuery.Filters` and `UseYafHttp`. (c) Keep every value: `Filters` gives a list per name, a public API change | (a): it fails closed, and a list filter with several values can be added later without breaking anyone, since a refused request becomes an accepted one | T14 (and T19, which documents `ListQuery`) | open |
| Q2 | **The purge and a running command** (#2137). A command claims a key whose row has expired. The purge deletes that row and commits. The command's update then affects no row and fails with a concurrency conflict instead of running | (a) A margin: the purge deletes only rows that expired more than a day ago. One line; the race stays for a claim and commit more than a day apart. (b) The purge takes each key's advisory lock: a new statement on the public `IIdempotencyStatements`, a public API change. (c) The claim deletes the expired row of its own key in the command's transaction, under the key's lock it already holds, and the store inserts a new row. Exact, with no API change and one more statement only when a key has expired (research §3). (d) Accept it: document that the command fails with `core.concurrency.conflict` and that the client's retry with the same key runs it | (c) | T7 | open |
| Q3 | **Failed-credential throttling under concurrency** (#2152). The limit is read before a credential is checked and counted after its refusal, so requests in flight at once are all checked | (a) Reserve: a presented credential takes a permit of its address's window before it is checked. A refusal keeps it, a success gives it back, and a request that ends any other way keeps it, which fails closed. (b) Approximate: the remarks say that a burst can have more than the limit checked, bounded by the requests in flight; no code changes | (a): the throttle is a control of `09` §3, and over HTTP/2 one client can hold many requests in flight, so with (b) one address could have hundreds of credentials checked in a window | T11 | open |
| Q4 | **CORS `*` next to other origins** (#2148). In Development `["*", "https://a.example"]` passes validation, but the platform allows only the listed origin. Configuration files merge lists by index, so the mix arises from ordinary settings | (a) Refuse `*` next to any other entry at start, in every environment; the message names the key. (b) In Development, a list that holds `*` allows any origin (`AllowAnyOrigin`), and the other entries change nothing. (c) Document it | (a): it fails at startup (hard rule 2), where today the list fails closed in silence; `*` is meant for local work, where one entry is enough | T12 | open |
| Q5 | **HSTS on a `500`** (#2147). `08` §1 puts the exception handler before HSTS, so a problem answered from an exception over HTTPS has no `Strict-Transport-Security` | (a) Keep `08` §1's order and document it: a browser keeps the policy it noted until its max-age (RFC 6797 §8.6, research §4), so only a client whose first HTTPS response is that `500` misses it. (b) Move HSTS and the HTTPS redirect before the exception handler: a deviation from `08` §1 with a note there, a new order in the startup filter and its tests; T13 becomes tier high and code-owned, about 80 lines. (c) `YafExceptionHandler` writes the header itself outside Development over HTTPS: a second copy of the HSTS settings | (a) | T13 | open |
| Q6 | **A public `IdempotencyMiddleware`** (#2130). It is `internal`, so an app cannot name it in `InsertBefore` or `InsertAfter`. Every other default step of `UseDefaults()` is public | (a) Public sealed, with its constructor and `InvokeAsync`, as `UnitOfWorkMiddleware`; a declared public API entry, tier medium. (b) It stays `internal`, and the article says to anchor on `UnitOfWorkMiddleware`, so no app step can sit between the replay check and the handler | (a): `04` §3 lists it as step 8 among the others, and a step that must not run on a replay can only anchor on it | T4 | open |

## Research

[research.md](./research.md): §1 MVC's 415, binding sources and actions (T18, T19, T21); §2 the token bucket's period (T10); §3 PostgreSQL's delete against a concurrent delete (T7); §4 HSTS without the header (T13).

## Decision log

| Date | Decision | Reason | By |
|---|---|---|---|
| 2026-12-30 | Plan 0041 holds the correctness and missing-test items of #2261, before plans 0039 and 0040 | As plans 0034 and 0035 did for M8 | Owner, 2026-12-30 |
| 2026-12-30 | The article gaps of #2261 and its doc and spec items are in this plan; plan 0040's article scope stays HTTP | — | Owner, 2026-12-30 |
| 2026-12-30 | The six design choices are questions with options and a recommendation, answered at this plan's review | — | Owner, 2026-12-30 |
| 2026-12-30 | A Nit is fixed only by a ticket that edits its file anyway; the others are closed as accepted | — | Owner, 2026-12-30 |
| 2026-12-30 | Out of scope: the build time of `YAF.Application` (#2235) and the work of plans 0039 and 0040 | — | Owner, 2026-12-30 |
| 2026-12-30 | The planner runs on Opus | — | Owner, 2026-12-30 |
| 2026-12-30 | #2173's Linux check is answered by CI evidence, with no ticket | The Docker tests of `main` at f2d777ca passed on `ubuntu-latest`, and the fixture refuses a host its certificate does not name | Planner |
| 2026-12-30 | T1 hashes with options of its own; the stored result keeps the current options | See "Alternatives rejected" | Planner |
| 2026-12-30 | T3: a get-only property counts as lost only when it has a compiler-generated backing field and no constructor parameter; a public field counts as lost | A computed property has no state of its own; a field is neither written nor read (`IncludeFields` is off) | Planner |
| 2026-12-30 | T10 caps a rate limit at 1 000 000 per minute | Research §2 | Planner |
| 2026-12-30 | T25 sends a control body at the limit and skips with a reason when the control is refused as malformed | See "Alternatives rejected" | Planner |
| 2026-12-30 | T12 is tier high though its floor is low | It changes the CORS control, which the owner chose to review in plan 0038 (T26, 2026-12-23) | Planner |

## Deviations from the specification

None. Under Q5 (b) there would be one, from `08` §1.

## Tickets

T11, T12, T21–T25 and T29 are tier high and wait for the owner's approving review. T4 (a declared public API entry) and T19 (a feature) are tier medium. The others are tier low. T12 is raised above its floor (decision log).

Chains:

- `IdempotencyMiddlewareTests.cs`: T1 → T2 → T3. T4 also follows T1 (the step's file).
- `EfIdempotencyStore.cs`: T6 → T7.
- The configuration reference: T10 → T12.
- `YafHttpExtensions.cs` and the list check: T13 → T14 → T15.
- `ListQuery.cs`: T14 → T19. `YafControllerServiceCollectionExtensions.cs`: T18 → T19.
- `ControllerActionGenerator.cs`: T21 → T22.
- `Limits<,>`: T25 → T26.
- The articles: T4 → T32 (`application-pipeline.md`); T21, T23 → T31; T24, T25 → T30.
- `15` §5: T25, T26 → T29.

Every other ticket depends on nothing and shares no file with another.

| Key | Title | Type | Area | Requirements | Depends on | Touches | Tier | Size | Failing test first | Verify |
|---|---|---|---|---|---|---|---|---|---|---|
| T1 | fix(application): hash an idempotent command with UTC instants and its optional members | fix | application | #2130 (F3 of the first review; Nit F7); `04` §6; `06` §5 | — | `src/Application/Pipeline/IdempotencyMiddleware{TRequest,TResult}.cs`, `tests/Application.Tests/Pipeline/IdempotencyMiddlewareTests.cs` | low | 120 | `IdempotencyMiddlewareTests.InvokeAsync_OneInstantWithTwoOffsets_Replays`: a marked command with a `DateTimeOffset` member is sent with a key at 12:00+02:00, then with the same key at 10:00Z; the second replays; fails: `core.idempotency.key_reused`. Also `InvokeAsync_UnsuppliedOptionalMember_RunsAndStores` (fails: `InvalidOperationException` from `Optional<T>.Value`) and `InvokeAsync_SuppliedNullThenUnsupplied_IsKeyReused`. The hash gets options of its own: those of the stored result, plus a `DateTimeOffset` converter that writes UTC with milliseconds as `06` §5 does, and an `Optional<T>` converter that writes an unsupplied member as `[]` and a supplied one as `[value]`. `YAF.Application` cannot reference `EnvelopeSerializer`'s converter. The stored result keeps its options. The remarks say how the request is hashed. Nit F7: the result type's classification, and with it the walk, is computed only for a marked command | `dotnet test --project tests/Application.Tests -c Release` passes; V2; V1 |
| T2 | test(application): replay an idempotent command that returns a Result without a value | test | application | #2130 (F4 of the second review); `04` §6 | T1 | `tests/Application.Tests/Pipeline/IdempotencyMiddlewareTests.cs` | low | 40 | `InvokeAsync_ResultWithoutValue_StoresNullAndReplaysASuccess`: a marked `ICommand<Result>` runs once; the store holds a null value with classification `Public`; the second call with the key returns a success without the handler. Shown failing by a local break: `Store` writes an empty value for a `Result`, or `Replay` returns a failure | `dotnet test --project tests/Application.Tests -c Release` passes; V2; V1 |
| T3 | fix(application): refuse a result's public fields at start and accept its computed properties | fix | application | #2130 (F2 of the second and third reviews); `04` §6 | T2 | `src/Application/Idempotency/IdempotencyStartupCheck.cs`, `tests/Application.Tests/Pipeline/IdempotencyMiddlewareTests.cs` | low | 90 | `Start_ResultWithAPublicField_FailsNamingIt`, with a `ValueTuple<int, string>` result and a record with a public field; fails: the host starts, and a replay loses the value. Also `Start_ComputedGetOnlyProperty_Starts`, with `public int Total => Items.Count;`; fails: refused as "cannot be read back". The existing refusal of a get-only auto-property with no constructor parameter stays. The rule (decision log): a property is lost when it has no setter, no constructor parameter and a compiler-generated backing field; a public instance field of a walked type is lost. The message says "make it a property" for a field. The walk stays a class (#2235); the pull request gives the build time of `src/Application` before and after (risks) | `dotnet test --project tests/Application.Tests -c Release` passes; V2; V1 |
| T4 | feat(application): make the idempotency step public, per Q6 | feat | application | #2130; Q6; `04` §3 row 8 | T1 | `src/Application/Pipeline/IdempotencyMiddleware{TRequest,TResult}.cs`, `src/Application/PublicAPI.Unshipped.txt`, `tests/Application.Tests/Pipeline/DefaultPipelineTests.cs`, `docs/articles/application-pipeline.md` | medium | 40 | `DefaultPipelineTests.UseDefaults_EveryStep_IsPublic`: each type that `UseDefaults()` registers is public, so an app can name it in `InsertBefore` and `InsertAfter`; fails: `IdempotencyMiddleware<,>` is internal. The type becomes public sealed, with its constructor and `InvokeAsync`, as `UnitOfWorkMiddleware`; its XML docs stand. The table of `UseDefaults()` in `application-pipeline.md` gets its row after `UnitOfWorkMiddleware`. Under Q6 (b): no type changes, the row names the step without a cross-reference and says to anchor on `UnitOfWorkMiddleware`, the test becomes the check `grep -c "IdempotencyMiddleware" docs/articles/application-pipeline.md` (0 before, 1 after), and the tier is low | `dotnet test --project tests/Application.Tests -c Release` passes; V3; V2; V1 |
| T5 | test(application): cover the members and the guard of StoredIdempotencyResult | test | application | #2126 | — | `tests/Application.Tests/Idempotency/IdempotencyContractTests.cs` | low | 30 | `StoredIdempotencyResult_ReadsBackItsMembers` (value, classification and key id, also with a null value and a null key id) and `StoredIdempotencyResult_BlankClassification_Throws` (empty and white space: `ArgumentException`). Shown failing by a local break: two members swapped in the constructor, then the guard removed | `dotnet test --project tests/Application.Tests -c Release` passes; V2; V1 |
| T6 | fix(persistence): forget the idempotency rows of an earlier unit of work | fix | persistence | #2134 (F2 of the first review); `04` §6; `05` §5 | — | `src/Persistence.EfCore/Idempotency/EfIdempotencyStore.cs`, `tests/Persistence.EfCore.PostgreSql.Tests/Idempotency/IdempotencyClaimTests.cs` | low | 70 | `IdempotencyClaimTests.ClaimAsync_AfterARolledBackUnitOfWorkInTheSameScope_FindsNone`: in one scope, a unit of work claims a key, stores a result and rolls back; a second unit of work of that scope claims the key, stores and commits; one row holds the second result. Fails: the claim replays the row still tracked from the first, or storing throws. `RequireUnitOfWork` detaches the rows the store tracked in an earlier transaction, as `EfProcessStateStore.RequireUnitOfWork` does | `dotnet test --project tests/Persistence.EfCore.PostgreSql.Tests -c Release --filter-query "/*/*/IdempotencyClaimTests/*"` (Docker) passes; V2; V1 |
| T7 | fix(persistence): delete an expired idempotency row under the key's lock, per Q2 | fix | persistence | #2137 (F2); #2134 (second review); Q2; `04` §6; `07` §3; research §3 | T6 | `src/Persistence.EfCore/Idempotency/EfIdempotencyStore.cs`, `src/Persistence.EfCore/Idempotency/IdempotencyPurgeJob.cs`, `tests/Persistence.EfCore.PostgreSql.Tests/Idempotency/IdempotencyClaimTests.cs` | low | 110 | `ClaimAsync_ExpiredRowPurgedBeforeTheCommit_StoresTheNewResult`: a command claims a key whose row has expired; the purge job deletes expired rows and commits; the command stores and commits; the new row is there. Fails: `ConcurrencyConflictException`, as the update of the purged row affects none. Also `ClaimAsync_ExpiredRow_IsNone`, `StoreAsync_AfterAnExpiredClaim_InsertsTheNewRow` and `StoreAsync_LiveRow_Throws`. Per Q2 (c): when the claim finds an expired row, it deletes that row of its key with one statement in the command's transaction and returns none, and `StoreAsync` adds a row. The remarks of the store and the purge job say why the two cannot collide (research §3). Under (a) the purge's filter gets the margin and the store is unchanged; under (d) only the remarks change | `dotnet test --project tests/Persistence.EfCore.PostgreSql.Tests -c Release --filter-query "/*/*/Idempotency*/*"` (Docker) passes; V2; V1 |
| T8 | test(persistence): cover the refusals of the idempotency store and its registration | test | persistence | #2134 (F3 of the first review); `04` §6 | — | `tests/Persistence.EfCore.Tests/Idempotency/IdempotencyModelTests.cs` | low | 70 | `ClaimAsync_OutsideAUnitOfWork_Throws` and `StoreAsync_OutsideAUnitOfWork_Throws` (`InvalidOperationException` naming the context); `AddYafIdempotency_ContextThatIsNotTheUnitOfWorks_Throws` (the message names both contexts) and `AddYafIdempotency_BeforeAnyContext_Throws`; `IdempotencyStatementsCheck_WithoutStatements_Fails` and `IdempotencyStatementsCheck_WithStatements_Passes`. Each shown failing by a local break of its check | `dotnet test --project tests/Persistence.EfCore.Tests -c Release` passes; V2; V1 |
| T9 | fix(persistence): fetch one row past the page without overflow | fix | persistence | #2140 (F1, F2); `05` §3 | — | `src/Persistence.EfCore/Paging/CursorQueryableExtensions.cs`, `tests/Persistence.EfCore.PostgreSql.Tests/Paging/CursorPagingTests.cs` | low | 50 | `ToCursorListAsync_LimitIntMaxValue_ReturnsEveryRow`: `Paging:MaxLimit` and the cursor's limit at `int.MaxValue` over three rows; the page holds three and no next cursor. Fails: an empty page, or PostgreSQL refuses a negative `LIMIT`. The fetch size is `limit + 1` computed without overflow; `PagingOptions.MaxLimit` keeps its range. The assertion of line 114 asserts the keyset comparison in the second page's SQL in place of `WHERE`; shown failing by a local break that drops the `after` filter | `dotnet test --project tests/Persistence.EfCore.PostgreSql.Tests -c Release --filter-query "/*/*/CursorPagingTests/*"` (Docker) passes; V2; V1 |
| T10 | fix(http): cap a rate limit at one million permits per minute | fix | http | #2150 (F2, F3); #2152 (F2); `08` §6; research §2 | — | `src/Http/RateLimiting/RateLimitRule.cs`, `tests/Http.Tests/RateLimiting/RateLimitingTests.cs`, `docs/reference/configuration-reference.md` | low | 70 | `AddRateLimiting_PermitsAboveTheCap_FailsTheStart`: `RateLimiting:PerPrincipal:PermitsPerMinute` at 2 000 000 000; the start fails naming the key. Fails: the host starts, and the first request gets a `500` from the token bucket. Also: 0 fails, an unset `PerPrincipal` or `PerAddress` fails, 1 000 000 starts. The range is `[1, 1 000 000]`. The XML doc of `PermitsPerMinute` fits all four rules: the requests, or for `FailedCredentials` the refused credentials, a partition may have per minute, at most 1 000 000; over the limit `429` with `RateLimited`, or for `FailedCredentials` `CredentialsThrottled`. The reference is regenerated | `dotnet test --project tests/Http.Tests -c Release` passes; V4; V2; V1 |
| T11 | fix(http): reserve a failed-credential permit before a credential is checked, per Q3 | fix | http | #2152 (F1); Q3; `09` §3; `08` §6 row "Failed credentials" | — | `src/Http/Authentication/FailedCredentialThrottle.cs`, `src/Http/Authentication/BearerEvents.cs`, `src/Http/Authentication/ApiKeyAuthenticationHandler.cs`, `tests/Http.Tests/Authentication/FailedCredentialTests.cs` | high | 140 | `FailedCredentialTests.ParallelBadApiKeys_CheckAtMostTheLimit`: ten requests with unknown API keys from one address are held in the key lookup until all ten are in flight, then released; the lookup ran at most five times, and the others are `429` `core.authentication.throttled`. Fails: ten lookups. Also the same for bearer tokens, and `ValidCredentials_ReturnTheirPermits`: five valid then five bad credentials from one address are all checked. Per Q3 (a): the check takes a permit of the address's window for a presented credential; a refusal keeps it, a success returns it, and anything else keeps it. The class remarks say so. Under (b): only the remarks change, saying the limit is approximate and bounded by the requests in flight, and the test becomes a check of the remarks | `dotnet test --project tests/Http.Tests -c Release` passes; V2; V1 |
| T12 | fix(http): refuse CORS * next to other origins at start, per Q4 | fix | http | #2148; Q4; `08` §6 CORS, §7 item 6 | T10 | `src/Http/Cors/CorsSetup.cs`, `src/Http/Cors/YafCorsOptions.cs`, `tests/Http.Tests/Cors/CorsTests.cs`, `docs/reference/configuration-reference.md` | high | 50 | `CorsTests.AnyOriginWithAnotherInDevelopment_FailsTheStart`: `Cors:AllowedOrigins` `["*", "https://app.example.com"]` in Development; the start fails, naming the key and saying that `*` must be the only entry. Fails: the host starts. Also: `*` alone in Development still allows any origin; a list without `*` is unchanged. The XML doc of `AllowedOrigins` says it, and the reference is regenerated. Under (b): the policy uses `AllowAnyOrigin` when the list holds `*` in Development, and the test asserts the header for a third origin | `dotnet test --project tests/Http.Tests -c Release` passes; V4; V2; V1 |
| T13 | docs(http): say that a problem answered from an exception carries no HSTS header, per Q5 | docs | http | #2147; Q5; `08` §1, §6 HSTS; research §4 | — | `src/Http/YafHttpExtensions.cs`, `src/Http/Pipeline/TransportSecuritySetup.cs` | low | 10 | Check first: `grep -c "8.6" src/Http/YafHttpExtensions.cs` prints 0. The remarks of `UseYafHttp` and the comment of `TransportSecuritySetup` say that the exception handler comes before HSTS (`08` §1), so a problem answered from an exception has no `Strict-Transport-Security`, and that a browser keeps the policy it has noted until its max-age (RFC 6797 §8.6). Under (b): the ticket moves the two steps, with a note in `08` §1, the startup filter's order and their tests, and is tier high | The same `grep` prints 1; V2; V1 |
| T14 | fix(http): refuse a filter or cursor given twice on a list, per Q1 | fix | http | #2156; Q1; `08` §3 Collections | T13 | `src/Http/Collections/ListQueryMiddleware.cs`, `src/Http/Collections/ListQuery.cs`, `src/Http/YafHttpExtensions.cs`, `tests/Http.Tests/Collections/ListQueryTests.cs` | low | 50 | `ListQueryTests.RepeatedFilter_IsMalformed`: `?status=a&status=b` on a list that declares `status`; `400` `core.request.malformed`. Fails: the endpoint binds `"a,b"`. Also `RepeatedAfter_IsMalformed`, and a filter given once still binds. The doc of `ListQuery.Filters` says one value per filter; the remarks of `UseYafHttp` add the refusal. Under (b): no refusal; the two docs say the values are joined with a comma, and the test asserts the joined value | `dotnet test --project tests/Http.Tests -c Release` passes; V2; V1 |
| T15 | fix(http): accept the tenant's query parameter on a list | fix | http | #2156; `08` §3 (tenant, Collections) | T14 | `src/Http/Collections/ListQueryMiddleware.cs`, `tests/Http.Tests/Collections/ListQueryTests.cs` | low | 40 | `ListQueryTests.TheTenantsQueryParameter_IsAccepted`: `?tenantId=<the caller's tenant>` on a list, with the tenant read from the header; the list binds. Fails: `HttpErrors.UnknownQueryParameter`. Also: with `TenantResolution:RouteParameter` set to `tenant`, that name is accepted and `tenantId` is refused; the parameter is not among `ListQuery.Filters`. Tenant resolution has already refused another tenant's id before this check. The check reads the name from `TenantResolutionOptions` | `dotnet test --project tests/Http.Tests -c Release` passes; V2; V1 |
| T16 | test(http): cover HEAD, weak tags and tag lists of a conditional GET | test | http | #2153; `08` §3 Conditional requests | — | `tests/Http.Tests/Results/ConditionalGetTests.cs` | low | 50 | `IfNoneMatchWithTheTag_OnHead_Is304`, `IfNoneMatchWeakTagOfTheVersion_Is304`, `IfNoneMatchListWithTheTag_Is304` and `IfNoneMatchListWithoutTheTag_Is200`. Each is shown failing by a local break of its branch in the mapper. If one fails on the code as it is, the ticket stops (risks) | `dotnet test --project tests/Http.Tests -c Release` passes; V2; V1 |
| T17 | test(http): prove the order of the If-Match check and the refusals of a repeated or empty key | test | http | #2154, #2155; `08` §1, §3 | — | `tests/Http.Tests/Host/UseYafHttpTests.cs`, `tests/Http.Tests/Idempotency/IdempotencyKeyCheckTests.cs` | low | 60 | `UseYafHttp_MissingIfMatchWhenAnonymous_Is401` replaces `IfMatchRequired_ComesAfterAuthorization`, beside `UseYafHttp_MissingIfMatchWhenAuthenticated_Is412`, which reaches `412` `core.request.if_match_required`; the pair is shown failing by a local break that moves the check before authentication. `IdempotencyKeyCheckTests.TwoKeyHeaders_IsMalformedIdempotencyKey` and `AnEmptyKey_IsMalformedIdempotencyKey`, both `400` `core.idempotency.malformed_key`, are shown failing by a local break that accepts them | `dotnet test --project tests/Http.Tests -c Release` passes; V2; V1 |
| T18 | fix(http): answer a controller's unsupported content type as malformed | fix | http | #2157 (F2, F3); `08` §2, §7 item 1; research §1 | — | `src/Http.Controllers/YafControllerServiceCollectionExtensions.cs`, `tests/Http.Controllers.Tests/ControllerJsonTests.cs` | low | 50 | `ControllerJsonTests.UnsupportedContentType_IsMalformedRequest`: a `POST` with `text/plain` to an action with a body; `400` `core.request.malformed`, as minimal APIs answer it. Fails: MVC's `415` with no code. `AddYafControllers` removes MVC's `UnsupportedContentTypeFilter`, so that the error reaches the factory that already answers `MalformedRequest`. The summary names only the settings that are copied, as the remarks do | `dotnet test --project tests/Http.Controllers.Tests -c Release` passes; V2; V1 |
| T19 | feat(http): bind ListQuery as a controller action's parameter | feat | http | #2156; `08` §2, §3 Collections; research §1 | T14, T18 | `src/Http.Controllers/ListQueryModelBinder.cs`, `src/Http.Controllers/YafControllerServiceCollectionExtensions.cs`, `src/Http/Collections/ListQuery.cs`, `tests/Http.Controllers.Tests/ListQueryBindingTests.cs`, `tests/Fixtures/ParityApp.Controllers/Controllers/ItemsController.cs` | medium | 120 | `ListQueryBindingTests.AnActionsListQuery_IsTheAcceptedQuery`: an action declared with `[ListQuery]` takes `ListQuery query` and returns its sort and limit; fails: the parameter is inferred from the body, giving `400`. Also: on an action without `[ListQuery]` binding throws `InvalidOperationException`, as `BindAsync` does. An internal binder and its provider read the feature; a `BindingSourceMetadataProvider` gives `ListQuery` a source of its own. `ItemsController` takes the parameter instead of reading the feature. The docs of `ListQuery` name both styles | `dotnet test --project tests/Http.Controllers.Tests -c Release` and `dotnet test --project tests/Http.Parity.Tests -c Release` (Docker) pass; V2; V1 |
| T20 | test(http): cover the refusal of an invalid controller action registry | test | http | #2159; `08` §2 | — | `tests/Http.Controllers.Tests/RegistryRefusalTests.cs` | low | 60 | `RegistryRefusalTests.ARegistryThatIsNoRegistry_Throws` and `ARegistryWithoutAPublicParameterlessConstructor_Throws`: the convention, applied to an action whose controller's assembly names such a type in `[YafControllerActions]`, throws `InvalidOperationException` naming the type and the assembly. The assembly is a dynamic one, or a `TypeDelegator` whose `Assembly` answers the attribute. Shown failing by a local break of the check | `dotnet test --project tests/Http.Controllers.Tests -c Release` passes; V2; V1 |
| T21 | fix(analyzers): take no member of object and no Dispose as a controller action | fix | analyzers | #2161 (F1); `08` §2 (YAF8002); research §1 | — | `src/Analyzers/Endpoints/ControllerActionGenerator.cs`, `tests/Analyzers.Tests/Endpoints/ControllerActionGeneratorTests.cs` | high | 60 | `Generator_ToStringOverride_IsNoAction` and `Generator_DisposeImplementation_IsNoAction`: a controller with `public override string ToString()` and an `IDisposable.Dispose` implementation, neither sending a request, gets no YAF8002; fails: YAF8002 for each. Also: a public method named `Dispose` that implements nothing stays an action. `Actions` skips a method whose original definition is declared on `object` and the implementation of `IDisposable.Dispose`, as MVC does | `dotnet test --project tests/Analyzers.Tests -c Release` passes; V2; V1 |
| T22 | fix(analyzers): read a controller action only from the compilation's own syntax trees | fix | analyzers | #2161 (F2); `08` §2 | T21 | `src/Analyzers/Endpoints/ControllerActionGenerator.cs`, `tests/Analyzers.Tests/Endpoints/ControllerActionGeneratorTests.cs`, `tests/Analyzers.Tests/GeneratorHarness.cs` | high | 60 | `Generator_ActionInheritedFromAReferencedProject_RunsWithoutAnException`: a base controller in another compilation, referenced as a compilation reference as an IDE does it, declares a public action; the generator reports YAF8002 at the derived controller and throws nothing. Fails: `ArgumentException`, as the syntax tree is not part of the compilation. `RequestOf` and the diagnostic's location check `Compilation.ContainsSyntaxTree`. The harness takes an extra reference only if it cannot already | `dotnet test --project tests/Analyzers.Tests -c Release` passes; V2; V1 |
| T23 | fix(analyzers): look inside arrays, generic arguments and Nullable in YAF8001 | fix | analyzers | #2162; `08` §2 (YAF8001) | — | `src/Analyzers/Endpoints/EndpointInjectionAnalyzer.cs`, `tests/Analyzers.Tests/Endpoints/EndpointInjectionAnalyzerTests.cs` | high | 60 | `Analyzer_WrappedDataAccessType_IsReported`, a theory over `Session[]`, `List<Session>`, `IEnumerable<Session>` and `AggregateVersion?`: each is YAF8001; fails: none. `string[]`, `List<int>` and `int?` stay unreported. `IsDataAccess` unwraps `Nullable<T>`, array elements and the type arguments of a generic type, recursively | `dotnet test --project tests/Analyzers.Tests -c Release` passes; V2; V1 |
| T24 | fix(testing): fail the CORS startup guard when the app's services were never read | fix | testing | #2175 (F2); `15` §5 StartupGuards | — | `src/Testing.Integration/Security/StartupGuards{TEntryPoint,TDbContext}.cs` | high | 20 | Shown failing by a local break: the test app's `Program` throws before it adds its services, and `TestAppStartupGuards`'s CORS case is reported as skipped. `CorsRegistered` becomes `bool?`, null until the services are read: null fails the case with the outcome of the start, false skips it, true asserts. With the fix the break makes the case fail; the break is reverted | `dotnet test --project tests/Testing.Integration.Tests -c Release --filter-query "/*/*/TestAppStartupGuards/*"` (Docker) passes; V2; V1 |
| T25 | fix(testing): send a control body at the limit in the oversized-body case of Limits | fix | testing | #2174 (F2 of the first round); `15` §5 Limits | — | `src/Testing.Integration/Security/Limits{TEntryPoint,TDbContext}.cs`, `tests/Testing.Integration.Tests/Security/TestAppLimits.cs` | high | 60 | Shown failing by a local break: the test app's body endpoint refuses `{}` as malformed and its body limit is lifted, and `AnOversizedBodyIsRefused` still passes. The case first sends `{}` padded to exactly the limit. When that control is answered `400` `core.request.malformed`, the case is reported as skipped, with the reason that the endpoint refuses the body itself, so the limit cannot be seen. Otherwise the body one byte above must be refused. With the fix the break gives a skip; the break is reverted. The XML docs of the case and the comment of `TestAppLimits` say so | `dotnet test --project tests/Testing.Integration.Tests -c Release --filter-query "/*/*/TestAppLimits/*"` (Docker) passes, with `AnOversizedBody_IsRefused` run, not skipped; V2; V1 |
| T26 | test(testing): run the seeded page-size case of Limits on the parity app | test | testing | #2174 (tests missing); `15` §5 Limits; `05` §3 | T25 | `tests/Http.Parity.Tests/MinimalApisLimits.cs`, `tests/Http.Parity.Tests/ControllersLimits.cs` | low | 120 | `MinimalApisLimits.AHugePageSize_IsClampedOrRefused` and the same in `ControllersLimits`: the suite over each parity host, whose `SeedListAsync` creates `count` items through the app's create endpoint with the caller and returns `true`. The case runs, not skipped, and passes. Shown failing by a local break: `ListItemsQuery` passes the limit on unclamped, and the page holds three items. The three body cases run too, each as one test, as in `TestAppLimits`; a skip keeps its reason | `dotnet test --project tests/Http.Parity.Tests -c Release` (Docker) passes, with both page-size cases run; V2; V1 |
| T27 | test(testing): fail when a parity case has no forwarding test | test | testing | #2168; `08` §7 item 1 | — | `tests/Http.Parity.Tests/ForwardingTests.cs` | low | 50 | `ForwardingTests.EachCase_IsForwardedByBothHosts`, with no Docker trait: every public method of `HttpParity<,>` marked `[Fact]` or `[Theory]` has a test in `MinimalApisParity` and in `ControllersParity` whose name without underscores is the case's name; the message names the case and the class missing it. Shown failing by a local break: one forwarding test removed from each class | `dotnet test --project tests/Http.Parity.Tests -c Release --filter-not-trait "Category=Docker"` passes; V2; V1 |
| T28 | test(testing): validate the item's name in the parity application | test | testing | #2164; `08` §2 | — | `tests/Fixtures/ParityApp/Items/ItemErrors.cs`, `tests/Fixtures/ParityApp/Items/CreateItemValidator.cs`, `tests/Fixtures/ParityApp/Items/ReplaceItemValidator.cs`, `tests/Fixtures/ParityApp/Items/PatchItemValidator.cs`, `tests/Fixtures/ParityApp/Items/SubmitItemValidator.cs`, `tests/Http.Parity.Tests/ItemNameTests.cs` | low | 120 | `ItemNameTests.CreateWithANameOver200Characters_Is400`, and `PatchWithANullName_Is400`, on both hosts: `400` with the item's own code. Fails: `500` from the database. `ItemErrors` gets `NameRequired` and `NameTooLong`. Each command that sets `Name` gets a validator: not empty and at most 200 characters, as the column; for the patch only when supplied. The parity suite stays green | `dotnet test --project tests/Http.Parity.Tests -c Release` (Docker) passes; V2; V1 |
| T29 | docs(specs): give the Limits rules of 2026-12-29 and of plan 0041 notes of their own | docs | specs | #2174 (doc review of #2255); `15` §5 | T25, T26 | `docs/spec/spec/15-testing.md` | high | 15 | Check first: `grep -c "Amended 2026-12-29" docs/spec/spec/15-testing.md` prints 0. The page-size rule of 2026-12-29 (the seed hook and the second reason to skip) moves out of the note "Amended 2026-12-23" into a note "**Amended 2026-12-29**, by the owner's decisions of 2026-12-29 on #2174 (`specs/0038-m9-http-breadth/plan.md`, decision log)". The note of 2026-12-23 keeps the rest. A note for this plan says that the oversized-body case first sends a body at the limit and is skipped with a reason when that body is refused as malformed (T25), and that the repository runs the seeded case on the parity app (T26) | The same `grep` prints 1; `grep -c "0041-m9-first-followups" docs/spec/spec/15-testing.md` prints at least 1; V1 |
| T30 | docs: complete the security suites in the testing article | docs | docs | #2174 (F3), #2175 (F1), #2246 (F1); `15` §5 | T24, T25 | `docs/articles/testing.md` | low | 30 | Check first: `grep -c "Security.Limits%602" docs/articles/testing.md` prints 0. The table of the security pack gets rows for `TransportSecurity<,>` and `Limits<,>`: their cases, their skips with reasons, and the seed hook. The row and section of `StartupGuards` name the CORS case, its skip without `AddCors()`, and its failure when the app's services were never read (T24). The sentence on TLS outside Development says that TLS removes one obstacle, and that the app may need other settings, such as `Redaction:Hmac:Key` | The same `grep` prints at least 1; V3; V1 |
| T31 | docs: describe YAF8001, YAF8002 and YAF8003 in the analyzers article | docs | docs | #2161 (F3); `08` §2 | T21, T23 | `docs/articles/analyzers.md` | low | 50 | Check first: `grep -c "^## YAF800" docs/articles/analyzers.md` prints 0. One section per rule, in the form of the others: what it reports, why, an example and the fix. YAF8001 names arrays, generic arguments and `Nullable<T>` (T23); YAF8002 says that the members of `object` and `Dispose` are no actions (T21). Any summary table of the article lists them too | The same `grep` prints 3; V3; V1 |
| T32 | docs: bring the pipeline, cron and observability articles up to date | docs | docs | #2132, #2137 (F1), #2179; `04` §3; `07` §3; `08` §3 Tracing | T4 | `docs/articles/application-pipeline.md`, `docs/articles/cron-jobs.md`, `docs/articles/observability.md` | low | 15 | Check first: `grep -c "InvalidCursorException" docs/articles/application-pipeline.md` and `grep -c "yaf.idempotency.purge" docs/articles/cron-jobs.md` print 0. The boundary's row maps `InvalidCursorException` to `core.paging.invalid_cursor`. The table of cron jobs gets `yaf.idempotency.purge`, registered by `AddYafIdempotency`, `0 45 3 * * *`, which deletes expired keys of every tenant; the sentence after it no longer names the idempotency purge as not built. "Identity of a signal" says that every response carries `traceresponse`, in the format of `traceparent`, with the request's trace id, span id and flags | Both `grep`s print 1; `grep -c "traceresponse" docs/articles/observability.md` prints at least 1; V3; V1 |
| T33 | docs: correct two XML docs on JSON columns and the parity suite | docs | docs | #2141; #2170 (F1); `05` §2; `08` §7 item 1 | — | `src/Persistence.EfCore/YafDbContextServiceCollectionExtensions.cs`, `src/Testing.Integration/Http/HttpParity{TEntryPoint,TDbContext}.Access.cs` | low | 10 | Check first: `grep -c "JsonColumnAttribute" src/Persistence.EfCore/YafDbContextServiceCollectionExtensions.cs` prints 0. The remarks of `AddYafDbContext` name, among the conventions it registers, the one that stores a member marked `JsonColumnAttribute` as `jsonb`. The summary of `NoTokenIs401` drops "and the item is not created", which the case does not check | The same `grep` prints at least 1; `grep -c "the item is not created" "src/Testing.Integration/Http/HttpParity{TEntryPoint,TDbContext}.Access.cs"` prints 0; V4; V2; V1 |

## Closing summary

#2261 can close once this plan's tickets exist. Every item has a ticket, is answered by evidence (#2173), is closed as accepted, or is out of scope by the triage, as "Where each item goes" lists.
