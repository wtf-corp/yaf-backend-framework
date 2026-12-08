# 0025 — Follow-ups of M6 maintenance: plan

**Spec** `specs/0000-framework/` (here `docs/spec/`): `01` §2.1 (the `InternalsVisibleTo` rule and its notes), `05` §4 (tenant isolation, the shared-table review list), §5 (several contexts), §6 (field protection, logical field ids, keys, and the amendment of 2026-12-08 on rows shared across tenants), §7 (audit trail), `09` §1 S2 (fail closed), §6 (cryptography), `11` §2 (classification in the audit), `15` §2 (tests isolate by their own tenant), §3.1, §5 (the security pack), ADR-0018, ADR-0029, ADR-0041. Source: issue #1368, the follow-ups of plan `specs/0024-m6-maintenance/plan.md` (epic #1305), with the pull requests it cites (#1312, #1314, #1316, #1317, #1337, #1346, #1348, #1350, #1354, #1357, #1361, #1362, #1363, #1365, #1367); the owner's triage of 2026-12-08 (decision log). No `spec.md`: this is work of the initial build, so the plan cites the specification (`specs/AGENTS.md` rule 2) · **Status** Draft

## Approach

On 2026-12-08 the owner triaged #1368: items 1–8 of the orchestrator's list are fixed before M7 (messaging), four items are recorded without a ticket, one goes to M10 and one is dropped (decision log, first row). Every item was checked against `main` at 6c32c60 before it was planned; all eight that are planned hold there ("Where each item goes"). They become ten tickets:

1. **Shared protected classes in one graph (T1, #1367 F1).** The repository picks the tenant for the whole graph from the root's class; the read-model helpers and re-encryption pick it per object. T1 refuses, at start, a graph whose classes disagree on the declaration.
2. **Field ids (T2, T3, #1365 F1).** T2 makes the field-id approval refuse two protected members with one id. T3 states the rule in `05` §6, if the owner agrees (Q1).
3. **Subject keys on the write path (T4, plan 0024's T9, #1314).** `SubjectKeyStore.ResolveAsync` zeroes the keys it has gathered when it throws.
4. **An audited context whose personal members are all stored in clear (T5, plan 0024's T12, #1317).** It gets the field protector the audit needs to seal those members.
5. **The security pack's tenant rule (T6, plan 0024's T17, #1354 F1).** A UUID inside a security event's `data` counts as a tenant only when it is a tenant the suite knows.
6. **The `InternalsVisibleTo` test (T7, #1346 F1).** It fails when a package under `src/` is not among the assemblies it reads.
7. **The flaky audit test and a dead guard (T8, plan 0024's T24, #1363, #1348 F1).** The test stops counting a replayed save; the sealer guard that can no longer be false goes.
8. **Docs (T9, T10).** T9: XML docs and an article. T10: plan 0024's record and the date of a note in `01` §2.1, in a pull request of their own, since a plan changes in its own pull request, never together with code (`factory/ticket`).

**Shared protected classes in one graph (T1).** At 6c32c60 `AggregateRepository` decides once per repository whether the graph is shared: `s_sharedProtectedData` reads `[SharedAcrossTenants(ProtectedData = true)]` from `TData`, and `TenantOf(data)` (lines 306–320) gives every protected object of the graph (`ProtectedGraph`, line 276) the root's tenant, or the empty one when the root declares. `ProtectedProjection` (line 86) and `ReEncryption.TenantOf` (line 286) read the declaration from each object's own class. `YafModelCheckConvention.IsShared` says the marker "covers that type alone, never its owned types or dependents", and `TenantFilters.Apply` gives every child entity type (`IOwnedEntityMemento`) the shadow `TenantId` and the tenant filter, marked or not. So the three disagree in three shapes: a declaring child under a tenant-owned root (the repository seals under the root's tenant, the helpers and re-encryption open under the empty one); a declaring root with a protected child that is tenant-owned in its own right (an `ITenantOwnedMemento` child: the repository seals it under the empty tenant, the others under its own); and a shared root without protected fields of its own over a declaring child (the repository asks the root for a `TenantId` it does not have, and throws). T1 refuses all three at start, in the existing check `protected-data`: for each aggregate data class a set of the context reaches, every class with protected fields in its graph (its owned and child data classes, transitively, as `ProtectionRegistration.ProtectedDataClasses` walks them) must declare `ProtectedData = true` exactly when the aggregate's data class declares it. The failure names the aggregate's data class and each class that disagrees, and says to declare it on both or on neither. The repository, the helpers and re-encryption then agree by construction, and no code path that seals or opens changes. Resolving the tenant per object in `ProtectedGraph` was rejected ("Alternatives"): a declaring child of a tenant-owned root still has a tenant column and the tenant filter, so "shared" means nothing for it, and the per-object rule would need each child's own stored tenant, a second resolution beside the root's. The refusal is a restriction the amended `05` §6 does not state: deviation 1.

**Field ids (T2, T3).** `FieldIdAssert.MatchesApproved` (`src/Testing/FieldIdAssert.cs`) renders the ids of the protected members of the given assemblies, ordered, and compares them with `fields.approved.txt`. Two members with one id render as two equal lines, and an approved file with that line twice passes. A default id is `<memento type>.<member>` and cannot repeat, but a `[FieldId("…")]` pin is free text (`src/Core/Classification/FieldIdAttribute.cs`). The amendment of 2026-12-08 to `05` §6 says "the logical field id is unique per class (see 'Logical field ids' above)", and the security of a shared row's values rests on it: a value sealed in a shared class must never open as a field of a tenant-owned class. What it needs is an id that names one member of one class across the service, since the key ring is the service's. "Logical field ids" does not state that. T2 enforces it: before comparing, `MatchesApproved` fails when an id is repeated, naming the id and the classes that use it. T3 adds the sentence to `05` §6, if the owner agrees (Q1); T2 does not depend on T3, since the check is right whatever the wording.

**Subject keys on the write path (T4).** `SubjectKeyStore.ResolveAsync` (lines 36–72) gathers keys into a local dictionary: clones from the cache, keys unwrapped by `Unwrap`, and the keys of subjects it inserts. When an unwrap throws, or the insert or the second read fails, the dictionary is dropped with its keys in clear. `UnwrapLiveAsync` (plan 0024's T9) already zeroes in a `finally` what it unwrapped before a failure. T4 does the same in `ResolveAsync`. `FieldProtector.ProtectAsync` zeroes what `ResolveAsync` returns, so only the store's own dictionary is open.

**An audited context whose personal members are all stored in clear (T5).** `AuditChanges` seals a `[StoredInClear]` member for the audit row, with the subject key of an `IDataSubjectOwnedMemento` and with the `encryption` ring otherwise (`05` §7: personal members are recorded encrypted; plan 0023's T39, plan 0024's T12). `AuditInterceptor.Protector` takes the `IFieldProtector` of the application's services and throws "has personal members stored in clear, which the audit trail encrypts, but … has no IFieldProtector" when there is none. `ProtectionRegistration` registers the protector only for a context that reaches a class with protected fields (`IProtectedData`) or implements `ISubjectKeysDbContext`, and the generator makes `IProtectedData` only of a class with a protected member. So a context that implements `IAuditDbContext` and whose personal members are all `[StoredInClear]` cannot save. That configuration is valid: `05` §6 allows `[StoredInClear]` on `[PersonalData]` members, and §7 asks only that the audit encrypts them. T5 makes it work: `ProtectionRegistration` also registers the protector and its two rings for a context that implements `IAuditDbContext` and reaches an audited data class with a `[StoredInClear]` member on its memento. Re-encryption and its readiness check stay for contexts with protected fields or subject keys: the audit's values are never rewritten. A subject-owned memento in a context without `ISubjectKeysDbContext` still fails its save, with the protector's own message, which names `ISubjectKeysDbContext` and is correct.

**The security pack's tenant rule (T6).** `SecurityEventRows.Tenants` (`src/Testing.Integration/Security/CrossTenantRequests{TEntryPoint,TDbContext}.cs`, lines 289–294) reads every UUID inside a row's `data` as a tenant, so an event of the suite's user that carries any other UUID fails as naming a foreign tenant. M7 adds message and correlation ids to the events of messaging. `SecurityEvent.Data` is free (`object?`), so there is no key to read tenants from. T6 narrows the rule to known tenants, as the owner directed: a UUID inside `data` counts as a tenant when it is one of the suite's two, one that the factory handed out through `NewTenant()` (which `15` §2 makes the way a test gets its tenant), or the `tenant_id` of a row of the security events table read before or after. A UUID that is no tenant anywhere in the run cannot be another tenant's data. `NewTenant()` keeps its signature and result and records the id in an internal set; the rule for `tenant_id` itself and the rule for other actors do not change.

**The `InternalsVisibleTo` test (T7).** `InternalsVisibleToTests.Grants` reads the `YAF.*.dll` files in its own output, which holds the eleven packages `Architecture.Tests.csproj` references (lines 20–30), every project under `src/` today. A twelfth package that the project does not reference is skipped without a sign. T7 adds a test that lists the projects under `src/` (each `src/<Name>/<Name>.csproj`, whose assembly is `YAF.<Name>` by `src/Directory.Build.props` line 8) from the repository root and fails for each one whose assembly is not in the output, saying to add the project reference. The two existing tests are unchanged.

**The flaky audit test (T8).** `AuditConcurrencyTests.TwoTransactionsOfOneTenant_NeitherWaits` holds a transaction open in a retrying execution strategy's delegate and, in the same delegate, runs a second save that commits on its own; both delegates make a new course, with a new id, each time they run. The inner save is nested in the outer delegate, so EF Core runs it without retrying it, and a transient failure after it committed replays the outer delegate: a new held course and the concurrent save again, exactly one course more, so one audit row: "expected 2 rows, found 3" (research §1). The failure came once, in a full solution run with Docker under load (#1363), and not in the project alone. T8 first reproduces it: one transient failure injected after a commit gives three rows. It then makes the test safe to replay: the two courses are made once, outside the delegates; the held transaction runs through `ExecuteInTransactionAsync` with a `verifySucceeded` that looks for its course by id (research §1, option 3); the concurrent save is run by the test itself, in a scope of `instance.CreateScope()`, not through `Instance.SaveAsync` (whose own `ExecuteAsync` is shared by other tests and stays unchanged), and at most once. The assertion stays "exactly 2 rows" and gains "one audit row per course id". Nothing retries the test. If the injection does not reproduce three rows, the implementer stops and comments on the ticket with what was observed. In the same ticket, as the owner asked: `AuditRegistration.cs` line 65 checks that no `AuditSealerService` is registered yet. Since plan 0024's T14 (#1348), a second context that implements `IAuditDbContext` is refused before it, and a second call for the same context returns at the start of `AddYafDbContext` (line 113), so the check is always true. T8 removes the condition and keeps its comment's point (one sealer loop per host).

**Docs (T9, T10).** At 6c32c60: the remarks of `SharedAcrossTenantsAttribute.ProtectedData` still say personal data "is erased by overwrite through its eraser" (line 51), which the owner's decision of 2026-12-08 replaced (no eraser; the data leaves only through its `[Retention]` purge, `05` §6 as amended); the `<returns>` of `YafArchitectureRuleSet.SharedTables` (line 63) lacks the " (protected data)" suffix that `SharedTableRules` writes; the `<exception cref="NotSupportedException">` of both helpers in `UnprotectedQueryableExtensions` (lines 41 and 65) omits the refusal of a protected `byte[]` member (`ProtectedProjection.cs` line 83); `docs/articles/tenancy.md` line 175 says the test host creates "two logins", where `testing.md` line 131 rightly says three (migrator, runtime, maintenance). Those four are T9's. Plan 0024's record, T10's: its decision-log row "Q6, Q7 and Q8" still says "erasure by overwrite" without pointing to the rows that supersede it; its T21 row names `Save_NoTransaction_IsRefused`, which merged as `NextBatch_NoTransaction_IsRefused` (`AuditInterceptorTests.cs` line 190, #1357); its T23 row names `Service_WithoutMethods_HasNone`, where the test is the existing `Service_WithoutAuthenticationMethods_HasNone` (`ExecutionContextTests.cs` line 119, #1361). And the note of `01` §2.1 that opens "Amended 2026-12-07" ends with a sentence of 2026-12-08 (ADR-0041); T10 moves that sentence into a note of its own, dated 2026-12-08 (#1337, F1). That is an editorial change to the specification, no change of meaning, so it is no deviation; `docs/spec/` is code-owned, so the owner approves it with T10's pull request. A pull request may change a specification and a plan together (#1365 did), so T10 carries both. The stale summary of `ProtectionRegistration` ("which refuses it", line 20) is T1's, since T1 rewrites that sentence.

**What is not planned** ("Where each item goes"):

- Recorded, no ticket, by the owner's triage: later changes of `Auth:Jwt:Providers` are not compared at start (plan 0024's T7, #1312); `YAF5002` reported twice for a member reached through two memento interfaces (#1350 F1); the shapes `UnprotectedQueryableExtensions` does not analyse, a whole-body stored-text selector and nested constructions (#1316); the test of plan 0024's T18 that waits on EF Core's SQL text.
- To M10, by the owner's triage: refusing `RetentionAction.Shred` at start for a shared class that declares protected data (#1365 F2). `05` §6 as amended states the rule; the `[Retention]` reader that would check it is M10's (`18` §2).
- Dropped, by the owner's triage: a helper for the three "find, else throw" blocks of plan 0024's T14. It changes no behaviour ("Surgical changes", `AGENTS.md`).

**Owner decisions.** The triage of 2026-12-08 is the owner's (decision log). Q1 (under "Owner's decisions") is put to the owner with a recommendation; T3 is written for it and is dropped if the owner answers (b). The plan is flagged: it has tier-high tickets, a deviation (T1) and, through T3, an amendment to the specification.

**No guard is weakened.** No test is skipped, no assertion loosened, no analyzer suppressed. T1, T2 and T7 add checks. T6 narrows a check of the security pack at the owner's direction: a UUID that is no known tenant no longer fails the suite, which is what lets M7's message ids pass; every tenant the run knows is still checked. T8 keeps its assertion exact and adds one. T8's removed condition can no longer be false.

Files read to decide:

- Instructions and skills: `AGENTS.md` (path map, "Running the factory locally", "Token economy"), `docs/spec/agents/AGENTS.root.md`, `docs/spec/factory/.claude/agents/planner.md`, the skills `yaf-writing-plans` (with its template) and `yaf-commits-and-pull-requests`; `docs/spec/factory/.github/factory/policy.json`, `plan-check.mjs`.
- Plans and issues: `specs/0024-m6-maintenance/plan.md` and its `research.md` (as the format model and the source), `specs/0022-m5-followups/plan.md`; #1368; #1363 (the failing run); the review of #1337 (F1).
- Specification: `01` §2.1, `05` §4, §6 (with its amendments), §7, `15` §2, §5.
- Code at 6c32c60: `src/Persistence.EfCore/` (`AggregateRepository{TAggregate,TId,TData,TMemento}.cs`, `SharedAcrossTenantsAttribute.cs`, `YafDbContextServiceCollectionExtensions.cs`, `Conventions/YafModelCheckConvention.cs`, `Tenancy/TenantFilters.cs`, `Tenancy/TenantInterceptor.cs`); `src/Persistence.EfCore/Protection/` (`ProtectionRegistration.cs`, `ProtectedDataStartupCheck.cs`, `ProtectedProjection.cs`, `ReEncryption.cs`, `FieldProtector.cs`, `SubjectKeyStore.cs`, `SubjectKeyCache.cs`, `UnprotectedQueryableExtensions.cs`); `src/Persistence.EfCore/Audit/` (`AuditRegistration.cs`, `AuditInterceptor.cs`, `AuditChanges.cs`); `src/Persistence.EfCore.PostgreSql/YafPostgresServiceCollectionExtensions.cs`; `src/Core/Classification/FieldIdAttribute.cs`; `src/Testing/` (`FieldIdAssert.cs`, `YafArchitectureRuleSet.cs`, `Architecture/SharedTableRules.cs`); `src/Testing.Integration/` (`YafWebApplicationFactory{TEntryPoint,TDbContext}.cs`, `Security/CrossTenantRequests{TEntryPoint,TDbContext}.cs`); `src/Directory.Build.props`; `tests/Architecture.Tests/` (`InternalsVisibleToTests.cs`, `Architecture.Tests.csproj`); `tests/Persistence.EfCore.PostgreSql.Tests/` (`Audit/AuditConcurrencyTests.cs`, `Audit/AuditInterceptorTests.cs`, `Protection/UnprotectTests.cs`, `Protection/RepositoryProtectionTests.cs` (its `Instance`), `Tenancy/IsolationHost.cs`); `tests/Testing.Tests/FieldIdAssertTests.cs`, `tests/Testing.Tests/fields.approved.txt`; `tests/Application.Tests/Context/ExecutionContextTests.cs`; `samples/conference/tests/Catalog/Api.IntegrationTests/Persistence/fields.approved.txt`; `docs/articles/tenancy.md`, `docs/articles/testing.md`.

### Where each item goes

The items of #1368, in its order.

| # | Item of #1368 | Verdict | Ticket or reason |
|---|---|---|---|
| 1 | Shared child under a non-shared root (#1367 F1) | now | T1 (refused at start) |
| 2 | Field ids not checked for uniqueness (#1365 F1) | now, Q1 | T2 (the approval), T3 (`05` §6, if Q1 (a)) |
| 3 | Write path leaves gathered keys in memory (plan 0024's T9, #1314) | now | T4 |
| 4 | Audited context with only `[StoredInClear]` personal members (plan 0024's T12, #1317) | now | T5 (the valid configuration works) |
| 5 | Late `Auth:Jwt:Providers` changes not compared (plan 0024's T7, #1312) | record | Owner's triage, no ticket |
| 6 | Security pack counts any UUID as a tenant (#1354 F1, plan 0024's T17) | now | T6 (known tenants) |
| 7 | `YAF5002` reported more than once (#1350 F1) | record | Owner's triage, no ticket |
| 8 | `InternalsVisibleTo` test covers only referenced assemblies (#1346 F1) | now | T7 |
| 9 | `ProtectedData`'s XML docs mention an eraser | now | T9 |
| 10 | Stale summaries after plan 0024's T29: `ProtectionRegistration`; `SharedTables`' `<returns>` | now | T1 (the summary it rewrites); T9 (`<returns>`) |
| 11 | `UnprotectedQueryableExtensions` (#1316): the `byte[]` refusal in `<exception>`; the shapes not analysed | now; record | T9; the analysis gaps by the owner's triage, no ticket |
| 12 | `tenancy.md:175`, two logins (#1362 F1) | now | T9 |
| 13 | Plan 0024's record: "erasure by overwrite"; T21's and T23's test names; the `01` §2.1 note's date (#1337) | now | T10 |
| 14 | Refusing `Shred` for a shared protected class (#1365 F2) | later | M10, the `[Retention]` reader |
| 15 | Flaky `AuditConcurrencyTests.TwoTransactionsOfOneTenant_NeitherWaits` (plan 0024's T24) | now | T8 (research §1) |
| 16 | Brittle wait on EF Core's SQL text (plan 0024's T18) | record | Owner's triage, no ticket |
| 17 | Dead guard, `AuditRegistration.cs:65` (#1348 F1) | now | T8 |
| 18 | Optional "find, else throw" helper (plan 0024's T14) | drop | Owner's triage: surgical changes |

### Alternatives rejected

| Alternative | Why not |
|---|---|
| T1 by resolving the tenant per protected object in `ProtectedGraph` | A declaring child of a tenant-owned root keeps its tenant column and the tenant filter (`TenantFilters`), so it is not shared; each object would need its own stored tenant, a second resolution beside the root's, and the shapes that cannot work (a shared root with no `TenantId` over a declaring child) would still fail at the first save instead of at start |
| T1 as a model check in `YafModelCheckConvention` | The startup check `protected-data` already holds the rule for shared protected classes and runs in every host; the model check runs when a model is built, also by design-time tools, and does not know the protected classes |
| T2 by a check in the generator or an analyzer | Ids collide across classes and assemblies of one service; the approval test is where a service's ids are read together, and `05` §6 names it as the record |
| T5 by refusing such a context at start | The configuration is valid (`05` §6, §7); refusing it would forbid `[StoredInClear]` in audited contexts without protected fields |
| T5 with re-encryption and its readiness check too | The audit's sealed values are never rewritten (`05` §7: nothing is updated in place); a re-encryption over no protected table only adds a health check |
| T6 by reading tenants only under keys named like a tenant in `data` | `SecurityEvent.Data` is free; no key convention exists, so a tenant under another key would pass unseen |
| T6 by documenting the limit only | M7's message and correlation ids would fail every suite user's event that carries them |
| T7 by reading the `InternalsVisibleTo` items of each `.csproj` | Misses an `[assembly: InternalsVisibleTo]` in code; the built assemblies are the truth, so the test checks that it reads them all |
| T8 by retrying the test, or by asserting "at least 2 rows" | Hides the cause, and loosens the assertion (hard rule 1) |
| T8 by turning the execution strategy off for the test | The test then runs on a configuration no host uses; the replay-safe transactions are what production code does (research §1) |

## Affected packages

| Layer | Package / area | Change |
|---|---|---|
| Core | none | none |
| Domain | none | none |
| Application | none | none |
| Infrastructure | none | none |
| Persistence | `YAF.Persistence.EfCore` | The graph rule of the check `protected-data` (T1); zeroing in `ResolveAsync` (T4); the protector for an audited context with clear personal members (T5); the dead guard (T8); XML docs (T9) |
| Http | none | none |
| Adapters | none | none |
| Testing (`Testing`, `Testing.Integration`) | `YAF.Testing`, `YAF.Testing.Integration` | Repeated field ids fail the approval (T2); the security pack's known tenants and `NewTenant()` recording (T6); `SharedTables`' XML docs (T9) |
| Analyzers | none | none |
| Sample | none | none |
| Templates | none | none (M13) |
| Docs | `docs/articles/`, `docs/spec/` | `tenancy.md` (T9); `05` §6 (T3, Q1); the date of a note in `01` §2.1 (T10) |
| Plans (not a layer) | `specs/0024-m6-maintenance/plan.md` | Its record (T10) |
| Tests (not a layer) | `tests/` | T7, T8, and each ticket's tests |

## Public API, schema and error-code delta

- **Added** none.
- **Changed**, with no line in an approved file:
  - The startup check `protected-data` also fails a graph whose classes with protected fields disagree with their aggregate's data class on `ProtectedData` (T1).
  - `FieldIdAssert.MatchesApproved` throws `YafAssertionException` when two protected members share one id, before it compares (T2); its `<exception>` docs say so.
  - `SubjectKeyStore.ResolveAsync` (internal) zeroes the keys it gathered when it throws (T4).
  - A context that implements `IAuditDbContext` and reaches an audited data class with a `[StoredInClear]` member gets an `IFieldProtector` and requires the `encryption` and `lookup` rings (T5).
  - `CrossTenantRequests` counts a UUID inside a security event's `data` as a tenant only when the suite knows it (T6); `YafWebApplicationFactory.NewTenant()` records each id it returns, internally.
  - `AuditRegistration` registers the sealer without its always-true condition (T8).
- **Removed** none.

No public member, error code, schema, contract, configuration key, telemetry name or dependency changes. The startup check name `protected-data` is in no approved file.

Breaking: no. Nothing is released: `origin` has no tag on 2026-12-08. T1 refuses graphs that misbehaved before; its pull request says so.
New dependency: no.

```factory:delta
{ "publicApi": [], "schema": [], "errorCodes": [], "contracts": [], "configuration": [], "telemetry": [], "dependencies": [], "editorconfig": [] }
```

## Schema and migration plan

None.

## Test strategy

There are no requirements `R…`. The targets are the sections cited above and the items of #1368.

| What must be true | Section / item | Ticket | Level | Test project / check |
|---|---|---|---|---|
| A graph whose protected classes disagree on `ProtectedData` fails the start, naming them | `05` §4, §6; item 1 | T1 | unit (host) | `Persistence.EfCore.Tests`; E1 |
| Two protected members with one id fail the field-id approval | `05` §6 (logical field ids); item 2 | T2 | unit | `Testing.Tests`; E2 |
| `05` §6 states that a field id is unique within a service | `05` §6; Q1 | T3 | documentation check | T3's verify |
| Keys gathered before a failure of `ResolveAsync` are zeroed | `05` §6 (per-subject keys), `09` §6; item 3 | T4 | integration (PostgreSQL) | `Persistence.EfCore.PostgreSql.Tests` |
| An audited context with only clear personal members saves, and its audit row holds them sealed | `05` §6, §7, `11` §2; item 4 | T5 | unit (registration), integration (PostgreSQL) | `Persistence.EfCore.Tests`, `Persistence.EfCore.PostgreSql.Tests` |
| A UUID that is no known tenant passes the security pack; a known foreign tenant still fails it | `15` §2, §5; item 6 | T6 | unit | `Testing.Integration.Tests` |
| Every package under `src/` is read by the `InternalsVisibleTo` test | ADR-0041; item 8 | T7 | architecture | `Architecture.Tests`; E3 |
| Two writers of one tenant neither wait nor double-count when a commit is replayed | `05` §7; items 15, 17 | T8 | integration (PostgreSQL) | `Persistence.EfCore.PostgreSql.Tests`; E4 |
| XML docs and the article match the code and the decisions | items 9–12 | T9 | documentation check | T9's verify |
| Plan 0024's record and `01` §2.1 match what merged and the decisions | item 13 | T10 | documentation check | T10's verify |

**Tests of code that already works** (T7): a test written for behaviour that exists passes at once. Its failure is shown by a local break, reverted before the commit, and the pull request names the break and the failure it gave (plans 0016, 0019, 0021, 0024).

## Risks and rollback

| Risk | Likelihood | Mitigation | Rollback |
|---|---|---|---|
| T1 refuses an app's graph that worked by accident | Low | Every shape it refuses seals and opens under different tenants, or throws at the first save; the message says to declare on both or neither | Revert T1 |
| T2 fails an app whose two pins collide | Low, by design | The values of the two fields would be interchangeable; the message names the id and both classes | Revert T2 |
| T5 requires the two rings of a host that had none | Low | Only for an audited context with clear personal members, which could not save before | Revert T5 |
| T6 misses a leaked tenant that no test handed out and no event names | Low | `15` §2 makes `NewTenant()` the way a test gets a tenant; a tenant that exists nowhere in the run holds no data to leak | Revert T6 |
| T8's injection does not reproduce three rows | Medium | The implementer stops and comments on the ticket; the plan is then amended with the cause found | — |
| Eight tier-high tickets wait for the owner | Certain | All are under 150 lines; T2 runs meanwhile | — |

## Verification commands

Git Bash, repository root, on the ticket's branch; `BASE` is `origin/main`.

V1, every ticket: `git diff --name-only $BASE...HEAD` lists only the ticket's touches; `node docs/spec/factory/.github/factory/size.mjs $BASE HEAD` stays at the estimate or below and within 400; `node .github/scripts/sync-references.mjs --check` and `node .github/scripts/validate-instructions.mjs` exit 0.

V2, every code and test ticket, expected 0 warnings, 0 errors, all tests passing (Docker running for the categories Docker and E2E):

    dotnet restore YAF.slnx && dotnet build YAF.slnx -c Release --no-restore && dotnet test --solution YAF.slnx -c Release --no-build

The whole plan, on `main` after the last ticket: `node docs/spec/factory/.github/factory/exit-check.mjs specs/0025-m6-followups/plan.md --post` runs the block below, checks that every ticket is closed and that the `ci.yml` run of the commit passed, and posts the result on the epic.

```factory:exit
{
  "criteria": [
    {"text":"The full solution passes with and without Docker","checks":["X2","X3"]},
    {"text":"A graph whose protected classes disagree on ProtectedData fails the start (#1368 item 1; T1)","checks":["E1"]},
    {"text":"Repeated field ids fail the approval (#1368 item 2; T2)","checks":["E2"]},
    {"text":"The InternalsVisibleTo test reads every package under src (#1368 item 8; T7)","checks":["E3"]},
    {"text":"The audit concurrency test passes and is safe to replay (#1368 item 15; T8)","checks":["E4"]},
    {"text":"The plan still passes the plan gate's checks","checks":["PC"]}
  ],
  "checks": [
    {"id":"X2","title":"restore, build and all tests, with Docker","run":"dotnet restore YAF.slnx && dotnet build YAF.slnx -c Release --no-restore && dotnet test --solution YAF.slnx -c Release --no-build","expect":0},
    {"id":"X3","title":"all tests without Docker","run":"dotnet test --solution YAF.slnx -c Release --no-build --filter-not-trait \"Category=Docker\"","expect":0},
    {"id":"E1","title":"the shared protected data checks","run":"dotnet test --project tests/Persistence.EfCore.Tests -c Release --no-build --filter-query \"/*/*/SharedProtectedDataTests/*\"","expect":0},
    {"id":"E2","title":"the field-id approval","run":"dotnet test --project tests/Testing.Tests -c Release --no-build --filter-query \"/*/*/FieldIdAssertTests/*\"","expect":0},
    {"id":"E3","title":"the InternalsVisibleTo tests","run":"dotnet test --project tests/Architecture.Tests -c Release --no-build --filter-query \"/*/*/InternalsVisibleToTests/*\"","expect":0},
    {"id":"E4","title":"the audit concurrency tests","run":"dotnet test --project tests/Persistence.EfCore.PostgreSql.Tests -c Release --no-build --filter-query \"/*/*/AuditConcurrencyTests/*\"","expect":0},
    {"id":"PC","title":"plan-check of this plan","run":"node docs/spec/factory/.github/factory/plan-check.mjs specs/0025-m6-followups/plan.md --base HEAD","expect":0}
  ]
}
```

## Owner's decisions

The triage of 2026-12-08 is the owner's (decision log). Q1 is asked by this plan; T3 is written for its recommendation.

| # | Question | Options | Recommendation | Tickets |
|---|---|---|---|---|
| Q1 | **Field ids unique within a service.** The amendment of 2026-12-08 to `05` §6 says "the logical field id is unique per class (see 'Logical field ids' above)", and the separation of shared and tenant-owned values rests on it. "Logical field ids" does not state any uniqueness, and a `[FieldId]` pin is free text. What the separation needs is that no two protected members of one service share an id, since the key ring is the service's | (a) Add an amendment note under "Logical field ids", dated the day of the answer and citing this plan: a field id is unique within a service, also through a pin, and the approval test fails on a repeated id; it states that the note of 2026-12-08 on shared rows reads "unique per class" in that sense. (b) No change to the specification; T2's check stands on the approval test's own docs | **(a).** The specification is where an app's author reads the rule, and the security argument of the 2026-12-08 note points to a sentence that does not exist. (b) leaves that pointer dangling | T3 (dropped with (b)); T2 either way |

## Research

[research.md](./research.md) records:

- §1: what a retrying execution strategy of EF Core runs again, that a nested strategy call is not retried on its own (EF Core 11.0.0 source), and the idempotency of a commit whose outcome was lost (T8).

Everything else relied on is in this repository: the code listed under "Approach".

## Decision log

| Date | Decision | Reason | By |
|---|---|---|---|
| 2026-12-08 | **Owner's triage of #1368:** fix before M7 (messaging): the shared child under a non-shared root; field-id uniqueness (a sentence in the specification flagged for the owner); the write path's key zeroing; the audited context with only `[StoredInClear]` personal members; the security pack's UUID rule; the `InternalsVisibleTo` test over `src/`; the flaky `AuditConcurrencyTests` test with the dead guard in the same ticket; one docs ticket. Recorded, no ticket: late `Auth:Jwt:Providers` changes, `YAF5002` reported twice, the analysis gaps of `UnprotectedQueryableExtensions`, the wait on EF Core's SQL text. To M10: refusing `Shred` for a shared protected class. Dropped: the "find, else throw" helper | Given by the owner on 2026-12-08 and relayed to the planner by the orchestrator, citing #1368 | Owner, 2026-12-08 |
| 2026-12-08 | Folder `0025-m6-followups`, branch `docs/1368-plan-0025` | Next free number; the branch name is the orchestrator's brief | Planner |
| 2026-12-08 | Every item checked against 6c32c60; all eight planned items hold there, none is already fixed | "Where each item goes" | Planner |
| 2026-12-08 | T1 refuses a disagreeing graph at start instead of resolving the tenant per object | A declaring child of a tenant-owned root has a tenant; per object would add a second resolution and leave a shape that throws at the first save ("Alternatives"). Recorded as deviation 1 | Planner |
| 2026-12-08 | T5 makes the configuration work rather than refuse it | `05` §6 allows `[StoredInClear]` on personal members; §7 asks the audit to encrypt them; nothing in `05`, `09` or `10` forbids an audited context without protected fields | Planner |
| 2026-12-08 | T6's known tenants: the suite's two, those `NewTenant()` handed out, and the `tenant_id` of the security events read before and after | `SecurityEvent.Data` has no tenant key; `15` §2 makes `NewTenant()` the way a test gets a tenant | Planner |
| 2026-12-08 | T8 first reproduces the leading cause (a replayed delegate, research §1), then makes the transactions safe to replay; another cause stops the ticket | The failure came once under load and passed in the project alone; the plan cannot prove the cause without the reproduction | Planner |
| 2026-12-08 | T10 carries the `01` §2.1 date fix as an editorial change approved with its pull request, together with plan 0024's record, apart from T9's code docs (fix round 1 of the plan review, F1: `factory/ticket` refuses a plan changed together with code); the field-id sentence of `05` §6 is a question (Q1) and a ticket of its own (T3) | The date fix changes no meaning; the field-id sentence adds a rule to the specification | Planner |
| 2026-12-08 | Fix round 1 of the plan review: F1 (T9 split; plan 0024's record and the `01` §2.1 note move to the new T10, since `factory/ticket` refuses a plan changed with code), F2 (research §1 cites EF Core 11.0.0's nested execution: only the outer delegate is replayed), F3 (T8 runs the concurrent save itself through `instance.CreateScope()`), F4 (T8 keeps type `test` and says why; the pull request names the refactor), F5 (T6: the foreign tenant of the existing test is passed as known) | The plan review, round 1 | Planner |
| 2026-12-08 | Ticket keys of plan 0024 (T7, T9, T12, T14, T17, T18, T21, T23, T24, T29), wherever the text says "plan 0024's" or names that plan, are plan 0024's; plan 0023's T39 likewise | `plan-check.mjs` notes keys this plan does not have; the text says whose they are | Planner |

## Deviations from the specification

1. **`05` §6, as amended on 2026-12-08: a class that declares `ProtectedData = true` must agree with its graph** (T1): for each aggregate data class a set reaches, the classes with protected fields in its graph declare `ProtectedData = true` exactly when the aggregate's data class does, or the start fails. The amendment does not state this; it follows from the marker covering one class (`05` §4, `YafModelCheckConvention`) while one repository seals a whole graph. It only refuses graphs whose values would be sealed and opened under different tenants. Security-relevant and stricter; the plan is flagged for the owner with it.
2. **`05` §6, "Logical field ids"** (T3, by Q1 (a), if the owner agrees): a field id is unique within a service, and the approval test fails on a repeated id.

## Tickets

T1, T2, T3, T4, T6, T7, T8, T9 and T10 can start at once, at most three implementers at a time; T5 follows T1 (`ProtectionRegistration.cs`). T3 waits for the owner's answer to Q1 and is dropped with (b). No two tickets that may run at once share a file; no ticket touches a file in the policy's shared files. Each tier-high ticket waits for the owner's approving review; T3 and T10 are code-owned. No ticket changes `.github/workflows/`.

| Key | Title | Type | Area | Requirements | Depends on | Touches | Tier | Size | Failing test first | Verify |
|---|---|---|---|---|---|---|---|---|---|---|
| T1 | fix(persistence): refuse a graph that mixes shared and tenant protected data | fix | persistence | `05` §4, §6 (as amended 2026-12-08); `09` §1 S2; #1367 F1; deviation 1 | — | `src/Persistence.EfCore/Protection/ProtectionRegistration.cs`, `src/Persistence.EfCore/Protection/ProtectedDataStartupCheck.cs`, `tests/Persistence.EfCore.Tests/Protection/SharedProtectedDataTests.cs` | high | 140 | `SharedProtectedDataTests.Start_DeclaredChildUnderTenantOwnedRoot_FailsNamingBoth` (a tenant-owned aggregate data class with an owned child data class marked `[SharedAcrossTenants("reason", ProtectedData = true)]` that has a `[SecretData]` member) — fails: the host starts. `ProtectionRegistration` walks each aggregate data class a set reaches with its graph, as `ProtectedDataClasses` does, and passes to `ProtectedDataStartupCheck` each graph whose classes with protected fields declare `ProtectedData` differently from the aggregate's data class; the check fails naming the aggregate's class and each disagreeing class, and says to declare `ProtectedData = true` on both or on neither. Also `Start_DeclaredRootWithTenantOwnedProtectedChild_Fails` (an `ITenantOwnedMemento` child with a protected member under a declaring root), `Start_SharedRootWithoutDeclarationOverDeclaredChild_Fails`, `Start_DeclaredRootAndDeclaredChild_Starts`; the existing tests of the file keep passing unchanged. The summary of `ProtectionRegistration` no longer says the check "refuses" a shared protected class: it refuses an undeclared one and a disagreeing graph | `dotnet test --project tests/Persistence.EfCore.Tests -c Release` → passes; E1; V2; V1 |
| T2 | fix(testing): refuse repeated field ids in the field id approval | fix | testing | `05` §6 (logical field ids); `15` §3.1; #1365 F1 | — | `src/Testing/FieldIdAssert.cs`, `tests/Testing.Tests/FieldIdAssertTests.cs` | low | 80 | `FieldIdAssertTests.TwoFieldsWithOneId_FailsNamingTheIdAndBothClasses` — fails: no check exists. `MatchesApproved` checks, before it compares, that no id appears twice among the data classes it read, and throws `YafAssertionException` naming each repeated id and the classes that use it; the check is an internal method over the classes, which the test calls with two stand-in `IProtectedData` classes that pin one id. They carry no `[MementoData]`, so `MatchesApproved_SameIds_Passes` still reads only the assembly's two data classes. The `<exception>` docs and the remarks say that a repeated id fails. Also `DistinctIds_Pass` | `dotnet test --project tests/Testing.Tests -c Release` and `dotnet test --project samples/conference/tests/Catalog/Api.IntegrationTests -c Release --filter-query "/*/*/FieldIdApprovalTests/*"` (Docker) → pass; E2; V2; V1 |
| T3 | docs(spec): state that field ids are unique within a service | docs | spec | `05` §6 (logical field ids, and the note of 2026-12-08); Q1 (a); deviation 2 | — | `docs/spec/spec/05-persistence.md` | high | 10 | Check first: `grep -c "0025" docs/spec/spec/05-persistence.md` prints 0. Only after the owner answers Q1 (a). An amendment note under "Logical field ids", dated the day of the answer and citing this plan and Q1: a field id is unique within a service, also through a `[FieldId]` pin; the field-id approval test fails on a repeated id; the note of 2026-12-08 on rows shared across tenants reads "unique per class" in this sense | `grep -q "0025" docs/spec/spec/05-persistence.md && grep -q "unique within a service" docs/spec/spec/05-persistence.md` exits 0; V1 |
| T4 | fix(persistence): zero the gathered subject keys when resolving fails | fix | persistence | `05` §6 (per-subject keys); `09` §6; plan 0024's T9; #1314 | — | `src/Persistence.EfCore/Protection/SubjectKeyStore.cs`, `tests/Persistence.EfCore.PostgreSql.Tests/Protection/SubjectKeyStoreTests.cs` | high | 70 | `SubjectKeyStoreTests.ResolveAsync_UnwrapThrows_ZeroesTheGatheredKeys` (two subjects with stored keys; a key ring that records each unwrapped key and throws on the second unwrap, as `UnprotectTests` does for the read path) — fails: the first key's bytes are not zero. `ResolveAsync` zeroes every key of its dictionary in a `finally` unless it returns them, as `UnwrapLiveAsync` does. Also `ResolveAsync_InsertFails_ZeroesTheGatheredKeys` (a cached or unwrapped key gathered, then the insert of a missing subject fails, for example outside a transaction) | `dotnet test --project tests/Persistence.EfCore.PostgreSql.Tests -c Release` (Docker) → passes; V2; V1 |
| T5 | fix(persistence): give an audited context with clear personal members a protector | fix | persistence | `05` §6 (stored in clear), §7; `11` §2; plan 0024's T12; plan 0023's T39; #1317 | T1 | `src/Persistence.EfCore/Protection/ProtectionRegistration.cs`, `tests/Persistence.EfCore.Tests/Protection/StoredInClearRegistrationTests.cs`, `tests/Persistence.EfCore.PostgreSql.Tests/Audit/AuditStoredInClearTests.cs` | high | 140 | `StoredInClearRegistrationTests.AuditedContextWithOnlyStoredInClearMembers_GetsAProtector` (a context that implements `IAuditDbContext`, with an aggregate data class whose memento has a `[PersonalData, StoredInClear("reason")]` member and no protected member) — fails: no `IFieldProtector` is registered. `ProtectionRegistration` also registers the protector and the `encryption` and `lookup` purposes for a context that implements `IAuditDbContext` and reaches an audited data class (not `[NotAudited]`) with a `[StoredInClear]` member on its memento; re-encryption and its readiness check are not added for it. Also `PlainContextWithStoredInClearMembers_GetsNone` (no `IAuditDbContext`), and `AuditStoredInClearTests.Save_OnlyStoredInClearMembers_SealsThemInTheAudit` (PostgreSQL: the save succeeds, the audit row's `changes` hold the member sealed, not in clear). The summary of `ProtectionRegistration` names the new case | `dotnet test --project tests/Persistence.EfCore.Tests -c Release` and `dotnet test --project tests/Persistence.EfCore.PostgreSql.Tests -c Release` (Docker) → pass; V2; V1 |
| T6 | fix(testing): count only known tenants inside security event data | fix | testing | `15` §2, §5; `09` §8; plan 0024's T17; #1354 F1, #1302 | — | `src/Testing.Integration/Security/CrossTenantRequests{TEntryPoint,TDbContext}.cs`, `src/Testing.Integration/YafWebApplicationFactory{TEntryPoint,TDbContext}.cs`, `tests/Testing.Integration.Tests/Security/SecurityEventRowsCheckTests.cs` | high | 110 | `SecurityEventRowsCheckTests.NewRowOfTheUser_UnknownUuidInsideData_Passes` (a row of the suite's user with `tenant_id` null and, in `data`, a UUID that is no tenant: a message id) — fails: the check reports a foreign tenant. `SecurityEventRows.Check` takes the known tenants: the suite's two, every id `NewTenant()` returned (recorded in an internal set of the factory; its signature and result do not change), and the `tenant_id` of every row read before and after; a UUID inside `data` counts as a tenant only when it is one of them. `tenant_id` itself and the rule for other actors are unchanged. The existing `NewRowOfTheUser_TenantInsideData_Fails` keeps failing a known foreign tenant: the random foreign tenant it puts in `data` is passed to the check as known. Also `NewRowOfTheUser_IssuedTenantInsideData_Fails` (an id from `NewTenant()` of another test). The remarks of `CrossTenantRequests` say which UUIDs count | `dotnet test --project tests/Testing.Integration.Tests -c Release` (Docker) → passes; V2; V1 |
| T7 | test(architecture): check that the InternalsVisibleTo test reads every package | test | architecture | ADR-0041 (enforcement); `01` §2.1; #1346 F1 | — | `tests/Architecture.Tests/InternalsVisibleToTests.cs` | high | 50 | `InternalsVisibleToTests.EveryPackageUnderSrc_IsRead` lists each `src/<Name>/<Name>.csproj` from the repository root (the folder above `AppContext.BaseDirectory` that holds `YAF.slnx`) and fails for each `YAF.<Name>` assembly not in the test's output, saying to add the project reference to `Architecture.Tests.csproj`. It passes at once; its failure is shown by a local break, an empty project `src/Probe/Probe.csproj`, reverted. The two existing tests are unchanged | `dotnet test --project tests/Architecture.Tests -c Release` → passes; `git diff --name-only $BASE...HEAD` lists no file under `src/`; E3; V2; V1 |
| T8 | test(persistence): make the audit concurrency test safe to replay | test | persistence | `05` §7 (no lock); plan 0024's T24; #1363; #1348 F1; research §1 | — | `tests/Persistence.EfCore.PostgreSql.Tests/Audit/AuditConcurrencyTests.cs`, `src/Persistence.EfCore/Audit/AuditRegistration.cs` | high | 90 | `AuditConcurrencyTests.TwoTransactionsOfOneTenant_CommitReplayed_CountsTwoRows`: the same scenario with one transient failure injected after a commit (a test-only interceptor that throws, once, an exception Npgsql's strategy retries, checked in its source at 11.0.0 and cited in the pull request) — fails with three rows, which confirms the cause. The courses are made once, outside the delegates; the held transaction runs through `ExecuteInTransactionAsync` with a `verifySucceeded` that looks for its course by id; the concurrent save is run by the test itself in a scope of `instance.CreateScope()`, with its own transaction, and at most once; `Instance.SaveAsync` in `RepositoryProtectionTests.cs` is not used by this test and not changed. Both tests assert exactly 2 audit rows and one per course id. If the injection does not give three rows, the implementer stops and comments on the ticket. In the same ticket: the condition `!services.Any(… AuditSealerService)` at `AuditRegistration.cs` line 65 is removed, since it is always true since #1348; its comment keeps "one sealer loop per host", and the pull request cites the refusal and the early return that make it so. The type stays `test`: the ticket's concern is the test, and the removal changes no behaviour; the pull request body names it as a refactor in its own paragraph | `dotnet test --project tests/Persistence.EfCore.PostgreSql.Tests -c Release` (Docker) → passes; E4; V2; V1 |
| T9 | docs(persistence): correct the XML docs and the tenancy article after M6 | docs | docs | Owner's decision of 2026-12-08 (no eraser); `05` §6; #1362 F1, #1316 | — | `src/Persistence.EfCore/SharedAcrossTenantsAttribute.cs`, `src/Persistence.EfCore/Protection/UnprotectedQueryableExtensions.cs`, `src/Testing/YafArchitectureRuleSet.cs`, `docs/articles/tenancy.md` | high | 20 | Check first: `grep -c "eraser" src/Persistence.EfCore/SharedAcrossTenantsAttribute.cs` prints 1 and `grep -c "two logins" docs/articles/tenancy.md` prints 1. `ProtectedData`'s remarks: no eraser; the personal data leaves only through the class's `[Retention]` purge. `SharedTables`' `<returns>`: `{full name}: {reason}`, with ` (protected data)` for a declaring class. Both `<exception cref="NotSupportedException">` of `UnprotectedQueryableExtensions` add a protected `byte[]` member. `tenancy.md`: three logins and the maintenance role, as `testing.md` line 131. No plan or specification file changes (T10) | Both greps print 0; V2; V1 |
| T10 | docs(specs): bring plan 0024's record and a note of 01 in step | docs | specs | `yaf-writing-plans` rule 12; `01` §2.1; #1337 F1, #1357, #1361; the owner's decisions of 2026-12-08 on Q7 (a) | — | `specs/0024-m6-maintenance/plan.md`, `docs/spec/spec/01-repository-and-packages.md` | high | 25 | Check first: `grep -c "NextBatch_NoTransaction_IsRefused" specs/0024-m6-maintenance/plan.md` prints 0 and `grep -c "Amended 2026-12-08" docs/spec/spec/01-repository-and-packages.md` prints 0. Plan 0024: the decision-log row "Q6, Q7 and Q8" marks "erasure by overwrite" superseded by the two rows of 2026-12-08 after it; T21's row names `NextBatch_NoTransaction_IsRefused`; T23's row names the existing `Service_WithoutAuthenticationMethods_HasNone`; a decision-log row names this plan. `01` §2.1: the last sentence of the note "Amended 2026-12-07" (ADR-0041) moves into a note of its own, "Amended 2026-12-08", citing plan 0024's Q1 and Q6, with no change of meaning. No file outside these two changes | `grep -q "NextBatch_NoTransaction_IsRefused" specs/0024-m6-maintenance/plan.md && grep -q "Amended 2026-12-08" docs/spec/spec/01-repository-and-packages.md` exits 0; `node docs/spec/factory/.github/factory/plan-check.mjs specs/0024-m6-maintenance/plan.md --base HEAD` reports no new problem; V1 |

## Closing summary

| Issue | Items and tickets | Close after this plan? |
|---|---|---|
| #1368 | Now: 1 → T1; 2 → T2, T3; 3 → T4; 4 → T5; 6 → T6; 8 → T7; 9, 11 (the `<exception>`), 12 → T9; 13 → T10; 10 → T1, T9; 15, 17 → T8. Record: 5, 7, 11 (the analysis gaps), 16. Later: 14 (M10). Dropped: 18 | **Yes**, once the M10 item is in M10's plan or an issue of its own, and the four recorded items are in an issue of their own without the `factory` label, for the owner to triage later |
