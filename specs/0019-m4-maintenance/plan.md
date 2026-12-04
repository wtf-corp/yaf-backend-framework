# 0019 — Maintenance of M4: plan

**Spec** `specs/0000-framework/` (here `docs/spec/`): `04` §7 (elevation), `05` §4 item 3 (roles), §9 (migrator), §10 (TLS), `08` §2 (fallback policy), `09` §3 (bearer settings, the user id, the development issuer), §8 (`authz.denied`), `15` §3 and §5 (shared fixtures, the security pack), `16` §3 (the sample's paging), `18` §2 (row M4 and the notes of later milestones), ADR-0026, ADR-0029, ADR-0034. Source: issue #914, the follow-up list of plan `specs/0018-identity-tenancy/plan.md` (M4), with the issues and comments it cites (#743, #744, #745, #750, #778–#786, #882, #892) and the exit check of plan 0018 on #704; and the owner's request of 2026-12-04 (decision log). No `spec.md`: this is work of the initial build, so the plan cites the specification (`specs/AGENTS.md` rule 2) · **Status** Draft

## Approach

On 2026-12-04 the owner asked to address the findings of #914 before M4 is finalized, "so nex milestone has a clean play ground" (decision log, first row). Every item of #914 was checked against `main` at e6835c6 and given one of four verdicts: already fixed, drop, later (a milestone, or an owner decision) and now. The 28 items give 23 "now", 3 "later", 1 "drop" and 1 "already fixed" ("Where each item goes"). The "now" items become 22 tickets in seven groups:

1. **Specification, skills and records (T1–T4).**
   - T1 adds to `09` §3 the namespace and the test vector of the user id that the owner accepted on 2026-12-03 (#785), and, with Q1 (a), the development issuer without an authority.
   - T2 corrects the elevation in `yaf-use-cases` and `yaf-jobs-and-processes`, which still show the synchronous `elevation.CrossTenant("…")` (#786).
   - T3 tells implementers and the orchestrator to keep command output out of `.claude/worktrees/`, where the run left 22 log and text files.
   - T4 brings plan 0018's record in step: its ticket count and lanes (#903 F1), the place of T65's test (#778 F1) and the `--context` of P5 in its `factory:exit` block. A planner writes T4, since it edits a plan, as plan 0016's T3 did.
2. **Application (T5).** T5 makes the three flaky `ErrorCatalogStartupTests` wait for the unloaded fixtures by time, not by ten immediate rounds of the collector. It is test-only, and the assertions stay (research §1).
3. **Persistence (T6–T10).**
   - T6: the migrator refuses a connection string without `SSL Mode=VerifyFull` outside Development, as `AddYafPostgres` already does for the service's (#743).
   - T7: the runtime role keeps only `SELECT` on the migration history table (#744).
   - T8: the isolation check names the schema of a table, and its "does not exist" branch for the role gets a test (#745).
   - T9 corrects the XML docs of `OwnedEntityData` and `IOwnedEntityMemento`, which say a child has no tenant.
   - T10 builds the tenant interceptor tests' tenant-less context from `FakeExecutionContext`, which can give one since T11 of plan 0018, and removes that file's `YAF4004` section from `.editorconfig`.
4. **HTTP (T11–T13).**
   - T11: with Q1 (a), a service in Development can run on the tokens of `dotnet user-jwts` alone, with no authority (#750).
   - T12: with Q2 (a), tests pin how two provider authorities are compared.
   - T13 removes the parameter and the catch that T64 of plan 0018 left unused in `ExecutionContextMiddlewareTests`.
5. **Testing (T14–T17).**
   - T14 corrects the example of the input guard suite, which shows a host whose user cannot send a `[RequiresPermission]` command (#779, finding 2).
   - T15 gives the integration test app a privileged permission of its own, so that its revocation test no longer fakes one (T53).
   - T16 maps one tenant-scoped endpoint of the test app with the tenant in its route, so that the cross-tenant suite runs that branch end to end (T51, #892 F2).
   - T17: with Q3 (a), `YafArchitectureRuleSet.SharedTables()` becomes public, so that an app's architecture test can list its shared tables for review (`05` §4).
6. **Articles and the sample (T18–T20).**
   - T18 and T19 correct the fallback-policy sentence of the authentication and authorization articles (#780 F1). T19 also lists tenant resolution among the places that record `authz.denied` (#781 F1). T18 also says how two authorities are compared (Q2) and, with Q1 (a), that a local run needs no authority.
   - T20: with Q1 (a), the sample's README says how to run the catalog API on its own with `dotnet user-jwts`.
7. **Factory kit (T21, T22).** Both are tier high.
   - T21: the in-flight list reads a failed check of any name as failed, so that a red `build-test` is no longer "checks green" (#882, research §3).
   - T22: the plan check notes a touch that is a bare file name when a file of that name exists elsewhere in the tree.

**Where P5's fix belongs.** In plan 0018's command, through T4's plan update, not in `exit-check.mjs` (research §2). The script runs each command of a `factory:exit` block as the owner approved it, and knows nothing of EF Core. The command was wrong: the project `tests/Persistence.EfCore.PostgreSql.Tests` declares several contexts and only `CourseContext` has migrations. A plan update passes the plan gate again, and a plan with a `factory:exit` block is always flagged, so the owner approves the changed command as they approved the first. Changing the script would change an approved command without the owner seeing it.

**After T4 and T5 merge**, the orchestrator runs plan 0018's exit check on #704 again. V2, V3 and P5 failed there on e6835c6, for the flaky tests and the missing `--context`. The other seven checks passed.

**Owner decisions.** Four points need the owner's answer: Q1–Q4 under "Owner's questions". The tickets follow the recommendations; the questions table says what changes with another answer. The plan is flagged: it has tier-high tickets, a public API change (T17, Q3), a plan update of a `factory:exit` block (T4) and a `factory:exit` block of its own.

**No guard is weakened.** T5 keeps every assertion and skips no test. T10 removes an analyzer exemption. T7 narrows a grant. T6 adds a refusal. T21 and T22 make the factory stricter.

**What is not planned** ("Where each item goes", verdicts later and drop):

- `[UserScoped]` endpoints carry an `AuthorizationPolicy`, not an `IAuthorizeData`. ASP.NET Core's authorization middleware enforces it (the review of #869 traced it, and `DerivedAuthorizationTests` proves 401 and 200), so nothing is broken today. What reads `IAuthorizeData` is an API description: later, with M9's OpenAPI (`18` §2, note "M9").
- The global collection's definition class needs an `.editorconfig` exemption (T61 of plan 0018): later, in the plan that adds a second test class to `YafCollections.Global` (M6 or M7). Plan 0016's Q2 (b) already decided how: each test project declares its own file under ADR-0034.
- Cursor paging for the sample's programme (T62): later, with M9's `Cursor` (`18` §2, note "M9"; Q4).
- `INSERT` and `SELECT` only on the append-only tables (#744, second point): later, in M6, which creates `yaf_audit*`, `yaf_security_events` and `yaf_business_events`. The default privileges that T34 of plan 0018 grants would give the runtime role full DML on them, so M6's plan has to revoke it.
- The input guard suite's user holds no grant (#779, finding 2): dropped. The owner accepted `CatalogInputGuard`'s own host on 2026-12-04. T14 corrects only the example that this leaves wrong.
- The stray files in `.claude/worktrees/`: not repository content, since the folder is ignored by git. The owner deletes them by hand (Risks). T3 keeps new ones from appearing. The five locked worktrees of #875, #853, #872, #834 and #852 are gone on 2026-12-04: `git worktree list` shows the main checkout and this planner's worktree only.

Files read to decide:

- Instructions and skills: `AGENTS.md` (with the path map, "Running the factory locally", "Token economy"), `docs/spec/agents/AGENTS.root.md`, `docs/spec/agents/AGENTS.nested.md` (`specs/`), `docs/spec/factory/.claude/agents/planner.md`, the skills `yaf-writing-plans` (with its template), `yaf-commits-and-pull-requests`, `yaf-use-cases` (rule 11), `yaf-jobs-and-processes` (line 100), `yaf-implementing-tickets`, `yaf-orchestrating-work` ("Worktrees").
- Plans and issues: `specs/0016-m3-maintenance/plan.md`, `specs/0017-pre-m4-cleanup/plan.md`, `specs/0018-identity-tenancy/plan.md` (Approach, lanes, risks, T65, `factory:exit`, decision log); #914; #743, #744, #745, #750, #778–#786 with their comments; #704 (the exit check of 2026-12-04); #731, #734, #749, #756, #761, #766, #770, #773, #774, #777, #822, #837, #869, #871, #882, #886, #892, #894; the check runs of #882's head.
- Specification: `04` §7, `05` §4, §9, §10, `09` §3, `15` §3, `16` §3, `18` §2.
- Code at e6835c6: `src/Application/Errors/` (`ErrorCatalogProvider.cs`, `ErrorCatalogStartupCheck.cs`, `IErrorCatalogAssemblySource.cs`), `tests/Application.Tests/Errors/ErrorCatalogStartupTests.cs`; `src/Persistence.EfCore.PostgreSql/YafPostgresServiceCollectionExtensions.cs`, `Migrator/PostgresDatabaseMigrator{TContext}.cs`, `Tenancy/RoleGrants.cs`, `Tenancy/IsolationCheck.cs`, the tests in `tests/Persistence.EfCore.PostgreSql.Tests/Migrator/`; `src/Persistence.EfCore/OwnedEntityData.cs`, `src/Domain/Mementos/IOwnedEntityMemento.cs`; `tests/Persistence.EfCore.Tests/Tenancy/TenantInterceptorTests.cs`, `Interceptors/StampingInterceptorTests.cs`, `tests/Application.Tests/Context/ExecutionContextTests.cs`, `src/Testing/FakeExecutionContext.cs`, `src/Analyzers/Context/ExecutionContextAnalyzer.cs`, `.editorconfig`; `src/Http/YafHttpExtensions.cs`, `src/Http/Authentication/JwtAuthOptionsValidation.cs`, `ProviderSelection.cs`, `JwtBearerSetup.cs`, `DevelopmentIssuer.cs`, `TenantResolution.cs`, `UserIdDerivation.cs`, `tests/Http.Tests/Authentication/BearerStartupTests.cs`, `ExecutionContextMiddlewareTests.cs`; `src/Testing.Integration/Security/InputGuard{TEntryPoint,TDbContext}.cs`, `src/Testing/YafArchitectureRuleSet.cs`, `src/Testing/PublicAPI.Unshipped.txt`, `tests/Testing.Tests/Architecture/SharedTableRulesTests.cs`, `tests/Fixtures/IntegrationTestApp/` (`Authorization/`, `Notes/NoteEndpoints.cs`), `tests/Testing.Integration.Tests/Security/` (the revocation and cross-tenant tests, `authorization.approved.txt`), `samples/conference/tests/Catalog/Api.IntegrationTests/Security/CatalogInputGuard.cs`, `samples/conference/README.md`; `docs/articles/authentication.md`, `authorization.md`, `testing.md`.
- Factory kit: `policy.json`, `inflight.mjs`, `gates.mjs`, `guards.mjs`, `plan.mjs`, `plan-check.mjs`, `plan-deps.mjs`, `docs/spec/factory/README.md`, `docs/maintainers/factory-setup.md` ("Required checks").

### Where each item goes

The items of #914, in its order. "Fixed" means fixed on e6835c6.

| # | Item of #914 | Verdict | Ticket or reason |
|---|---|---|---|
| 1 | Flaky `ErrorCatalogStartupTests` | now | T5 (research §1) |
| 2 | #743: migrator connection string not checked for `VerifyFull` | now | T6 |
| 3 | #744: runtime role has DML on the migration history; append-only tables | now | T7 for the history table. The append-only tables are later (M6; "What is not planned") |
| 4 | #745: the role's "does not exist" branch untested; table messages lack the schema | now | T8 |
| 5 | #750: Development still needs an authority | now, Q1 | T11, with T1, T18 and T20 |
| 6 | `[UserScoped]` endpoints carry no `IAuthorizeData` | later | M9 (OpenAPI); enforcement is correct today |
| 7 | How duplicate authorities are normalised | now, Q2 | T12, T18 |
| 8 | `SharedTables()` is internal | now, Q3 | T17 |
| 9 | T64: `withAuthentication` unused, and a catch | now | T13 |
| 10 | T61: the global collection needs an `.editorconfig` exemption | later | The plan that adds a second class to `YafCollections.Global` (M6 or M7), as plan 0016 Q2 (b) decided |
| 11 | T80: its `.editorconfig` entries are not exercised | now | Since T18 of plan 0018, `YAF4004` is an error, so the build exercises each section: removing one fails that file. One of the three is no longer needed (T10) |
| 12 | T62: offset paging; the cursor row of `16` §3 | later, Q4 | M9's `Cursor` |
| 13 | T53: the privileged permission is faked for the revocation suite | now | T15 |
| 14 | T51: "no rows change" only proven by T66; the route-tenant side does not run on the catalog | now | T16 for the route side. The "no rows change" side is proven on the catalog's writing endpoints by T66 (#779), which is where it can fail |
| 15 | T66: the input guard suite cannot run on a `[RequiresPermission]` command | drop | The owner accepted `CatalogInputGuard`'s host on 2026-12-04 (#779). T14 corrects the suite's example |
| 16 | #780 F1: `AddAuthentication()` said to set the fallback policy | now | T18, T19 |
| 17 | #781 F1: tenant resolution missing from the `authz.denied` list | now | T19 |
| 18 | #785 F1: `09` §3 lacks the namespace and test vector | now | T1 |
| 19 | #786: two skills show `elevation.CrossTenant("…")` | now | T2 |
| 20 | #778 F1: the anonymous-context test's class | now | T4 |
| 21 | The docs of `OwnedEntityData` | now | T9 |
| 22 | Running the catalog API locally needs an `Auth:Jwt` section | now, Q1 | T20 (with Q1 (b): later, M13's development issuer of the AppHost, `18` §2 note) |
| 23 | Plan 0018: "86 tickets"; T87–T91 missing from the lanes | now | T4. The lane lists of "Tickets" do name T87–T91; the list in the Approach and the risks row do not |
| 24 | `inflight.mjs` reported #882 green with `build-test` failed | now | T21 (research §3) |
| 25 | P5 needs `--context` | now | T4 (research §2) |
| 26 | Bare file names in plan touch lists | now | T22 |
| 27 | Stray files under `.claude/worktrees/` | now | T3 prevents new ones. The 22 files there are local and ignored by git, so no ticket deletes them; the owner does (Risks) |
| 28 | Five merged worktrees still locked | fixed | None is left on 2026-12-04 |

### Alternatives rejected

| Alternative | Why not |
|---|---|
| P5 fixed in `exit-check.mjs` | The script runs approved commands as written and knows no tool. Changing it would change an approved command without the owner seeing it (research §2) |
| T5 by skipping the tests, removing `IsCollected`, or running the class without tiered compilation | Skipping or removing weakens a guard (hard rule 1). Switching off tiered compilation changes the runtime for the whole project and hides the cause (research §1) |
| T5 by raising the number of immediate rounds | The failures need time to pass, not more collections; 18 loaded runs needed at most three rounds 20 ms apart (research §1) |
| T7 also revoking `SELECT` on the history table | The readiness check of `05` §9 ("their readiness check fails while migrations are pending", M5) reads which migrations were applied, as the runtime role |
| T8 removing the "does not exist" branch, which T34's grant makes unreachable today | The check is the last line of `09` §1 S5 and must not rely on the order of the migrator's steps. It fails closed; T8 tests it by calling the check directly |
| T10 for all three `YAF4004` sections | `ExecutionContextTests` tests the scope factory and needs real seeds; `StampingInterceptorTests` needs an accessor without a context, which `FakeExecutionContext` cannot give |
| T22 as a problem of the plan gate, not a note | Plan 0018 alone has 49 bare names in its touches, written as "the same folder as the path before". As a problem, every later update of such a plan, T4 among them, would fail the gate. A note makes the planner fix or explain new ones |
| T21 by adding the four `ci.yml` job names to `JOBS`, or a policy field listing them | Names of one repository's workflow in the kit, or a new guard-file field to keep in step. `newestChecks` already reads only the checks of the app the ruleset accepts, so "any failed check" is the rule the ruleset applies |
| T18 and T19 as one ticket | Two files; separate tickets let T19 merge while T18 waits for T11 |
| T2 and T3 as one ticket per file | Each pair is one correction, a line or two, in two skills. Split, they would only queue the same review twice |
| The plan-0018 corrections (T4) spread over three tickets | They are one file, and two tickets never touch one file |

## Affected packages

| Layer | Package / area | Change |
|---|---|---|
| Core | none | none |
| Domain | `YAF.Domain` | The XML docs of `IOwnedEntityMemento` (T9) |
| Application | none | none (T5 changes a test only) |
| Infrastructure | none | none |
| Persistence | `YAF.Persistence.EfCore`, `YAF.Persistence.EfCore.PostgreSql` | The migrator's TLS check (T6); the grant on the history table (T7); the isolation check's messages (T8); the XML docs of `OwnedEntityData` (T9) |
| Http | `YAF.Http` | Development on the development issuer alone (T11, Q1) |
| Adapters | none | none |
| Testing (`Testing`, `Testing.Integration`) | `YAF.Testing`, `YAF.Testing.Integration` | `SharedTables()` public (T17, Q3); the input guard suite's example (T14) |
| Analyzers | none | none |
| Sample | `samples/conference/README.md` | Running the catalog API on its own (T20, Q1) |
| Templates | none | none (M13) |
| Docs | `docs/articles/`; `docs/spec/` | `authentication.md` (T18), `authorization.md` (T19), `testing.md` (T17); `09` (T1); skills `yaf-use-cases`, `yaf-jobs-and-processes` (T2), `yaf-implementing-tickets`, `yaf-orchestrating-work` (T3) |
| Tests and fixtures (not a layer) | `tests/` | T5, T10, T12, T13, T15, T16 |
| Plans (not a layer) | `specs/0018-identity-tenancy/plan.md` | "What T4 changes" |
| Build and guards (not a layer) | `.editorconfig` | One section removed (T10) |
| Factory (not a layer) | `docs/spec/factory/.github/factory/` | `inflight.mjs` (T21), `plan-deps.mjs` and `plan-check.mjs` (T22), and their tests |

## Public API, schema and error-code delta

- **Added** in `src/Testing/PublicAPI.Unshipped.txt` (T17, Q3 (a)): `YAF.Testing.YafArchitectureRuleSet.SharedTables() -> System.Collections.Generic.IReadOnlyList<string!>!`. The method exists as `internal` on e6835c6 and keeps its behaviour.
- **Changed**, with no line in an approved file:
  - The migrator throws `InvalidOperationException` naming `ConnectionStrings:<name>-migrator` when, outside Development, that connection string does not set `SSL Mode=VerifyFull` (T6).
  - The runtime role no longer has `INSERT`, `UPDATE` or `DELETE` on the migration history table (T7).
  - The isolation check's messages name a table as `<schema>.<table>` (T8).
  - With Q1 (a), the bearer settings may leave out `Auth:Jwt:Authority` and `Audiences` in Development when a key of `dotnet user-jwts` is configured (T11). No configuration key is added or renamed.

No error code, contract, configuration key, telemetry name, migration or dependency changes. Removing the `.editorconfig` section of T10 is not an `editorconfig` entry: ADR-0034 declares added sections only.

Breaking: no. Nothing is released: `origin` has no tag on 2026-12-04, and the line T17 adds is unshipped. T6 refuses only what `09` §1 and `05` §10 already forbid for the service's own connection.
New dependency: no.

```factory:delta
{ "publicApi": ["YAF.Testing.YafArchitectureRuleSet.SharedTables() -> System.Collections.Generic.IReadOnlyList<string!>!"], "schema": [], "errorCodes": [], "contracts": [], "configuration": [], "telemetry": [], "dependencies": [], "editorconfig": [] }
```

## Schema and migration plan

None. T7 changes a grant that the migrator makes after migrating; no migration changes.

## What T1 writes

In `docs/spec/spec/09-security.md` §3. Each change carries a note `> **Amended <date>**, by the owner's decisions (`specs/0019-m4-maintenance/plan.md`, decision log): …`, as plans 0016 and 0018 marked theirs.

- **The user id** (#785 F1). A note below the amendment of the user id (Q7 of plan 0018): the fixed namespace is the 16 bytes `b4e8c873aff35a47f322d34be2a04206`, and the test vector is issuer `https://id.example.test/` with subject `user-0001`, giving `d0699ed9-7c2e-8a9a-b625-4c6c80dffcbf`. Source: plan 0018, decision log of 2026-12-03, and `src/Http/Authentication/UserIdDerivation.cs`.
- **The development issuer without an authority** (Q1 (a)). A note below the amendment of the development issuer (Q2 of plan 0018): in Development, when a key of `dotnet user-jwts` is configured, `Auth:Jwt:Authority` and `Audiences` may be left out; the service then accepts only that tool's tokens. Outside Development nothing changes. With Q1 (b) this note is not written.

## What T4 changes

In `specs/0018-identity-tenancy/plan.md`, as on e6835c6. The keys named here are **plan 0018's** rows.

- The Approach (line 7): "86 tickets" becomes "92 tickets", and the lane list adds T87 to HTTP, T88, T89 and T91 to persistence, and T90 to testing (#903 F1).
- The risks row "86 tickets with long serial chains" (line 332): "92 tickets" (#903 F1).
- Row T65 (line 628), Verify: `WebApplicationFactoryTests.RequestWithoutAToken_GetsAnAnonymousContext` becomes `RequestContextTests.RequestWithoutAToken_GetsAnAnonymousContext`, the class the test is in (#778 F1).
- The `factory:exit` block, check P5: the second command becomes `dotnet ef migrations has-pending-model-changes --project tests/Persistence.EfCore.PostgreSql.Tests --context CourseContext` (research §2). The other two commands and every other check stay as they are.
- A decision-log row dated on the day T4 is written. It says that these places now record what merged, and cites this plan.

No other row, no ticket key and no other part of the delta changes. The planner who writes T4 runs `plan-check.mjs` on plan 0018 before and after, and the pull request shows that it reports no new problem.

## Test strategy

There are no requirements `R…`. The targets are the sections cited above and the items of #914.

| What must be true | Section / item | Ticket | Level | Test project / check |
|---|---|---|---|---|
| `09` §3 records the user id's constants, and Q1's answer | `09` §3; #785 | T1 | documentation check | T1's verify |
| The skills show the asynchronous elevation | `04` §7; #786 | T2 | documentation check | T2's verify; V4 |
| Agents keep command output out of `.claude/worktrees/` | #914 item 27 | T3 | documentation check | T3's verify; V4 |
| Plan 0018 records what merged, and P5 checks one context | #903 F1, #778 F1; research §2 | T4 | documentation check | T4's verify; `plan-check.mjs` on plan 0018 |
| The startup check tests pass under load, and still prove that the fixtures unload | `03` §2.1; research §1 | T5 | unit, under load | `Application.Tests`, six runs at once |
| The migrator refuses an unencrypted connection outside Development | `05` §10; `09` §1; #743 | T6 | integration (PostgreSQL) | `Persistence.EfCore.PostgreSql.Tests` |
| The runtime role can read the migration history and not write it | `05` §4 item 3; `09` §1 S5; #744 | T7 | integration (PostgreSQL) | `Persistence.EfCore.PostgreSql.Tests` |
| The isolation check names schema and table, and refuses a missing role | `05` §9; `09` §1 S5; #745 | T8 | integration (PostgreSQL) | `Persistence.EfCore.PostgreSql.Tests` |
| The child data class's docs say its row carries the tenant | `05` §4 item 1 | T9 | documentation check | T9's verify |
| One `YAF4004` exemption fewer, and the build still clean | `04` §7; ADR-0034 | T10 | build, unit | `Persistence.EfCore.Tests`; the Release build |
| Development runs on the development issuer alone; other environments still need an authority | `09` §3 as amended by T1; #750; Q1 | T11 | integration (in-process host) | `Http.Tests` |
| Two authorities that differ only by a trailing slash or the host's case are one | `09` §3; Q2 | T12 | integration (in-process host) | `Http.Tests` |
| The execution context tests carry no dead code | #914 item 9 | T13 | unit | `Http.Tests` |
| The input guard suite's docs show a host that can send the command | `15` §5; #779 | T14 | documentation check | T14's verify; the Release build |
| The revocation suite runs on a privileged permission the test app declares | `15` §5; `09` §4 | T15 | integration (Docker) | `Testing.Integration.Tests` |
| The cross-tenant suite runs its route-tenant branch end to end | `15` §5; #892 F2 | T16 | integration (Docker) | `Testing.Integration.Tests` |
| An app can list its shared tables | `05` §4; Q3 | T17 | unit | `Testing.Tests` |
| The two articles say who sets the fallback policy, how authorities are compared, and every place that records `authz.denied` | `08` §2; `09` §8; #780, #781 | T18, T19 | documentation check | their verify |
| The README says how to run the catalog API on its own | `16` §4; Q1 | T20 | documentation check | T20's verify |
| A failed check of any name stops "checks green" | ADR-0029; #882 | T21 | factory unit | `tests/inflight.test.mjs` |
| A bare file name in a plan's touches is noted | #914 item 26 | T22 | factory unit | `tests/plan-deps.test.mjs` |

**Tests of code that already works** (T8's missing role, T12): a test written for behaviour that already exists passes at once. Its failure is shown by a local break, reverted before the commit, and the pull request names the break and the failure it gave (plans 0008, 0012 and 0016).

## Risks and rollback

| Risk | Likelihood | Mitigation | Rollback |
|---|---|---|---|
| T5's wait hides a real leak | Low | The assertion is unchanged and fails after the time limit; the limit is seconds, and the trial needed at most 60 ms (research §1) | Revert T5 |
| T5 makes a slow machine's run longer | Low | The wait ends as soon as the reference is dead; only a leak waits the full limit | Revert T5 |
| T6 stops a migrator that runs outside Development without TLS today | Low | Nothing is released; the sample's and the fixtures' migrators run in Development; the message names the key | Revert T6 |
| T7 breaks a reader of the history table as the runtime role | Low | `SELECT` stays; nothing in YAF writes the table as the runtime role | Revert T7 |
| T11 lets a service start in Development with no real identity provider | Medium | Only when a key of `dotnet user-jwts` is configured, which already fails startup outside Development (T38 of plan 0018); the tests of T11 pin that other environments still need an authority | Revert T11 |
| T15 changes the behaviour other test-app suites see for `/notes/export` | Low | A privileged permission is only never cached; T15's verify runs the whole `Testing.Integration.Tests` project | Revert T15 |
| T16's new route changes the test app's approved inventory | Certain | One line is added, read line by line before it is approved; no existing line changes | Revert T16 |
| T21 lists a pull request as `gate-failed` for a failure the owner considers harmless | Low | It reads only the gates bot's checks, the ones the ruleset requires or the kit posts; GitHub would not merge such a pull request either | Revert T21 |
| T4 edits a merged plan's Tickets table, which re-runs `factory-tickets.yml` | Low | Only T65's Verify text changes; `create-tickets.mjs` creates no marker twice and moves no closed issue (plan 0012, Approach) | Revert T4 |
| Eleven tier-high tickets wait for the owner | Certain | All are small (at most 150 lines); the tier-low tickets run meanwhile | — |
| The 22 stray files stay in `.claude/worktrees/` | Certain | The owner deletes them in their own terminal: `cd .claude/worktrees && rm -f agent-*.txt t*.txt t*.log plan769.md test769.log`, and `rm -rf p3-244-before p3-244-after` once `git worktree list` does not name them | — |

## Verification commands

Git Bash, repository root, on the ticket's branch; `BASE` is `origin/main`.

V1, every ticket: `git diff --name-only $BASE...HEAD` lists only the ticket's touches; `node docs/spec/factory/.github/factory/size.mjs $BASE HEAD` stays at the estimate or below and within 400; `node .github/scripts/sync-references.mjs --check` and `node .github/scripts/validate-instructions.mjs` exit 0.

V2, every code and test ticket, expected 0 warnings, 0 errors, all tests passing (Docker running for the categories Docker and E2E):

    dotnet restore YAF.slnx && dotnet build YAF.slnx -c Release --no-restore && dotnet test --solution YAF.slnx -c Release --no-build

V3, every ticket that changes a factory script, expected all passing with the counts of `$BASE` plus the new tests:

    node --test "docs/spec/factory/.github/factory/tests/*.test.mjs" && node --test ".github/scripts/tests/*.test.mjs"

V4, every ticket that changes a skill (T2, T3): `node .github/scripts/sync-references.mjs` changes nothing after the commit.

The whole plan, on `main` after the last ticket: `node docs/spec/factory/.github/factory/exit-check.mjs specs/0019-m4-maintenance/plan.md --post` runs the block below, checks that every ticket is closed and that the `ci.yml` run of the commit passed, and posts the result on the epic. Then plan 0018's exit check runs again on #704.

```factory:exit
{
  "criteria": [
    {"text":"The full solution passes with and without Docker (#914 item 1; T5)","checks":["V2","V3"]},
    {"text":"The startup check tests pass under load (#914 item 1; T5)","checks":["E1"]},
    {"text":"Plan 0018's P5 checks the one context that has migrations, and it passes (#914 item 25; T4)","checks":["E2"]},
    {"text":"The specification, the skills and the articles say what M4 built (#785, #786, #780, #781; T1, T2, T18, T19)","checks":["E3"]},
    {"text":"The kit reads every failed check and notes bare file names (#882, #914 item 26; T21, T22)","checks":["V4"]},
    {"text":"The plan still passes the plan gate's checks","checks":["PC"]}
  ],
  "checks": [
    {"id":"V2","title":"restore, build and all tests, with Docker","run":"dotnet restore YAF.slnx && dotnet build YAF.slnx -c Release --no-restore && dotnet test --solution YAF.slnx -c Release --no-build","expect":0},
    {"id":"V3","title":"all tests without Docker","run":"dotnet test --solution YAF.slnx -c Release --no-build --filter-not-trait \"Category=Docker\"","expect":0},
    {"id":"E1","title":"Application.Tests, six runs at once, twice","run":"d=$(mktemp -d)\nfor r in 1 2; do for i in 1 2 3 4 5 6; do dotnet test --project tests/Application.Tests -c Release --no-build > \"$d/run$r-$i.log\" 2>&1 & done; wait; done\ntest \"$(grep -l 'failed: 0' \"$d\"/run*.log | wc -l)\" = 12; r=$?\nrm -rf \"$d\"; exit $r","expect":0},
    {"id":"E2","title":"P5 of plan 0018 with --context","run":"grep -q -- '--project tests/Persistence.EfCore.PostgreSql.Tests --context CourseContext' specs/0018-identity-tenancy/plan.md && dotnet tool restore && dotnet ef migrations has-pending-model-changes --project tests/Persistence.EfCore.PostgreSql.Tests --context CourseContext","expect":0},
    {"id":"E3","title":"the corrected texts","run":"grep -q 'b4e8c873aff35a47f322d34be2a04206' docs/spec/spec/09-security.md && ! grep -rq 'elevation.CrossTenant(\"' docs/spec/agents/skills && ! grep -q 'It also sets the fallback policy' docs/articles/authentication.md && ! grep -q 'AddAuthentication(). sets the fallback policy' docs/articles/authorization.md","expect":0},
    {"id":"V4","title":"factory kit and script tests","run":"node --test \"docs/spec/factory/.github/factory/tests/*.test.mjs\" && node --test \".github/scripts/tests/*.test.mjs\"","expect":0},
    {"id":"PC","title":"plan-check of this plan","run":"node docs/spec/factory/.github/factory/plan-check.mjs specs/0019-m4-maintenance/plan.md --base HEAD","expect":0}
  ]
}
```

## Owner's questions

Each is put to the owner with a recommendation; the tickets follow it. The owner answers at the plan review.

| # | Question | Options | Recommendation | Tickets | Changes with another answer |
|---|---|---|---|---|---|
| Q1 | **#750: Development still needs an authority.** With a key of `dotnet user-jwts` configured, `JwtAuthOptionsValidation` still requires `Auth:Jwt:Authority` and an audience, so a service run on its own needs an identity provider too. `09` §3 names the tool "for a service run on its own" | (a) In Development, when a key of the tool is configured, the authority and audiences may be left out; the service then accepts only the tool's tokens. Outside Development nothing changes. (b) Keep the requirement, and say so in the articles | **(a).** It is what `09` §3 and plan 0018's Q2 meant: without it the tool is of no use without an identity provider. The relaxation is bounded by the existing refusal of the tool's key outside Development | T1 (second note), T11, T18 (one sentence), T20 | (b): T11 and T20 are dropped, T1 writes only its first note, and T18 says instead that a local run needs an authority as well |
| Q2 | **How two provider authorities are compared** (#837 F2, #914). The check of T37 compares `Uri.AbsoluteUri` with one trailing slash trimmed, ordinally: scheme and host in lower case and a default port dropped, by `Uri`; the path compared exactly. Nothing documents or pins that | (a) Keep it, document it and pin it with tests. (b) Compare more loosely, the path too without regard to case. (c) Compare the configured strings exactly | **(a).** It matches how the policy scheme selects a provider by the token's issuer (`ProviderSelection.Normalize`), so the startup check refuses exactly the pairs the selection could not tell apart. A looser rule would refuse pairs the selection keeps apart; an exact one would let `https://id/` and `https://id` both start and then collide | T12, T18 (one sentence) | (b) or (c): T12 becomes a change of `src/Http/Authentication/ProviderSelection.cs` and its tests, tier high, about 40 lines |
| Q3 | **`YafArchitectureRuleSet.SharedTables()` is internal** (#731). `05` §4: tables shared across tenants are marked with a reason, and "an architecture test lists them for review". An app cannot call the method | (a) Make it public, unchanged. (b) Keep it internal until M13's template, which "includes" the row-level security helper and would include this. (c) Fold the list into `Violations()` | **(a).** It is the one way an app can write the test `05` §4 asks for; the method exists, with its test. (c) would mix a list for review with failures | T17 | (b): T17 is dropped and the delta block is empty. (c): T17 changes `Violations()` instead, with no public API line |
| Q4 | **The sample's programme pages by offset** (T62 of plan 0018), while `16` §3 names "paged list with cursor" | (a) Keep offset until M9 builds `Cursor` (`18` §2, note "M9"), then the programme moves to it. (b) A cursor of the sample's own now | **(a).** The build plan already places `Cursor` paging in M9; a sample-only cursor now would be replaced then | none | (b): a sample ticket of about 120 lines, tier low |

## Research

[research.md](./research.md) records:

- §1: the flaky `ErrorCatalogStartupTests`: where they failed, the reproduction under load, the cause, the trial of T5's wait and the documented behaviour of collectible load contexts (T5).
- §2: P5's failure, the contexts of the test project, and why the fix belongs in plan 0018 (T4).
- §3: the check runs of #882 and what `inflight.mjs` reads (T21).

Everything else relied on is in this repository: the code and scripts listed under "Approach".

## Decision log

| Date | Decision | Reason | By |
|---|---|---|---|
| 2026-12-04 | **Owner's request:** "before M4 is finalized, i'd like to address the findings in #914, so nex milestone has a clean play ground" | Given to the orchestrator in the owner's own message of 2026-12-04 and relayed to the planner | Human owner, 2026-12-04 |
| 2026-12-04 | Folder `0019-m4-maintenance`, branch `docs/0019-m4-maintenance` | Next free number; the branch name is the orchestrator's brief | Planner |
| 2026-12-04 | Scope: every item of #914, each triaged against e6835c6 ("Where each item goes"); 23 now, 3 later, 1 drop, 1 already fixed | The owner's request | Planner |
| 2026-12-04 | P5 is fixed in plan 0018's `factory:exit` block by T4, not in `exit-check.mjs` | The owner approves every exit command through the plan gate; the script is tool-neutral (research §2) | Planner |
| 2026-12-04 | T5 waits by time for the unloaded fixtures; no test is skipped and no assertion changes | Reproduced under load and fixed in a trial (research §1); hard rule 1 | Planner |
| 2026-12-04 | T7 keeps `SELECT` on the history table; the append-only tables wait for M6 | The readiness check of `05` §9 reads the history; the tables do not exist before M6 | Planner |
| 2026-12-04 | T8 keeps the role's "does not exist" branch and tests it by calling the check directly | It fails closed and must not depend on the order of the migrator's steps (#745 question) | Planner |
| 2026-12-04 | T6 is declared tier high, above the floor it would get | It adds a TLS control of `05` §10 and `09` §1 to the migrator; the owner sees it | Planner |
| 2026-12-04 | T22 reports a note, not a problem | Plan 0018 has 49 bare names written as sibling shorthand; a problem would block every update of such a plan, T4's among them | Planner |
| 2026-12-04 | T21 treats a failed check of any name from the accepted app as failed, except the reviews, a flagged plan gate and `factory/human-approval`, which have rows of their own | The rule GitHub applies to required checks; no repository-specific names in the kit (research §3) | Planner |
| 2026-12-04 | Q1–Q4 are put to the owner with recommendations; the tickets follow them | Decisions only the owner makes | Planner |
| 2026-12-04 | The keys T33–T35, T37, T38, T51, T53, T61, T62, T64–T66, T75, T80 and T87–T92, and T11 and T18 wherever the text says "of plan 0018", are plan 0018's: in the Approach, the tables, "What T4 changes" and `research.md` | `plan-check.mjs` notes them as keys this plan does not have, or would read them as citations of its own keys; the text says whose they are | Planner |

## Deviations from the specification

None. T1 amends `09` §3 with the owner's answer to Q1 before T11 implements it: T11 depends on T1.

## Tickets

T1–T10, T12–T17, T19, T21 and T22 can start at once, at most three implementers at a time. T11 follows T1 (`09` §3 as amended). T18 and T20 follow T11. No two tickets share a file. Each tier-high ticket waits for the owner's approving review; T1, T2 and T3 are code-owned. T4 is written by a planner, not an implementer, since it edits a plan. T11, T12, T17 and T20 depend on the owner's answers to Q1–Q3 (see "Owner's questions"); T1 and T18 each carry one sentence that depends on Q1 or Q2. No ticket changes `.github/workflows/`. T6 is declared above the floor `plan-check.mjs` computes, on purpose (decision log).

| Key | Title | Type | Area | Requirements | Depends on | Touches | Tier | Size | Failing test first | Verify |
|---|---|---|---|---|---|---|---|---|---|---|
| T1 | docs(specs): record the user id constants and Q1 in the security specification | docs | specs | `09` §3; #785 F1; plan 0018 decision log 2026-12-03; Q1; "What T1 writes" | — | `docs/spec/spec/09-security.md` | high | 8 | `grep -c "b4e8c873aff35a47f322d34be2a04206" docs/spec/spec/09-security.md` prints 0, and `grep -c "0019-m4-maintenance" docs/spec/spec/09-security.md` prints 0 | `f=docs/spec/spec/09-security.md; grep -q "b4e8c873aff35a47f322d34be2a04206" $f && grep -q "d0699ed9-7c2e-8a9a-b625-4c6c80dffcbf" $f && grep -q "0019-m4-maintenance" $f` exits 0; with Q1 (a), the note on the development issuer names `Auth:Jwt:Authority`; V1 |
| T2 | docs(agents): show the asynchronous elevation in the use-case and job skills | docs | agents | `04` §7 as amended (Q5 of plan 0018); #786 | — | `docs/spec/agents/skills/yaf-use-cases/SKILL.md`, `docs/spec/agents/skills/yaf-jobs-and-processes/SKILL.md` | high | 4 | `grep -rc 'elevation.CrossTenant("' docs/spec/agents/skills/yaf-use-cases/SKILL.md docs/spec/agents/skills/yaf-jobs-and-processes/SKILL.md` prints 1 for each | `! grep -rq 'elevation.CrossTenant("' docs/spec/agents/skills && grep -q "CrossTenantAsync" docs/spec/agents/skills/yaf-use-cases/SKILL.md && grep -q "CrossTenantAsync" docs/spec/agents/skills/yaf-jobs-and-processes/SKILL.md` exits 0; V4; V1 |
| T3 | docs(agents): keep command output out of the worktrees folder | docs | agents | #914 item 27; `yaf-orchestrating-work` ("Worktrees") | — | `docs/spec/agents/skills/yaf-implementing-tickets/SKILL.md`, `docs/spec/agents/skills/yaf-orchestrating-work/SKILL.md` | high | 6 | `grep -c ".claude/worktrees/" docs/spec/agents/skills/yaf-implementing-tickets/SKILL.md docs/spec/agents/skills/yaf-orchestrating-work/SKILL.md` prints 0 for each. Each skill gains one sentence: output kept as evidence goes to a file outside the repository, such as the system's temporary directory, never next to the worktree, since `.claude/worktrees/` holds worktrees only | `grep -q ".claude/worktrees/" docs/spec/agents/skills/yaf-implementing-tickets/SKILL.md && grep -q ".claude/worktrees/" docs/spec/agents/skills/yaf-orchestrating-work/SKILL.md` exits 0; V4; V1 |
| T4 | docs(specs): bring plan 0018's record and its P5 check in step | docs | specs | #903 F1; #778 F1; #914 item 25; research §2; "What T4 changes"; `yaf-writing-plans` rule 12 | — | `specs/0018-identity-tenancy/plan.md` | low | 15 | `grep -c "86 tickets" specs/0018-identity-tenancy/plan.md` prints 2, and `grep -c -- "--context CourseContext" specs/0018-identity-tenancy/plan.md` prints 0 | `p=specs/0018-identity-tenancy/plan.md; ! grep -q "86 tickets" $p && grep -q -- "--project tests/Persistence.EfCore.PostgreSql.Tests --context CourseContext" $p && ! grep -q "WebApplicationFactoryTests.RequestWithoutAToken" $p && grep -q "0019-m4-maintenance" $p` exits 0; `node docs/spec/factory/.github/factory/plan-check.mjs specs/0018-identity-tenancy/plan.md` reports no new problem; V1 |
| T5 | test(application): wait for the unloaded error fixtures by time | test | application | `03` §2.1; #914 item 1; research §1; hard rule 1 (no skip) | — | `tests/Application.Tests/Errors/ErrorCatalogStartupTests.cs` | low | 15 | Check first: `grep -c "round < 10" tests/Application.Tests/Errors/ErrorCatalogStartupTests.cs` prints 1, and six runs of `tests/Application.Tests` at once, twice (the command of E1), give at least one failed run. `IsCollected` collects, waits for finalizers and pauses between rounds until the reference is dead or a limit of seconds has passed; its assertions and the four tests stay | `! grep -q "round < 10" tests/Application.Tests/Errors/ErrorCatalogStartupTests.cs && ! grep -qE "Skip\|Explicit" tests/Application.Tests/Errors/ErrorCatalogStartupTests.cs` exits 0; E1 of the exit block exits 0, three times; V2; V1 |
| T6 | fix(persistence): require an encrypted migrator connection outside Development | fix | persistence | `05` §9, §10 (`SslMode=VerifyFull`); `09` §1; #743 | — | `src/Persistence.EfCore.PostgreSql/Migrator/PostgresDatabaseMigrator{TContext}.cs`, `src/Persistence.EfCore.PostgreSql/YafPostgresServiceCollectionExtensions.cs`, `tests/Persistence.EfCore.PostgreSql.Tests/Migrator/MigratorTests.cs` | high | 50 | `MigratorTests.Migrate_OutsideDevelopmentWithoutVerifyFull_FailsNamingTheKey` (environment `Production`, the container's connection string) — fails: the migrator migrates. The refusal comes before any connection; `Migrate_AppliesTheMigrationsAsTheMigratorRole` (Development) still passes. The remarks of `AddYafPostgres` say so | `dotnet test --project tests/Persistence.EfCore.PostgreSql.Tests -c Release` (Docker) → passes; V2; V1 |
| T7 | fix(persistence): let the runtime role only read the migration history | fix | persistence | `05` §4 item 3; `09` §1 S5; #744 F2 and the re-review of #878 | — | `src/Persistence.EfCore.PostgreSql/Tenancy/RoleGrants.cs`, `tests/Persistence.EfCore.PostgreSql.Tests/Migrator/RoleGrantTests.cs` | high | 35 | `RoleGrantTests.RuntimeRole_MayOnlyReadTheMigrationHistory` (`has_table_privilege` of the runtime role on the history table the context names: `SELECT` true; `INSERT`, `UPDATE`, `DELETE` false) — fails: `INSERT` is granted. The grant stays in its one transaction and its constant command texts | `dotnet test --project tests/Persistence.EfCore.PostgreSql.Tests -c Release` (Docker) → passes; V2; V1 |
| T8 | fix(persistence): name the schema in the isolation check and test a missing runtime role | fix | persistence | `05` §9 ("RLS checks"); `09` §1 S5; #745 | — | `src/Persistence.EfCore.PostgreSql/Tenancy/IsolationCheck.cs`, `tests/Persistence.EfCore.PostgreSql.Tests/Migrator/IsolationCheckTests.cs` | high | 45 | `IsolationCheckTests.TenantTableWithoutPolicy_FailsNamingTheTable` and `TenantTableWithoutForce_FailsNamingTheTable` also expect `<schema>.<table>`, the schema as the database resolves it — fail: the message names the table only. `RuntimeRole_Missing_FailsTheCheck` calls `IsolationCheck.CheckAsync` directly with a role that does not exist and expects "does not exist"; it passes at once, and its failure is shown by a local break of that branch, reverted | `dotnet test --project tests/Persistence.EfCore.PostgreSql.Tests -c Release` (Docker) → passes; V2; V1 |
| T9 | docs(persistence): say that a child row carries its aggregate's tenant | docs | persistence | `05` §4 item 1 as amended (Q4 of plan 0018); #734 | — | `src/Persistence.EfCore/OwnedEntityData.cs`, `src/Domain/Mementos/IOwnedEntityMemento.cs` | low | 6 | `grep -c "has no tenant" src/Persistence.EfCore/OwnedEntityData.cs src/Domain/Mementos/IOwnedEntityMemento.cs` prints 1 for each. The summaries say: the memento has no tenant member and no version; its row carries the aggregate's tenant, which persistence fills, and the aggregate's version covers it | `! grep -q "has no tenant" src/Persistence.EfCore/OwnedEntityData.cs src/Domain/Mementos/IOwnedEntityMemento.cs && grep -q "tenant" src/Persistence.EfCore/OwnedEntityData.cs` exits 0; `dotnet build YAF.slnx -c Release` → 0 warnings; V1 |
| T10 | test(persistence): take the tenant-less context of the tenant interceptor tests from the fake | test | persistence | `04` §7 (YAF4004); ADR-0034; #914 item 11; `FakeExecutionContext.WithoutTenant` (T11 of plan 0018) | — | `tests/Persistence.EfCore.Tests/Tenancy/TenantInterceptorTests.cs`, `.editorconfig` | high | 25 | Check first: `grep -c "TenantInterceptorTests.cs" .editorconfig` prints 1, and `grep -c "class NoTenantContext" tests/Persistence.EfCore.Tests/Tenancy/TenantInterceptorTests.cs` prints 1. The test uses `FakeExecutionContext.ForSystem("test:no-tenant", …).WithoutTenant()`; the section and its comment go; no assertion changes | `! grep -q "TenantInterceptorTests.cs" .editorconfig && ! grep -q "class NoTenantContext" tests/Persistence.EfCore.Tests/Tenancy/TenantInterceptorTests.cs && test "$(git diff $BASE -- .editorconfig \| grep -c '^+[^+]')" = 0` exits 0; `dotnet build YAF.slnx -c Release` → 0 warnings (YAF4004 is an error); `dotnet test --project tests/Persistence.EfCore.Tests -c Release` → passes; V2; V1 |
| T11 | fix(http): run a service in Development on the dotnet user-jwts issuer alone | fix | http | `09` §3 as amended by T1 (Q1 (a)); #750 | T1 | `src/Http/Authentication/JwtAuthOptionsValidation.cs`, `src/Http/Authentication/ProviderSelection.cs`, `src/Http/Authentication/JwtBearerSetup.cs`, `src/Http/Authentication/DevelopmentIssuer.cs`, `tests/Http.Tests/Authentication/DevelopmentIssuerTests.cs` | high | 150 | `DevelopmentIssuerTests.Development_OnlyTheToolsKey_StartsAndAcceptsItsToken` (no `Auth:Jwt:Authority`, no audiences, no providers; the key generated by the test) — fails: `OptionsValidationException`, "Auth:Jwt:Authority must be set". Also `Development_OnlyTheToolsKey_RefusesATokenOfAnotherIssuer` and `Production_NoAuthority_StillFailsStartup`, which pins the other environments | `dotnet test --project tests/Http.Tests -c Release` → passes; V2; V1 |
| T12 | test(http): pin how two provider authorities are compared | test | http | `09` §3 (selection by issuer); #837 F2; Q2 (a) | — | `tests/Http.Tests/Authentication/BearerStartupTests.cs` | low | 30 | `BearerStartupTests.TwoEntriesWhoseAuthoritiesDifferByATrailingSlash_FailStartup`, `TwoEntriesWhoseHostsDifferInCase_FailStartup` and `TwoEntriesWhosePathsDifferInCase_Start` pass at once; their failure is shown by a local break of `ProviderSelection.Normalize`, reverted | `dotnet test --project tests/Http.Tests -c Release` → passes; `git diff --name-only $BASE...HEAD` lists no file under `src/`; V2; V1 |
| T13 | test(http): drop the unused parameter and catch of the execution context tests | test | http | #914 item 9; #777 (T64's deviation) | — | `tests/Http.Tests/Authentication/ExecutionContextMiddlewareTests.cs` | low | 15 | Check first: `grep -c "withAuthentication" tests/Http.Tests/Authentication/ExecutionContextMiddlewareTests.cs` prints 7, and `grep -c "catch (MissingExecutionContextException)" tests/Http.Tests/Authentication/ExecutionContextMiddlewareTests.cs` prints 1. Every test keeps its name and assertions | `f=tests/Http.Tests/Authentication/ExecutionContextMiddlewareTests.cs; ! grep -q "withAuthentication" $f && ! grep -q "catch (MissingExecutionContextException)" $f` exits 0; `dotnet test --project tests/Http.Tests -c Release` → passes; V2; V1 |
| T14 | docs(testing): show a granting host in the input guard suite's example | docs | testing | `15` §5 (`InputGuard`); `09` §7; #779 finding 2 (owner, 2026-12-04) | — | `src/Testing.Integration/Security/InputGuard{TEntryPoint,TDbContext}.cs` | high | 12 | `grep -c "InputGuard&lt;Program, CatalogDbContext&gt;(host)" "src/Testing.Integration/Security/InputGuard{TEntryPoint,TDbContext}.cs"` prints 1. The remarks say that the suite acts as a new user who holds no grant, so a command behind `[RequiresPermission]` needs a factory whose privilege source grants that user, as the sample's `CatalogInputGuard` starts; the example shows that shape | `f="src/Testing.Integration/Security/InputGuard{TEntryPoint,TDbContext}.cs"; ! grep -q "InputGuard&lt;Program, CatalogDbContext&gt;(host)" "$f" && grep -qi "privilege source" "$f"` exits 0; `dotnet build YAF.slnx -c Release` → 0 warnings; V1 |
| T15 | test(testing): give the integration test app a privileged permission of its own | test | testing | `15` §5 (`PrivilegeRevocation`); `04` §8 (privileged, never cached); #770 (T53's deviation) | — | `tests/Fixtures/IntegrationTestApp/Authorization/TestAppCapabilities.cs`, `tests/Testing.Integration.Tests/Security/TestAppPrivilegeRevocation.cs` | low | 30 | Check first: `grep -c "PrivilegedExport" tests/Testing.Integration.Tests/Security/TestAppPrivilegeRevocation.cs` prints 2. The test app declares `notes.export` privileged; the factory of `TestAppPrivilegeRevocation` no longer replaces the capability provider; its three tests keep their names | `! grep -q "PrivilegedExport" tests/Testing.Integration.Tests/Security/TestAppPrivilegeRevocation.cs && grep -q "privileged: true" tests/Fixtures/IntegrationTestApp/Authorization/TestAppCapabilities.cs` exits 0; `dotnet test --project tests/Testing.Integration.Tests -c Release` (Docker) → passes; V2; V1 |
| T16 | test(testing): route a tenant-scoped endpoint of the test app by its tenant | test | testing | `15` §5 (`CrossTenantRequests`); `09` §2 API1; #892 F2; #914 item 14 | — | `tests/Fixtures/IntegrationTestApp/Notes/NoteEndpoints.cs`, `tests/Testing.Integration.Tests/Security/TestAppCrossTenantRequests.cs`, `tests/Testing.Integration.Tests/Security/authorization.approved.txt` | low | 25 | `TestAppCrossTenantRequests.Suite_FindsEveryTenantScopedEndpoint` also expects `GET /tenants/{tenantId:guid}/notes/{id:guid}` — fails: the endpoint does not exist. The endpoint dispatches `GetNoteQuery` through `MapYafGet`; the four refusal tests then run the route branch on it. The inventory's received file gains one line, read before it is approved | `grep -qx "GET /tenants/{tenantId:guid}/notes/{id:guid} permission notes.view IntegrationTestApp.Notes.GetNoteQuery" tests/Testing.Integration.Tests/Security/authorization.approved.txt && test "$(git diff $BASE -- tests/Testing.Integration.Tests/Security/authorization.approved.txt \| grep -c '^-[^-]')" = 0` exits 0; `dotnet test --project tests/Testing.Integration.Tests -c Release` (Docker) → passes; V2; V1 |
| T17 | feat(testing): let an app list its tables shared across tenants | feat | testing | `05` §4 (`[SharedAcrossTenants]`, "an architecture test lists them for review"); #731; Q3 (a); `yaf-public-api-change` | — | `src/Testing/YafArchitectureRuleSet.cs`, `src/Testing/PublicAPI.Unshipped.txt`, `tests/Testing.Tests/Architecture/SharedTableRulesTests.cs`, `docs/articles/testing.md` | medium | 30 | `SharedTableRulesTests.SharedTables_IsPublic` (`typeof(YafArchitectureRuleSet).GetMethod(nameof(YafArchitectureRuleSet.SharedTables))!.IsPublic`) — fails: the method is internal. The method gets XML docs with an example; the article says what it returns | `grep -qF "YAF.Testing.YafArchitectureRuleSet.SharedTables() -> System.Collections.Generic.IReadOnlyList<string!>!" src/Testing/PublicAPI.Unshipped.txt && grep -q "SharedTables()" docs/articles/testing.md` exits 0; `dotnet test --project tests/Testing.Tests -c Release` → passes; V2; V1 |
| T18 | docs: say who sets the fallback policy and how authorities are compared in the authentication article | docs | docs | `08` §2; `09` §3; #780 F1; Q1 (a), Q2 (a) | T11 | `docs/articles/authentication.md` | low | 10 | `grep -c "It also sets the fallback policy" docs/articles/authentication.md` prints 1. Line 15 says that `AddYafHttp(configure)` sets the fallback policy once `AddAuthentication()` has been called. "Several providers" says how two authorities are compared (Q2). With Q1 (a), "Local runs" says that the tool's key needs no authority in Development | `f=docs/articles/authentication.md; ! grep -q "It also sets the fallback policy" $f && sed -n '/^### Several providers/,/^## /p' $f \| grep -qi "trailing" && sed -n '/^## Local runs/,/^## /p' $f \| grep -q "Authority"` exits 0; V1 |
| T19 | docs: say who sets the fallback policy and where authz.denied is recorded in the authorization article | docs | docs | `08` §2; `09` §8 (`authz.denied`); #780 F1; #781 F1 (`src/Http/Authentication/TenantResolution.cs`, lines 103–106) | — | `docs/articles/authorization.md` | low | 8 | `grep -c "AddAuthentication(). sets the fallback policy" docs/articles/authorization.md` prints 1, and the list under "Security events and metrics" names no tenant check. Line 87 says that `AddYafHttp(configure)` sets the fallback policy once `AddAuthentication()` has been called; the list gains: at the edge, when the named tenant holds no grant of the caller | `f=docs/articles/authorization.md; ! grep -q "AddAuthentication(). sets the fallback policy" $f && sed -n '/^## Security events and metrics/,/^## /p' $f \| grep -qi "tenant"` exits 0; V1 |
| T20 | docs(sample): say how to run the catalog API on its own | docs | sample | `09` §3 (development issuer); `16` §4; Q1 (a); #772, #886 (no `Auth:Jwt` section) | T11 | `samples/conference/README.md` | low | 15 | `grep -c "user-jwts" samples/conference/README.md` prints 0. "Run it" says how: `dotnet user-jwts create` in the API project, the connection string `ConnectionStrings:catalog`, the grants under `DevelopmentPrivileges`, in Development only; the sentence "the integration tests are the way to run it" goes | `grep -q "user-jwts" samples/conference/README.md && ! grep -q "the integration tests are the way to run it" samples/conference/README.md` exits 0; V1 |
| T21 | ci: read a failed check of any name in the in-flight list | ci | factory | ADR-0029; #882; research §3 | — | `docs/spec/factory/.github/factory/inflight.mjs`, `docs/spec/factory/.github/factory/tests/inflight.test.mjs` | high | 40 | `nextAction_FailedCiJob_IsGateFailed` (`build-test` failed, everything else green) — fails: "the checks are green: GitHub merges". Also `nextAction_RunningCiJob_Waits` ("not reported yet: build-test"), and `nextAction_TierHighNotApproved_StillWaitsForApproval` and `nextAction_FlaggedPlan_StillWaitsForApproval`, which pass before and after and pin the rows of `factory/human-approval` and a flagged plan gate | V3; V1 |
| T22 | ci: note bare file names in a plan's touches | ci | factory | #914 item 26; `yaf-writing-plans` ("`touches` … name the folders or files") | — | `docs/spec/factory/.github/factory/plan-deps.mjs`, `docs/spec/factory/.github/factory/plan-check.mjs`, `docs/spec/factory/.github/factory/tests/plan-deps.test.mjs` | high | 50 | `bareTouches_NameOfAFileInAFolder_IsANote` (`JwtBearerSetup.cs`, with `src/Http/Authentication/JwtBearerSetup.cs` in the tree) — fails: the function does not exist. Also `bareTouches_RootFile_IsNothing` (`.editorconfig`), `bareTouches_NewName_IsNothing` and `bareTouches_Path_IsNothing`. `plan-check.mjs` passes the tree's file list | `node docs/spec/factory/.github/factory/plan-check.mjs specs/0019-m4-maintenance/plan.md` exits 0 with no note about a bare name; on plan 0018 it notes `JwtBearerSetup.cs` and still exits as before; V3; V1 |

## Closing summary

| Issue | Items and tickets | Close after this plan? |
|---|---|---|
| #914 | 1 → T5; 2 → T6; 3 → T7; 4 → T8; 5 → T11 (Q1); 7 → T12, T18 (Q2); 8 → T17 (Q3); 9 → T13; 11 → T10; 13 → T15; 14 → T16; 15 → T14 (the suite dropped); 16 → T18, T19; 17 → T19; 18 → T1; 19 → T2; 20 → T4; 21 → T9; 22 → T20 (Q1); 23 → T4; 24 → T21; 25 → T4; 26 → T22; 27 → T3. Fixed: 28 | **No.** Four later points stay: item 6 (M9, OpenAPI), item 10 (the plan that adds a second class to `YafCollections.Global`), item 12 (M9, Q4) and item 3's append-only tables (M6). Close it once the owner has moved them into those plans or issues of their own |
| #704 | Plan 0018's exit check fails on e6835c6 for V2, V3 and P5 → T5, T4 | Once its exit check passes after T4 and T5 |
