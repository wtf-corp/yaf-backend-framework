# 0026 — Second round of M6 follow-ups: plan

**Spec** `specs/0000-framework/` (here `docs/spec/`): `05` §3 and §6 (read models, logical field ids, field protection, and the amendments of 2026-12-08 on field ids and on rows shared across tenants), §7 (audit trail), `08` §1 and `09` §3 (authentication schemes), `09` §1 S2 (fail closed), `11` §4 (retention), `15` §3.2 (test hosts), `18` §2 (the milestones and what each hands to a later one), ADR-0011, ADR-0018, ADR-0029. Sources: issue #1392, the Minor and Nit findings of plan `specs/0025-m6-followups/plan.md` (epic #1370); issue #1368, the follow-ups of plan `specs/0024-m6-maintenance/plan.md`, for the items plan 0025 did not plan; the pull requests they cite (#1312 and its pull request #1343, #1316 and #1347, #1350, #1365, #1382, #1383, #1384, #1388, #1389); the owner's decisions of 2026-12-08 (decision log). No `spec.md`: this is work of the initial build, so the plan cites the specification (`specs/AGENTS.md` rule 2) · **Status** Draft

## Approach

On 2026-12-08 the owner decided that #1392's items 1–4 become tickets, that its fifth note needs no action, and that the items of #1368 that plan 0025 left without a ticket are planned here too, together with the one it sent to M10 (decision log, first row). Every item was checked against `main` at e47ff7d before it was planned. All of them still hold there ("Where each item goes"). They become seven tickets:

1. **The fourth shape of the graph rule is untested (T1, #1392 item 1, #1384).** A test for a declaring aggregate over a protected child that neither declares nor is tenant-owned.
2. **`[Audited]` classes and the audit's protector (T2, #1392 item 2, #1389).** Registration and the audit interceptor decide "audited" by one predicate.
3. **Late provider settings (T3, plan 0024's T7, #1312, #1343).** A provider or a development issuer supplied after `AddAuthentication` fails the start.
4. **`YAF5002` reported twice (T4, #1350 F1).** A member of a plain interface reached through two memento interfaces is reported once.
5. **Two shapes the read-model helpers do not analyse (T5, #1316, #1347).** A `Select` whose whole body is a stored text, and a stored text inside a nested construction, are refused.
6. **The sealer test's wait (T6, plan 0024's T18).** The test waits for a sealed audit row, not for a line of EF Core's SQL log.
7. **The record and the field-id notes (T7, #1392 items 3 and 4; #1365 F2).** Plan 0024's pointer names one row; `05` §6 gives the right reason for unique field ids; ADR-0011's enforcement names the repeated-id failure; and `18` hands the `Shred` refusal to M10 in so many words (Q2 (a), answered by the owner on 2026-12-09).

**The fourth shape (T1).** At e47ff7d `ProtectedDataStartupCheck.Disagreement` (lines 61–77) words the remedy by the shape: a declaring child of a tenant-owned aggregate (`null =>`), a shared aggregate without the declaration (`false =>`), a tenant-owned child under a declaring aggregate (`true when … ITenantOwnedMemento`), and any other child under a declaring aggregate (`true =>`, line 72: "does not declare it: declare it on that class too, or drop the declaration of …"). `SharedProtectedDataTests` (lines 98–137) tests the first three and the agreeing graph, not the fourth. T1 adds `Start_DeclaredRootWithUndeclaredProtectedChild_Fails`, with a fixture of a declaring aggregate data class whose owned child data class has a key-ring-protected member and no marker. The code already does it, so the test passes at once; its failure is shown by a local break (the `true =>` arm's text changed), reverted before the commit ("Test strategy").

**`[Audited]` classes and the audit's protector (T2).** `AuditInterceptor.IsAudited` (line 80) audits a class marked `[Audited]`, and any aggregate or child data class not marked `[NotAudited]`. `ProtectionRegistration.AuditsClearMembers` (lines 109–115), which plan 0025's T5 added to give such a context its `IFieldProtector`, counts only the second kind. So a context that implements `IAuditDbContext` and whose only clear personal member is on an `[Audited]` class that is not an aggregate's still gets no protector, and its save throws "has no IFieldProtector", as in #1317. It fails closed. T2 makes `IsAudited` internal and has `AuditsClearMembers` call it, so the two cannot drift. Nothing else changes: the memento lookup and the `IAuditDbContext` condition stay.

**Late provider settings (T3).** Plan 0024's T7 (#1343) made `UseYafHttp` fail when `Auth:Jwt:Authority`, `Auth:Jwt:Audiences` or `Auth:ApiKey:Enabled` differ from what `JwtBearerSetup.Register` read. The scheme set also depends on two settings it does not compare (`JwtBearerSetup.cs` lines 48–58): the names under `Auth:Jwt:Providers`, one bearer scheme each, and whether a key of the development issuer is configured (`Authentication:Schemes:Bearer:SigningKeys`, `DevelopmentIssuer.Read`). A provider supplied later has no scheme. When `Register` chose `Bearer` alone, a late provider also makes `JwtBearerSetup.Configure` (line 151) stop treating `Bearer` as the top-level provider, so it gets no validation parameters. The reviewer of #1343 named both settings. #1368 names only the providers, but the development issuer chooses the schemes in the same way and is compared in the same place, in four more lines. T3 adds both to `AuthenticationRegistration`: the provider names as read and whether the development issuer was configured. `RequiredExtensionPoints.CheckSettingsUnchanged` compares them in every case, also with `Bearer` alone, since both change the scheme set there too. Provider names are compared without regard to case, as configuration keys are. The failure names `Auth:Jwt:Providers` or `Authentication:Schemes:Bearer:SigningKeys`, never a value. The remarks of `AddAuthentication` and the `<exception>` of `UseYafHttp` name the two settings. Reading every setting at request time was rejected for plan 0024's T7 and is rejected again ("Alternatives").

**`YAF5002` reported twice (T4).** `ProtectedTypeAnalyzer.Analyze` visits each memento interface and reports each protected member with an unsupported type among its own and its inherited members. It skips a member declared on another memento interface, which that interface reports. It does not skip one declared on a plain interface, so a plain `IHasCost` with a protected `Money Cost`, extended by two memento interfaces, gets the same diagnostic twice at `Cost`'s location. T4 keeps, per compilation (in `RegisterCompilationStartAction`), a thread-safe set of the members it reported at their own location in source, and reports such a member only the first time. A member that is not in source is still reported on each memento that reaches it, since each report has a location of its own. `MemberInheritedFromMemento_IsReportedOnce` and the other tests stay as they are.

**Two shapes the helpers do not analyse (T5).** `ProtectedProjection<T>.Of` (lines 36–110) reads only the direct slots of a final `Select` that constructs the row. Two shapes leave stored text in the result unseen. A `Select` whose body is a stored text itself, `contacts.Select(c => c.EmailProtected)`, gives `T = string` with no `[Protected]` member, so `Of` returns `null` and the query runs as it is. A stored text inside a nested construction, `new Row(c.Id, new Inner(c.EmailProtected))`, sits in a slot that is not a stored text itself, so nothing refuses it. T5 refuses both with `NotSupportedException`, as the other shapes are refused: a body that is a stored text, also through a conversion; and a slot that is a construction (`NewExpression`, `MemberInitExpression`, at any depth) with a stored text among its arguments or assignments. No query that worked and returned clear values changes. The remarks of `UnprotectedQueryableExtensions` name the two shapes, and they state what stays unanalysed: a stored text wrapped in a call or an operator (`c.EmailProtected.Trim()`), which cannot be told apart from a legitimate test such as `c.EmailProtected != null` without following types through the expression; and a query that does not end with the `Select`, which the remarks already require. YAF5001 still reports a protected column materialised without the helpers in a lambda written in the `Select`.

**The sealer test's wait (T6).** `SealerStartTests.HostStart_SealerLogsNoFailureAsync` (lines 19–41) advances the clock one seal interval and waits until EF Core's command log shows a statement with `min(` and `yaf_audit_seals`, the last command of each sealer run (`UnsealedAuditMonitor.MeasureAsync`). A change in how EF Core writes that query, or in the log category, makes the wait time out. The sealer gives no signal of a finished run: it logs only failures (event 2007), the heartbeat's last beat is not readable, and the gauges read zero before the first measurement. T6 waits on the database instead. After start, the test makes one audited change in a tenant of its own, as `AuditTrailTests` does. Each attempt of the wait advances the clock by one seal interval and reads whether that change's audit row is sealed, through `SeedAsync` as that test's `QueryAsync` does. A sealed row means either that a run after the start run sealed it, so the start run had ended and would have logged its failure, or that the start run itself found the tables and sealed, which is what the test proves. `LogAssert.ContainsNo(app.Logs, "The audit sealer did not seal")` stays. No production code changes.

**The record and the field-id notes (T7).** Three edits, all text:

- Plan 0024's decision-log row "Q6, Q7 and Q8" (line 331) says "erasure by overwrite (superseded by the two rows of 2026-12-08 after this one)", and the row at line 347 says the same. Only the row "Q7 (a), amended by the owner" (line 332) supersedes it. The row after it, "Q7 (a), the empty tenant id", is about the associated data. T7 makes both point to that one row.
- The note "Amended 2026-12-08" under "Logical field ids" in `05` §6 (line 196) gives as the reason for unique ids "since the key ring is the service's". That covers only key-ring fields, while the rule also holds for fields under a subject's key. T7 gives the reason that holds for both: the field id is what tells fields apart in the associated data (`logical field id ‖ row id ‖ tenant id`, line 188). This changes no rule. How the dated note is corrected is Q1.
- ADR-0011's Enforcement table (line 100) lists for the `fields.approved.txt` approval test only "a field id that changed or disappeared without a `[FieldId]` pin". Since #1383, `FieldIdAssert.RefuseRepeatedIds` also fails a repeated id. An accepted ADR is not edited except its status line (`adr/AGENTS.md` rule 1), but ADR-0010 carries an amendment note under its decision by the owner's decision of 2026-11-27. By Q1 (a), answered by the owner on 2026-12-09, T7 adds such a note under ADR-0011's Enforcement table, stating that the decision is unchanged.

**Refusing `Shred` for a shared protected class (#1365 F2).** The owner asked whether it can be done now without building M10's reader. It cannot, honestly. `05` §6 as amended says `RetentionAction.Shred` is refused at start for a class marked `[SharedAcrossTenants(ProtectedData = true)]`. At e47ff7d neither `[Retention]` nor `RetentionAction` exists in `src/`: `18` §2 (amendment of 2026-11-25) puts "`[Retention]` and its enumerations in M10", together with their reader. A check now would have to add those public types to `YAF.Domain` ahead of the design M10 makes for them, or check an attribute that no app can write. The smallest honest option is a hand-off in the specification M10 is planned from: one line in a dated amendment note of `18` §2, in the form of the amendment of 2026-12-07, which hands parts of M6 to later milestones. #1368 can then close. That is Q2, answered (a) by the owner on 2026-12-09: T7 carries the line.

**Not planned** ("Where each item goes"):

- #1392's fifth note (the 2026-12-08 note in `01` §2.1 carries only the clause #1337 added): no action, by the owner's decision. The clause that moved is the one that was wrong. The rest of the sentence still applies where it stands.
- The "find, else throw" helper of plan 0024's T14 stays dropped, by the owner's decision.
- What T5 leaves unanalysed (wrapped stored text, a query not ending with the `Select`) is stated in the helpers' remarks, not planned. Neither is an item of #1368.

**Owner decisions.** The decisions of 2026-12-08 are the owner's (decision log). Q1 and Q2 (under "Owner's decisions") were put to the owner with recommendations and answered on 2026-12-09, each as recommended ("q1, q2 as recomended"). The plan is flagged: it has tier-high tickets, two deviations (the `18` §2 hand-off and the ADR-0011 note, both by T7), and T7 amends the specification (`05` §6, `18` §2 by Q2 (a)) and ADR-0011.

**No guard is weakened.** No test is skipped, no assertion loosened, no analyzer suppressed. T1 adds a test. T2, T3 and T5 make checks stricter or make a valid configuration work. T4 removes a duplicate diagnostic and keeps every distinct one. T6 changes what a test waits for and keeps its assertion.

Files read to decide:

- Instructions and skills: `AGENTS.md` (path map, "Running the factory locally", "Token economy"), `docs/spec/agents/AGENTS.root.md`, the sections `adr/AGENTS.md` and `specs/AGENTS.md` of `docs/spec/agents/AGENTS.nested.md`, `docs/spec/factory/.claude/agents/planner.md`, the skills `yaf-writing-plans` (with its template) and `yaf-commits-and-pull-requests`, `docs/spec/factory/.github/factory/policy.json`, `plan-check.mjs`.
- Plans and issues: `specs/0025-m6-followups/plan.md` (the format model and source), `specs/0024-m6-maintenance/plan.md` (decision log, the rows of its T7, T11 and T18); #1392; #1368 with its triage comment; the reviews of #1343 (plan 0024's T7) and #1347 (plan 0024's T11); #1312.
- Specification and ADRs: `05` §6 (lines 186–222, with the amendments), §7; `18` §2 (the amendments of 2026-11-25 and 2026-12-07); ADR-0010 (its amendment note), ADR-0011.
- Code at e47ff7d: `src/Persistence.EfCore/Protection/` (`ProtectedDataStartupCheck.cs`, `ProtectionRegistration.cs`, `ProtectedProjection.cs`, `UnprotectedQueryableExtensions.cs`); `src/Persistence.EfCore/Audit/` (`AuditInterceptor.cs`, `AuditChanges.cs`, `AuditedAttribute.cs`, `AuditSealerService.cs`, `UnsealedAuditMonitor.cs`); `src/Http/Authentication/` (`JwtBearerSetup.cs`, `AuthenticationRegistration.cs`, `RequiredExtensionPoints.cs`, `DevelopmentIssuer.cs`); `src/Http/YafHttpBuilder.cs`, `src/Http/YafHttpExtensions.cs`; `src/Analyzers/Mementos/ProtectedTypeAnalyzer.cs`; `src/Infrastructure/Health/` (`IHeartbeatRegistry.cs`, `Heartbeat.cs`); `src/Testing/FieldIdAssert.cs`; `src/Domain/Mementos/` (the memento interfaces); `src/Testing.Integration/YafWebApplicationFactory{TEntryPoint,TDbContext}.cs`. Tests: `tests/Persistence.EfCore.Tests/Protection/` (`SharedProtectedDataTests.cs`, `StoredInClearRegistrationTests.cs`, `ProtectedProjectionTests.cs`); `tests/Http.Tests/Authentication/StartupTests.cs`; `tests/Analyzers.Tests/Mementos/ProtectedTypeAnalyzerTests.cs`; `samples/conference/tests/Catalog/Api.IntegrationTests/Audit/` (`SealerStartTests.cs`, `AuditTrailTests.cs`). A search of `src/` for `RetentionAction` and `RetentionAttribute` finds nothing.

### Where each item goes

| # | Item | Checked at e47ff7d | Verdict | Ticket or reason |
|---|---|---|---|---|
| 1 | #1392 item 1: the fourth shape of the graph rule untested (#1384) | holds: no test produces "does not declare it" (`ProtectedDataStartupCheck.cs:72`) | now | T1 |
| 2 | #1392 item 2: `[Audited]` classes left out of `AuditsClearMembers` (#1389) | holds: `ProtectionRegistration.cs:109–115` against `AuditInterceptor.cs:80` | now | T2 |
| 3 | #1392 item 3: plan 0024's pointer to "the two rows of 2026-12-08" (#1388) | holds: lines 331 and 347 | now | T7 |
| 4 | #1392 item 4: the reason for unique field ids in `05` §6; ADR-0011's enforcement row (#1382, #1383) | holds: `05-persistence.md:196`; ADR-0011 line 100 | now, Q1 (a) | T7 |
| 5 | #1392 note: `01` §2.1's note of 2026-12-08 carries one clause | — | none | Owner's decision: the rest of the sentence still applies where it stands |
| 6 | #1368: late `Auth:Jwt:Providers` changes (plan 0024's T7, #1312) | holds: `AuthenticationRegistration` records no providers | now | T3 (with the development issuer) |
| 7 | #1368: `YAF5002` reported twice (#1350 F1) | holds: `ProtectedTypeAnalyzer.cs:55–60` skips only members of memento interfaces | now | T4 |
| 8 | #1368: `UnprotectedQueryableExtensions` shapes not analysed (#1316) | holds: `ProtectedProjection.cs:40–45` returns `null` for a non-construction body; nested arguments are not read | now | T5 |
| 9 | #1368: the T18 test waits on EF Core's SQL text (plan 0024's T18) | holds: `SealerStartTests.cs:28–39` | now | T6 |
| 10 | #1368: refusing `Shred` for a shared protected class (#1365 F2) | holds: `05` §6 states it; no `[Retention]` exists | hand-off, Q2 (a) | T7: a line in `18` §2 hands it to M10 |
| 11 | #1368: the "find, else throw" helper (plan 0024's T14) | — | drop | Owner's decision |

### Alternatives rejected

| Alternative | Why not |
|---|---|
| T2 by copying `[Audited]` into `AuditsClearMembers` | Two copies of one rule drifted once already; one predicate cannot |
| T3 by registering a scheme for every possible provider, or deciding at request time | Rejected for plan 0024's T7: it changes the scheme set of hosts that work and moves a security decision to each request; `09` §1 puts it at the start |
| T3 for `Auth:Jwt:Providers` only | A late development-issuer key leaves the schemes out of step in the same way (#1343's review), and is compared in the same place |
| T4 by rewording the analyzer's comment only | Two equal errors at one location stay; #1350 F1 asks for one |
| T4 by reporting the plain interface's member from the plain interface | Finding the memento interfaces that extend it needs a search of the whole compilation; the per-compilation set is a few lines |
| T5 by refusing any stored text anywhere in the `Select` | Refuses a legitimate test such as `HasEmail = c.EmailProtected != null`, which returns no text |
| T6 by a signal in the sealer (a log at the end of a run, or a readable heartbeat) | Production code and a telemetry name for a test's wait; the database already shows the result |
| T6 by deleting the wait | The test would assert before the start run ended and pass whether or not it failed |
| Shred: adding `[Retention]` and `RetentionAction` now (Q2 (c), not chosen) | Public types of M10's design (`18` §2), made before their reader and their design |

## Affected packages

| Layer | Package / area | Change |
|---|---|---|
| Core | none | none |
| Domain | none | none |
| Application | none | none |
| Infrastructure | none | none |
| Persistence | `YAF.Persistence.EfCore` | One "audited" predicate for registration and the interceptor (T2); two more projection shapes refused, and the helpers' remarks (T5) |
| Http | `YAF.Http` | The provider names and the development issuer compared at start, with the XML docs (T3) |
| Adapters | none | none |
| Testing (`Testing`, `Testing.Integration`) | none | none |
| Analyzers | `YAF.Analyzers` | `YAF5002` reported once per member in source (T4) |
| Sample | `samples/conference/tests/` | The sealer test's wait (T6) |
| Templates | none | none (M13) |
| Docs | `docs/spec/` | `05` §6 reason (T7, Q1 (a)); ADR-0011 amendment note (T7, Q1 (a)); `18` §2 hand-off (T7, Q2 (a)) |
| Plans (not a layer) | `specs/0024-m6-maintenance/plan.md` | Its pointer (T7) |
| Tests (not a layer) | `tests/` | T1 and each ticket's tests |

## Public API, schema and error-code delta

- **Added** none.
- **Changed**, with no line in an approved file:
  - `ProtectionRegistration` gives the field protector to an audited context whose clear personal member is on a class marked `[Audited]` too (T2). `AuditInterceptor.IsAudited` becomes `internal`.
  - `UseYafHttp` also fails the start when the provider names under `Auth:Jwt:Providers`, or whether a development-issuer key is configured, differ from what `AddAuthentication` read (T3). The internal `AuthenticationRegistration` gains two members. The XML docs of `AddAuthentication` and `UseYafHttp` say so.
  - `YAF5002` is reported once for a member in source reached through several memento interfaces (T4).
  - `ToUnprotectedListAsync` and `FirstOrDefaultUnprotectedAsync` throw `NotSupportedException` for a `Select` whose body is a stored text, and for a stored text in a nested construction (T5). Their remarks say so.
- **Removed** none.

No public member, error code, schema, contract, configuration key, telemetry name or dependency changes. The configuration keys T3 compares already exist.

Breaking: no. Nothing is released: `origin` has no tag on 2026-12-08. T3 and T5 refuse configurations and queries that misbehaved before. Their pull requests say so.
New dependency: no.

```factory:delta
{ "publicApi": [], "schema": [], "errorCodes": [], "contracts": [], "configuration": [], "telemetry": [], "dependencies": [], "editorconfig": [] }
```

## Schema and migration plan

None.

## Test strategy

There are no requirements `R…`. The targets are the sections cited above and the items of #1392 and #1368.

| What must be true | Section / item | Ticket | Level | Test project / check |
|---|---|---|---|---|
| A declaring aggregate over an undeclared protected child fails the start with the remedy "does not declare it" | `05` §6 (amendment of 2026-12-08); item 1 | T1 | unit (host) | `Persistence.EfCore.Tests`; E1 |
| An audited context whose clear personal member is on an `[Audited]` class gets a protector | `05` §6, §7; item 2 | T2 | unit (registration) | `Persistence.EfCore.Tests`; E2 |
| A provider or a development-issuer key supplied after `AddAuthentication` fails the start; unchanged settings start | `08` §1, `09` §3, `09` §1 S2; item 6 | T3 | integration (test host) | `Http.Tests`; E3 |
| `YAF5002` is reported once for a member of a plain interface reached through two memento interfaces | `05` §6; item 7 | T4 | unit (analyzer) | `Analyzers.Tests`; E4 |
| A whole-body stored-text `Select` and a stored text in a nested construction are refused | `05` §3, §6 (read models); item 8 | T5 | unit | `Persistence.EfCore.Tests`; E5 |
| The sealer test waits for a sealed row and still finds no failure at start | `05` §7, `15` §3.2; item 9 | T6 | integration (PostgreSQL) | `Catalog.Api.IntegrationTests`; E6 |
| Plan 0024's pointer, `05` §6, ADR-0011 and `18` §2 match the decisions | items 3, 4, 10 | T7 | documentation check | T7's verify |

**Tests of code that already works** (T1): a test written for behaviour that exists passes at once. Its failure is shown by a local break, reverted before the commit, and the pull request names the break and the failure it gave (plans 0016, 0019, 0021, 0024, 0025).

## Risks and rollback

| Risk | Likelihood | Mitigation | Rollback |
|---|---|---|---|
| T3 fails the start of a test host that adds a provider late and worked by accident | Low | Such a provider had no scheme, and with `Bearer` alone the top level lost its validation parameters; the message names the key and says to set it before `AddAuthentication` | Revert T3 |
| T5 refuses a read model that nests a stored text and decrypts it itself | Low | Stored text never leaves the helpers (`05` §6 read models); the message names the member | Revert T5 |
| T4's set hides a second, distinct diagnostic | Low | The set holds only members reported at their own location in source; each other report keeps its location | Revert T4 |
| T6's wait times out because its change is never sealed | Low | Each attempt advances the clock, so a run follows; the timeout stays 30 s | Revert T6 |
| Five tier-high tickets wait for the owner | Certain | All are under 140 lines; T1 and T6 merge on their own meanwhile | — |

## Verification commands

Git Bash, repository root, on the ticket's branch; `BASE` is `origin/main`.

V1, every ticket: `git diff --name-only $BASE...HEAD` lists only the ticket's touches; `node docs/spec/factory/.github/factory/size.mjs $BASE HEAD` stays at the estimate or below and within 400; `node .github/scripts/sync-references.mjs --check` and `node .github/scripts/validate-instructions.mjs` exit 0.

V2, every code and test ticket, expected 0 warnings, 0 errors, all tests passing (Docker running for the categories Docker and E2E):

    dotnet restore YAF.slnx && dotnet build YAF.slnx -c Release --no-restore && dotnet test --solution YAF.slnx -c Release --no-build

The whole plan, on `main` after the last ticket: `node docs/spec/factory/.github/factory/exit-check.mjs specs/0026-m6-second-followups/plan.md --post` runs the block below, checks that every ticket is closed and that the `ci.yml` run of the commit passed, and posts the result on the epic.

```factory:exit
{
  "criteria": [
    {"text":"The full solution passes with and without Docker","checks":["X2","X3"]},
    {"text":"A declaring aggregate over an undeclared protected child fails the start (#1392 item 1; T1)","checks":["E1"]},
    {"text":"An audited context with clear personal members on an [Audited] class gets a protector (#1392 item 2; T2)","checks":["E2"]},
    {"text":"Late provider or development-issuer settings fail the start (#1368; T3)","checks":["E3"]},
    {"text":"YAF5002 is reported once per member (#1368; T4)","checks":["E4"]},
    {"text":"The read-model helpers refuse the two unanalysed shapes (#1368; T5)","checks":["E5"]},
    {"text":"The sealer test waits for a sealed row (#1368; T6)","checks":["E6"]},
    {"text":"The plan still passes the plan gate's checks","checks":["PC"]}
  ],
  "checks": [
    {"id":"X2","title":"restore, build and all tests, with Docker","run":"dotnet restore YAF.slnx && dotnet build YAF.slnx -c Release --no-restore && dotnet test --solution YAF.slnx -c Release --no-build","expect":0},
    {"id":"X3","title":"all tests without Docker","run":"dotnet test --solution YAF.slnx -c Release --no-build --filter-not-trait \"Category=Docker\"","expect":0},
    {"id":"E1","title":"the shared protected data checks","run":"dotnet test --project tests/Persistence.EfCore.Tests -c Release --no-build --filter-query \"/*/*/SharedProtectedDataTests/*\"","expect":0},
    {"id":"E2","title":"the stored-in-clear registration","run":"dotnet test --project tests/Persistence.EfCore.Tests -c Release --no-build --filter-query \"/*/*/StoredInClearRegistrationTests/*\"","expect":0},
    {"id":"E3","title":"the HTTP startup checks","run":"dotnet test --project tests/Http.Tests -c Release --no-build --filter-query \"/*/*/StartupTests/*\"","expect":0},
    {"id":"E4","title":"the protected type analyzer","run":"dotnet test --project tests/Analyzers.Tests -c Release --no-build --filter-query \"/*/*/ProtectedTypeAnalyzerTests/*\"","expect":0},
    {"id":"E5","title":"the read-model projection checks","run":"dotnet test --project tests/Persistence.EfCore.Tests -c Release --no-build --filter-query \"/*/*/ProtectedProjectionTests/*\"","expect":0},
    {"id":"E6","title":"the sealer start tests","run":"dotnet test --project samples/conference/tests/Catalog/Api.IntegrationTests -c Release --no-build --filter-query \"/*/*/SealerStartTests/*\"","expect":0},
    {"id":"PC","title":"plan-check of this plan","run":"node docs/spec/factory/.github/factory/plan-check.mjs specs/0026-m6-second-followups/plan.md --base HEAD","expect":0}
  ]
}
```

## Owner's decisions

The decisions of 2026-12-08 are the owner's (decision log). Q1 and Q2 were asked by this plan and answered (a) each by the owner on 2026-12-09.

| # | Question | Options | Recommendation | Tickets |
|---|---|---|---|---|
| Q1 | **How the field-id notes are corrected.** The note "Amended 2026-12-08" in `05` §6 gives a reason for unique field ids that covers key-ring fields only. ADR-0011's Enforcement table does not list the repeated-id failure, and an accepted ADR is not edited except its status line (`adr/AGENTS.md` rule 1) | (a) Correct the reason inside the note of 2026-12-08, which merged the same day, with no change of rule, and record it in this plan's decision log; add to ADR-0011, under its Enforcement table, an amendment note dated the day of the answer (2026-12-09) and citing this plan, as ADR-0010 has one, stating that the approval test also fails a repeated id and that the decision is unchanged. (b) Leave the note of 2026-12-08 as it is and add a second dated note after it with the corrected reason; ADR-0011 as in (a). (c) Correct `05` §6 as in (a) and leave ADR-0011 unchanged | **Answered (a), as recommended, on 2026-12-09.** (a): the wrong text is one subordinate clause of a note of the same day; a second note to fix a clause makes the section harder to read. The ADR note follows the one precedent there is, and changes no decision | T7 |
| Q2 | **Refusing `RetentionAction.Shred` for a shared protected class (#1365 F2).** `05` §6 as amended states the refusal, but `[Retention]` and `RetentionAction` do not exist until M10 (`18` §2), so nothing can check it now | (a) T7 adds one line to `18` §2, in a dated amendment note citing this plan, as the amendment of 2026-12-07 hands parts of M6 to later milestones: "From `05` §6 (as amended 2026-12-08): refusing `RetentionAction.Shred` at start for a class marked `[SharedAcrossTenants(ProtectedData = true)]` (M10, with the `[Retention]` reader)". (b) Record the hand-off only in this plan's decision log. (c) A ticket now that adds `[Retention]` and `RetentionAction` to `YAF.Domain` and the check | **Answered (a), as recommended, on 2026-12-09.** (a): M10 is planned from `18` and the sections it cites. A line there is a hand-off its planner cannot miss, and #1368 can close. (b) relies on the M10 planner reading this plan. (c) adds public types ahead of M10's design | T7 |

## Research

None. Everything relied on is in this repository: the code listed under "Approach". No third-party behaviour is new to this plan. T3 relies on configuration keys being case-insensitive, as plan 0024's T7 already did, and T6 on the test clock driving the sealer's `PeriodicTimer`, as the existing test does.

## Decision log

| Date | Decision | Reason | By |
|---|---|---|---|
| 2026-12-08 | **Owner's decisions:** (1) #1392 items 1–4 become tickets; item 5 (the `01` §2.1 note carries only #1337's clause) gets no action: the clause that moved is the one that was wrong, and the rest of the sentence still applies where it stands. (2) #1368's leftovers go into this plan ("write plan 0026 with #1368's leftovers"), replacing plan 0025's "recorded, no ticket" for late `Auth:Jwt:Providers` changes, `YAF5002` reported twice, the shapes `UnprotectedQueryableExtensions` does not analyse, and the wait of plan 0024's T18 on EF Core's SQL text; and the item plan 0025 sent to M10, refusing `Shred` for a shared protected class, which is checked here, and if it cannot be done sensibly now goes to the owner as a question. (3) The "find, else throw" helper stays dropped | Given by the owner on 2026-12-08 and relayed to the planner by the orchestrator, citing #1392 and #1368 | Owner, 2026-12-08 |
| 2026-12-08 | Folder `0026-m6-second-followups`, branch `docs/1392-plan-0026` | Next free number; the branch name is the orchestrator's brief | Planner |
| 2026-12-08 | Every item checked against e47ff7d; all hold there, none is already fixed | "Where each item goes" | Planner |
| 2026-12-08 | The `Shred` refusal cannot be built now: no `[Retention]` exists, and `18` §2 puts it and its reader in M10. Put to the owner as Q2, recommending a hand-off line in `18` §2 | The owner asked for a question, with options, when the item cannot be done sensibly | Planner |
| 2026-12-09 | **Q1: (a). Q2: (a).** "q1, q2 as recomended". Q1: the reason in the `05` §6 note of 2026-12-08 is corrected in place; ADR-0011 gets an amendment note dated 2026-12-09 under its Enforcement table. Q2: T7 adds the hand-off line to `18` §2 in an amendment note dated 2026-12-09. The conditionals of the plan and T7 take the decided form | The owner's answers of 2026-12-09, relayed by the orchestrator | Owner, 2026-12-09 |
| 2026-12-08 | Plan review, round 1: F1 (T7 greps for `specs/0026-m6-second-followups`, and checks `18` first), F2 (T7 greps for plan 0024's second pointer, "two rows that supersede"), F3 (the `18` §2 hand-off and the ADR-0011 note are deviations 1 and 2, which T7's notes cite), F4 (T4 writes no test for a member not in source, and says why); T4 states how the set behaves in the build and the IDE; T3 states that a late development-issuer key outside Development fails closed on purpose | The plan review, round 1 | Planner |
| 2026-12-08 | T3 compares the development-issuer key too, not only `Auth:Jwt:Providers` | It chooses the schemes in the same way, the reviewer of #1343 named it with the providers, and it is compared in the same place | Planner |
| 2026-12-08 | T5 refuses the two shapes #1368 names and leaves wrapped stored text to the remarks | Telling a transformation of stored text from a test on it needs type flow through the expression; refusing both would break legitimate read models ("Alternatives") | Planner |
| 2026-12-08 | T6 waits on a sealed audit row of the test's own change, advancing the clock on each attempt | The sealer gives no signal of a finished run without production changes; the database does | Planner |
| 2026-12-08 | Items 3 and 4 of #1392 and the `Shred` hand-off are one ticket (T7): a plan, the specification and an ADR in one pull request, apart from code | A plan changes in its own pull request, never with code (`factory/ticket`); a plan and a specification may change together (#1365, #1388) | Planner |
| 2026-12-08 | Ticket keys of plan 0024 (T7, T11, T14, T18), wherever the text says "plan 0024's", and of plan 0025 (T5), wherever it says "plan 0025's", are those plans', not this plan's keys of the same name | `plan-check.mjs` notes keys this plan does not have, or that it has with another meaning; the text says whose they are | Planner |

## Deviations from the specification

1. **`18` §2: the refusal of `RetentionAction.Shred` for a class marked `[SharedAcrossTenants(ProtectedData = true)]`, which `05` §6 as amended on 2026-12-08 states, is handed from M6 to M10** (T7, by Q2 (a)). M6 cannot check it: `[Retention]` and its reader are M10's (`18` §2, amendment of 2026-11-25). The rule itself is unchanged. T7's amendment note in `18` §2 cites this deviation.
2. **ADR-0011: an amendment note under its Enforcement table** (T7, by Q1 (a)): the `fields.approved.txt` approval test also fails a repeated field id (`05` §6, amendment of 2026-12-08; #1383). An accepted ADR is otherwise not edited (`adr/AGENTS.md` rule 1); ADR-0010's note of 2026-11-27 is the precedent. The decision is unchanged. T7's note cites this deviation.

The corrected reason in the `05` §6 note of 2026-12-08 (T7, Q1) changes no rule. It is an editorial correction, recorded in the decision log, not a deviation.

## Tickets

All seven tickets are independent and may start at once, at most three implementers at a time. No two tickets share a file. T2 and T5 both change `src/Persistence.EfCore/Protection/` but different files, and T1, T2 and T5 add tests to different files of `tests/Persistence.EfCore.Tests/Protection/`. No ticket touches a file in the policy's shared files or `.github/workflows/`. Each tier-high ticket waits for the owner's approving review. T7 is code-owned; it follows the owner's answers to Q1 and Q2, (a) each, of 2026-12-09.

| Key | Title | Type | Area | Requirements | Depends on | Touches | Tier | Size | Failing test first | Verify |
|---|---|---|---|---|---|---|---|---|---|---|
| T1 | test(persistence): cover an undeclared protected child under a declaring aggregate | test | persistence | `05` §6 (amendment of 2026-12-08, the graph rule); #1392 item 1; #1384 | — | `tests/Persistence.EfCore.Tests/Protection/SharedProtectedDataTests.cs` | low | 50 | `SharedProtectedDataTests.Start_DeclaredRootWithUndeclaredProtectedChild_Fails`: a declaring aggregate data class (`[SharedAcrossTenants("test fixture", ProtectedData = true)]`) with an owned child data class that has a key-ring `[SecretData]` member, no marker and no `ITenantOwnedMemento`; the start throws `OptionsValidationException` with a message matching `*protected-data*<aggregate>*<child>*does not declare it*`. It passes at once. Its failure is shown by a local break, the `true =>` arm of `ProtectedDataStartupCheck.Disagreement` reworded, reverted before the commit; the pull request names the break and the failure. No file under `src/` changes | `dotnet test --project tests/Persistence.EfCore.Tests -c Release` → passes; `git diff --name-only $BASE...HEAD` lists no file under `src/`; E1; V2; V1 |
| T2 | fix(persistence): count classes marked Audited when an audit needs a protector | fix | persistence | `05` §6 (stored in clear), §7; `09` §1 S2; #1392 item 2; #1389, #1317 | — | `src/Persistence.EfCore/Protection/ProtectionRegistration.cs`, `src/Persistence.EfCore/Audit/AuditInterceptor.cs`, `tests/Persistence.EfCore.Tests/Protection/StoredInClearRegistrationTests.cs` | high | 50 | `StoredInClearRegistrationTests.AuditedContextWithAuditedClassClearMembers_GetsAProtector`: a context that implements `IAuditDbContext` with a set of a class marked `[Audited]` that is no aggregate or child data class and implements a memento interface (derived from `IEntityMemento`) with a `[PersonalData, StoredInClear("reason")]` member — fails: no `IFieldProtector` is registered. `AuditInterceptor.IsAudited` becomes `internal static`; `ProtectionRegistration.AuditsClearMembers` uses it in place of its own aggregate-or-child test. Also `PlainContextWithAuditedClassClearMembers_GetsNone` (the same class in a context without `IAuditDbContext`). The existing tests of the file keep passing unchanged; the summary of `ProtectionRegistration` says "audited" as the interceptor decides it | `dotnet test --project tests/Persistence.EfCore.Tests -c Release` → passes; E2; V2; V1 |
| T3 | fix(http): fail the start when auth providers change after registration | fix | http | `08` §1; `09` §3, §1 S2; plan 0024's T7; #1312, #1343 (review question) | — | `src/Http/Authentication/AuthenticationRegistration.cs`, `src/Http/Authentication/JwtBearerSetup.cs`, `src/Http/Authentication/RequiredExtensionPoints.cs`, `src/Http/YafHttpBuilder.cs`, `src/Http/YafHttpExtensions.cs`, `tests/Http.Tests/Authentication/StartupTests.cs` | high | 130 | `StartupTests.ProviderAddedAfterAddAuthentication_FailsTheStartNamingIt` (`Auth:Jwt:Providers:<name>:Authority` and its audiences supplied through the late settings of `BuildWithLateSettings`, with `Bearer` alone before) — fails: the host starts. `JwtBearerSetup.Register` records in `AuthenticationRegistration` the provider names it read and whether `DevelopmentIssuer.Read` found a key; `CheckSettingsUnchanged` compares both with the built host's configuration in every case, provider names without regard to case, and fails naming `Auth:Jwt:Providers` or `Authentication:Schemes:Bearer:SigningKeys`, never a value. It records whether a key is configured, not `IsTrusted`, so a key supplied late outside Development fails the start too: that fails closed on purpose, since such a key is refused there anyway (`DevelopmentIssuer`). Also `ProviderRemovedAfterAddAuthentication_FailsTheStart`, `DevelopmentIssuerKeyAddedAfterAddAuthentication_FailsTheStart` (Development environment), `ProvidersUnchanged_Starts`. The existing tests keep passing, among them `AuthoritySetAfterAddAuthentication_WithTheBearerSchemeAlone_Starts`. The remarks of `AddAuthentication` and the `<exception>` of `UseYafHttp` name the two settings | `dotnet test --project tests/Http.Tests -c Release` → passes; E3; V2; V1 |
| T4 | fix(analyzers): report YAF5002 once for a member reached through two mementos | fix | analyzers | `05` §6 (supported protected types); #1350 F1 | — | `src/Analyzers/Mementos/ProtectedTypeAnalyzer.cs`, `tests/Analyzers.Tests/Mementos/ProtectedTypeAnalyzerTests.cs` | high | 60 | `ProtectedTypeAnalyzerTests.MemberOfPlainInterfaceReachedThroughTwoMementos_IsReportedOnce` (a plain interface with a protected `Money` member, extended by two memento interfaces; one expected diagnostic at the member) — fails: the verifier finds two. `Initialize` creates, per compilation start, a set of `IPropertySymbol` (`SymbolEqualityComparer.Default`) safe for concurrent use; `Analyze` reports a member at its own location in source only when it adds it to the set; a member not in source is reported on each memento as before. No test is written for a member not in source: that path does not consult the set and its code does not change, and the existing tests keep passing. The set decides only within one compilation, which the build analyses whole, so the build, which is the gate, reports exactly once. In the IDE's analysis of one document a diagnostic outside that document is dropped anyway, so the IDE shows it at most once; that is no change. The summary comment says how a member is reported once | `dotnet test --project tests/Analyzers.Tests -c Release` → passes; E4; V2; V1 |
| T5 | fix(persistence): refuse stored text in a whole-body or nested read-model projection | fix | persistence | `05` §3, §6 (read models); `09` §1 S2; plan 0024's T11; #1316, #1347 (review question) | — | `src/Persistence.EfCore/Protection/ProtectedProjection.cs`, `src/Persistence.EfCore/Protection/UnprotectedQueryableExtensions.cs`, `tests/Persistence.EfCore.Tests/Protection/ProtectedProjectionTests.cs` | high | 120 | `ProtectedProjectionTests.SelectOfStoredTextAlone_IsRefused` (`s_contacts.Select(selector)` with `selector = contact => contact.EmailProtected`, so `T` is `string`) — fails: `Of` returns `null`. `Of` refuses, with `NotSupportedException` naming the data class and the stored-text member, a selector whose body, through any conversion, is a stored text. Also `StoredTextInANestedConstruction_IsRefused` (`new PlainNested(contact.Id, new PlainInner(contact.EmailProtected))`): a slot that is a `NewExpression` or `MemberInitExpression`, at any depth, with a stored text among its arguments or assignments is refused naming the outer member; `NestedConstructionWithoutStoredText_RunsAsItIs`; the existing tests keep passing. The remarks of `UnprotectedQueryableExtensions` and both `<exception cref="NotSupportedException">` name the two shapes, and the remarks state what is not analysed: a stored text wrapped in a call or an operator, and a query that does not end with the `Select` | `dotnet test --project tests/Persistence.EfCore.Tests -c Release` → passes; E5; V2; V1 |
| T6 | test(sample): wait for a sealed row instead of EF Core's SQL text | test | sample | `05` §7; `15` §3.2; plan 0024's T18 | — | `samples/conference/tests/Catalog/Api.IntegrationTests/Audit/SealerStartTests.cs` | low | 70 | Check first: `grep -c "Database.Command" samples/conference/tests/Catalog/Api.IntegrationTests/Audit/SealerStartTests.cs` prints 1. `HostStart_SealerLogsNoFailureAsync` makes, after `InitializeAsync`, one audited change as a new organiser in a tenant of its own (as `AuditTrailTests` does: `NewTenant()`, `Auth.User(…)`, a session created through the API); `Eventually.Async` then, on each attempt, advances `app.Clock` by one `AuditOptions.SealInterval` and reads through `SeedAsync` the count of seals of that session's audit rows, until it is at least one, within 30 s. `LogAssert.ContainsNo(app.Logs, "The audit sealer did not seal")` stays. The test's comment says why a sealed row means the start run has ended or has succeeded. The rewritten test passes at once. Its failure is shown by a local break, reverted before the commit: a command interceptor added to the test's own host that throws on the sealer's first command, so that the start run logs event 2007; the pull request names the break and the failure. `MigratorFails_InitializeFailsAsync` is unchanged | The grep prints 0; `dotnet test --project samples/conference/tests/Catalog/Api.IntegrationTests -c Release --filter-query "/*/*/SealerStartTests/*"` (Docker) → passes; E6; V2; V1 |
| T7 | docs(specs): bring plan 0024's pointer and the field-id notes in step | docs | specs | `yaf-writing-plans` rule 12; `05` §6 (Logical field ids, amendment of 2026-12-08); ADR-0011 (Enforcement); `18` §2; #1392 items 3 and 4; #1365 F2; Q1, Q2; deviations 1 and 2 | — | `specs/0024-m6-maintenance/plan.md`, `docs/spec/spec/05-persistence.md`, `docs/spec/adr/0011-data-protection-at-rest.md`, `docs/spec/spec/18-build-plan.md` | high | 30 | Check first: `grep -c "the two rows of 2026-12-08" specs/0024-m6-maintenance/plan.md` prints 1, `grep -c "two rows that supersede" specs/0024-m6-maintenance/plan.md` prints 1, `grep -c "key ring is the service's" docs/spec/spec/05-persistence.md` prints 1, and `grep -c "specs/0026-m6-second-followups" docs/spec/adr/0011-data-protection-at-rest.md` and `grep -c "specs/0026-m6-second-followups" docs/spec/spec/18-build-plan.md` print 0. Plan 0024: the rows at lines 331 and 347 point to the one row "Q7 (a), amended by the owner"; a decision-log row names this plan. `05` §6, by Q1 (a): in the note of 2026-12-08 "since the key ring is the service's" becomes "since the field id tells fields apart in the associated data", with no other change. ADR-0011, by Q1 (a): an amendment note under the Enforcement table, "Amended 2026-12-09", citing this plan (`specs/0026-m6-second-followups/plan.md`) and deviation 2: the `fields.approved.txt` approval test also fails a repeated field id (`05` §6), and the decision is unchanged. `18` §2, by Q2 (a): an amendment note "Amended 2026-12-09" citing this plan (`specs/0026-m6-second-followups/plan.md`) and deviation 1, with the line of Q2 (a). No other file changes | `grep -c "the two rows of 2026-12-08" specs/0024-m6-maintenance/plan.md`, `grep -c "two rows that supersede" specs/0024-m6-maintenance/plan.md` and `grep -c "key ring is the service's" docs/spec/spec/05-persistence.md` print 0; `grep -q "tells fields apart in the associated data" docs/spec/spec/05-persistence.md` exits 0; `grep -q "specs/0026-m6-second-followups" docs/spec/adr/0011-data-protection-at-rest.md && grep -q "specs/0026-m6-second-followups" docs/spec/spec/18-build-plan.md` exits 0; `node docs/spec/factory/.github/factory/plan-check.mjs specs/0024-m6-maintenance/plan.md --base HEAD` exits 0; V1 |

## Closing summary

| Issue | Items and tickets | Close after this plan? |
|---|---|---|
| #1392 | 1 → T1; 2 → T2; 3, 4 → T7. Note 5: no action, by the owner's decision | **Yes**, once this plan merges: every item has a ticket or a decision |
| #1368 | Late providers → T3; `YAF5002` → T4; the projection shapes → T5; the T18 wait → T6; `Shred` → T7's hand-off to M10 (Q2 (a), 2026-12-09). The helper: dropped. The items plan 0025 planned are done | **Yes**, once this plan merges: by Q2 (a) the `Shred` refusal is handed to M10 in `18` §2 (T7) |
