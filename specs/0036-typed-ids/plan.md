# 0036 — Typed ids in jobs, and none in contracts (ADR-0048): plan

**Spec** ADR-0048 (`docs/spec/adr/0048-typed-ids-inside-a-service-plain-guids-between-services.md`): decisions 4 to 6, "Follow-up work" 1 to 5 and "Enforcement"; `specs/0000-framework/` (here `docs/spec/`): `02` §3, `04` §9, `07` §1, `15` §4. Source: issue #2011. No `spec.md`: this is work of the initial build (`specs/AGENTS.md` rule 2) · **Status** Draft · **Model** Opus

## Approach

ADR-0048 decided where ids are typed: in every type a service owns, plain `Guid`s only in integration event contracts and in types private to an adapter. The code meets it everywhere except job payloads, because a job with a typed id of another assembly does not build. This plan makes jobs carry typed ids, makes `YAF2009` hold them to it, and adds the architecture rule that keeps typed ids out of contracts. 12 tickets, in the order the ADR fixes: the converter, then the jobs, then the analyzer.

1. **The converter (T1, T2, T5).** `YAF.Core.Ids.TypedIdJsonConverter<TId>` is written over `ITypedId<TSelf>.From` and `Value`, as `TypedIdConverter<TId>` of `YAF.Persistence.EfCore` is (T1). The generator then names it in the `[JsonConverter]` attribute it emits and stops emitting the nested `internal sealed class TypedIdJsonConverter` (T5). T5 proves the point of the ADR: a job with a typed id of YAF.Core, declared in `Infrastructure.Tests` with its `JsonSerializerContext`, builds and goes through `JobPayloadSerializer`. Today that project fails with SYSLIB1220 and SYSLIB1030 (ADR-0048, "Context"). T2 adds the two tests the ADR asks for on process timeouts and queued commands before T5 changes the generator, so that they guard the change: both are written with the reflection-based options of `ProcessRegistry.Json`, which reach any converter.
2. **The jobs (T3, T4, T6).** T3 pins the stored payload of the sample's three jobs with an id while they still carry `Guid`s, as the exact text read from `yaf_jobs.payload`. T6 then gives them typed ids, makes them `public`, removes the conversion from the handlers and the schedulers, removes the grant of `Registrations.Application` to `Registrations.Api.IntegrationTests`, and T3's tests stay green unchanged. T4 gives the six job fixtures of `tests/` typed ids. Each of them has its id in its own assembly (`NoteId`, `CourseId`, and two ids T4 declares in `Infrastructure.Tests`), so T4 builds today, as `SeatTakenV1` in `Infrastructure.Tests/Messaging/Fixtures/EnvelopeEvents.cs` does, and depends on nothing.
3. **The analyzer (T7).** `YAF2009` also reports a `Guid` or `Guid?` parameter named `id` or `*Id` in a type that implements `YAF.Application.Jobs.IJob`, itself or through a base type, whatever the accessibility of the type or the member. The integration event exemption stays. T7 depends on T4, T5 and T6: once it merges, any job of this repository with a `Guid` id fails the build.
4. **The contract rule (T9, T10).** A new rule of `YafArchitectureRuleSet.Violations()`: no field or property of an integration event contract, or of a type nested in one, has a type that implements `ITypedId`, alone, as `Nullable<T>` or as a type argument. It needs no public API. T10 applies it to the sample's two contracts projects, which the rule sets of `SampleArchitectureTests` do not include today.
5. **Docs (T8, T11, T12).** The XML doc examples (T8), the specification (T11) and the skills (T12) show what is built.

Follow-up 6 of the ADR (templates) is out of scope: `templates/` does not exist yet, and the milestone that creates it writes a job with a typed id and a contract with `Guid`s. Decision 7 (public controllers, OpenAPI) is M9's and out of scope too.

**Checked against the code at 7b87d07a.** What the ADR names exists as it says:

- The generator writes the nested `internal sealed class TypedIdJsonConverter` and names it in the attribute (`src/Analyzers/TypedIds/TypedIdSource.cs`, lines 19 and 63). Nothing else in `src/`, `tests/`, `samples/` or `tools/` names that nested type.
- `TypedIdConverter<TId>` (`src/Persistence.EfCore/Conventions/TypedIdConverter.cs`) is the model for the new converter.
- `EnvelopeSerializer.TypedIdConverterFactory` creates the converter named by the id's `[JsonConverter]` with `Activator.CreateInstance`. A closed generic type works there as the nested type does, so the factory stays. `JobPayloadSerializer` uses it.
- `ProcessRegistry` accepts a member whose type implements `ITypedId` whatever its converter (line 158), so process state keeps working.
- `RawGuidIdAnalyzer` (`src/Analyzers/Ids/RawGuidIdAnalyzer.cs`) reports only members visible outside the assembly and leaves out integration event contracts and types nested in one. Its tests are in `tests/Analyzers.Tests/Ids/RawGuidIdTests.cs`.
- The six job fixtures the ADR names, and no others: `StoreNoteLater(Guid NoteId)` (`tests/Fixtures/IntegrationTestApp/Jobs/StoreNoteLater.cs`), `CloseSession(Guid SessionId)`, `CloseHall(Guid HallId)` and `Unnamed(Guid SessionId)` (`tests/Infrastructure.Tests/Jobs/Fixtures/SampleJobs.cs`), `SendReminder(Guid SessionId, string Hall)` (`tests/Infrastructure.Tests/Jobs/JobSchedulerTests.cs`), `CourseReminder(Guid CourseId)` (`tests/Persistence.EfCore.PostgreSql.Tests/Jobs/Fixtures/CourseJobTypes.cs`). Every other `IJob` of `src/` and `tests/` carries no `Guid` id: `ProcessSendJob`, `ProcessTimeoutJob` and `ReEncryptionJob` hold strings or nothing.
- The sample's three jobs: `SendSessionReminder(Guid SessionId)`, `CancelRegistrationsForSession(Guid SessionId)` and `CancelRegistrationOfCancelledSession(Guid RegistrationId)`, all `internal`. The grant to `Registrations.Api.IntegrationTests` serves only `RegistrationsAsyncIdentity.CreateJob`: no other test of that project uses an internal type of `Registrations.Application`.
- The `Guid` examples: `07` §1 line 9, `04` §9 line 291, the XML docs of `IJob`, `JobAttribute` and `ProcessManager<TState>`. The example of `IJobScheduler` passes `domainEvent.SessionId.Value` and is changed too. `QuietHours` already passes a typed id.

**Files read to decide:** the files the tickets touch, and also `src/Core/Ids/ITypedId.cs`, `ITypedId{TSelf}.cs`, `TypedIdAttribute.cs`, `src/Core/PublicAPI.Unshipped.txt`, `src/Core/Core.csproj`, `src/Infrastructure/Jobs/JobPayloadSerializer.cs`, `src/Infrastructure/Messaging/Envelopes/EnvelopeSerializer.cs`, `src/Infrastructure/Processes/ProcessContext.cs`, `ProcessRegistry.cs`, `ProcessSendJob.cs`, `ProcessTimeoutJob.cs`, `src/Testing/YafArchitectureRules.cs`, `YafArchitectureRuleSet.cs`, `src/Testing/Architecture/ShapeRules.cs`, `tests/Testing.Tests/Architecture/FixtureAssemblies.cs`, `tests/Architecture.Tests/SampleArchitectureTests.cs`, `tests/Infrastructure.Tests/Infrastructure.Tests.csproj`, `tests/Infrastructure.Tests/Processes/Fixtures/OrderProcess.cs`, `src/Testing.Integration/JobsOperations.cs`, the sample's jobs, handlers, schedulers and their tests, `docs/articles/jobs.md`, `analyzers.md`, `domain.md`, `testing.md`, `process-managers.md`, the three skills, `docs/spec/factory/.github/factory/policy.json`, `delta.mjs`, `classify.mjs`, and plan 0035.

### Alternatives rejected

| Alternative | Why not |
|---|---|
| The other options of the ADR (A2, A3, B, C, D) | Decided by ADR-0048; this plan carries out option A |
| T1 and T5 in one ticket | The generator is in `src/Analyzers/`, a sensitive path. Apart, the new public type merges in tier medium and the tier-high part is the generator alone |
| Drop `EnvelopeSerializer.TypedIdConverterFactory` with the nested converter | The System.Text.Json generator still does not see an attribute another generator adds in the same assembly (ADR-0048, "Negative"), so ids declared beside a context still need it |
| T2's tests inside T5 | They would only ever run against the new generator. Merged first, they prove the change keeps both payloads |
| T3's test inside T6 | Then nothing would show that the payload was the same before the change. Merged first, CI runs it on the `Guid` jobs |
| The contract rule as a public method of its own, such as `Contracts()` | A new public member, and an app would have to call it. In `Violations()` every `Check()` applies it, as 15 §4 asks of the shipped rules |
| The contract rule in `YAF2009` or a new analyzer | The ADR places it in `YAF.Testing.Architecture`. An analyzer would also have to see the contracts project's references at compile time, which a rule over compiled assemblies does not need |
| Give T4's fixtures typed ids of another assembly | That would make them depend on T5 for no gain: T5's own test covers the case of another assembly |

## Affected packages

| Layer | Package / area | Change |
|---|---|---|
| Core | `YAF.Core` | The public `TypedIdJsonConverter<TId>` (T1); the XML doc of `TypedIdAttribute` names it (T5) |
| Domain | none | none |
| Application | `YAF.Application` | XML doc examples of `IJob`, `JobAttribute`, `IJobScheduler` and `ProcessManager<TState>` (T8) |
| Infrastructure | none | none. `JobPayloadSerializer` and `TypedIdConverterFactory` stay; T2 and T5 add tests in `Infrastructure.Tests` |
| Persistence | none | none. T4 changes a fixture of `Persistence.EfCore.PostgreSql.Tests` |
| Http | none | none |
| Adapters | none | none |
| Testing (`Testing`, `Testing.Integration`) | `YAF.Testing` | The contract rule in `YafArchitectureRuleSet.Violations()` (T9) |
| Analyzers | `YAF.Analyzers` (shipped in `YAF.Core`) | The generator names the public converter (T5); `YAF2009` covers jobs (T7) |
| Sample | `samples/conference` | Payload tests (T3); typed, public jobs, the grant removed, one row of the README's concept map (T6) |
| Templates | none | `templates/` does not exist (follow-up 6 of the ADR) |
| Docs | `docs/articles/`, `docs/spec/` | `domain.md` (T5, T7), `jobs.md` (T6, T7), `analyzers.md` (T7), `testing.md` (T9); `02`, `04`, `07`, `15` and ADR-0048 (T11); three skills (T12) |
| Tests | `Core.Tests`, `Analyzers.Tests`, `Infrastructure.Tests`, `Persistence.EfCore.PostgreSql.Tests`, `Testing.Integration.Tests`, `Testing.Tests`, `Architecture.Tests`, `tests/Fixtures/IntegrationTestApp` | T1, T2, T4, T5, T7, T9, T10 |

## Public API, schema and error-code delta

- **Added** in `YAF.Core` (T1), the one public type of ADR-0048, decision 4. Its `PublicAPI.Unshipped.txt` lines:

      YAF.Core.Ids.TypedIdJsonConverter<TId>
      YAF.Core.Ids.TypedIdJsonConverter<TId>.TypedIdJsonConverter() -> void
      override YAF.Core.Ids.TypedIdJsonConverter<TId>.Read(ref System.Text.Json.Utf8JsonReader reader, System.Type! typeToConvert, System.Text.Json.JsonSerializerOptions! options) -> TId
      override YAF.Core.Ids.TypedIdJsonConverter<TId>.Write(System.Text.Json.Utf8JsonWriter! writer, TId value, System.Text.Json.JsonSerializerOptions! options) -> void

  `public sealed class TypedIdJsonConverter<TId> : JsonConverter<TId> where TId : struct, ITypedId<TId>`. It reads a guid string with `TId.From(reader.GetGuid())` and writes `value.Value` with `WriteStringValue`, exactly as the nested converter does, so no format changes.
- **Changed** none in the public API. The generated part of every typed id names `TypedIdJsonConverter<TId>` in place of its nested `internal` converter (T5); the nested type was never public. The sample's three jobs become `public`; the sample has no public API file. `YAF2009` reports more (T7): its id, title, category and severity stay, so `AnalyzerReleases.Unshipped.md` does not change. The new warnings go into the release notes through T7's pull request.
- **Removed** none.

No schema, error code, contract, configuration key or telemetry name changes. A typed id and a `Guid` are both written as the guid string in format `D`, so a stored job row is read after the change (T3 proves it for the sample).

Breaking: no. Nothing is released before `1.0.0`; the new warnings of `YAF2009` were accepted by the owner on 2026-12-20 (ADR-0048, decision 6).
New dependency: no.

```factory:delta
{ "publicApi": ["YAF.Core.Ids.TypedIdJsonConverter<TId>*", "override YAF.Core.Ids.TypedIdJsonConverter<TId>*"], "schema": [], "errorCodes": [], "contracts": [], "configuration": [], "telemetry": [], "dependencies": [], "editorconfig": [] }
```

## Schema and migration plan

None. Stored job payloads, process state, timeouts and queued commands keep their format.

## Test strategy

| What must be true | Source | Ticket | Level | Test project |
|---|---|---|---|---|
| The converter writes and reads a typed id as its guid string, also nullable and in a collection, and refuses a token that is no guid | ADR-0048 decision 4 | T1 | unit | `Core.Tests` |
| A process timeout message and a command queued by `IProcessContext.Send` with a typed id are written and read back | ADR-0048 follow-up 1 | T2 | unit | `Infrastructure.Tests` |
| The sample's job payloads are the same text before and after the change | ADR-0048 follow-up 2 | T3, T6 | integration (PostgreSQL) | `Catalog.Api.IntegrationTests`, `Registrations.Api.IntegrationTests` |
| The test fixtures' jobs carry typed ids and behave as before | ADR-0048 follow-up 4 | T4 | unit, integration | `Infrastructure.Tests`, `Persistence.EfCore.PostgreSql.Tests`, `Testing.Integration.Tests` |
| The generated id names the public converter and emits no nested one; a job with a typed id of another assembly builds and goes through `JobPayloadSerializer` | ADR-0048 decision 4, follow-up 1 | T5 | unit (generator), unit | `Analyzers.Tests`, `Infrastructure.Tests` |
| The sample's jobs are public, typed and handled without conversion; the integration tests build without the grant | ADR-0048 decision 5, follow-up 2 | T6 | unit, integration | the sample's tests |
| `YAF2009` reports a `Guid` id in a job of any accessibility, once; not a typed id, not an internal type that is no job | ADR-0048 decision 6, follow-up 4 | T7 | unit (analyzer) | `Analyzers.Tests` |
| No integration event contract carries a typed id | ADR-0048 "Enforcement"; owner's decision of 2026-12-21 | T9, T10 | architecture | `Testing.Tests`, `Architecture.Tests` |
| XML docs, specification and skills show what is built | ADR-0048 follow-ups 3 and 5 | T8, T11, T12 | documentation check | each ticket's verify |

T2, T3 and T10 change tests only and pass on the code of their base. Each is shown failing by a local break, reverted before the commit and named in the pull request.

## Risks and rollback

| Risk | Likelihood | Mitigation | Rollback |
|---|---|---|---|
| T5: the closed generic converter is not created where the nested one was (the factory, the reflection resolver of process state) | Low | The ADR's scratch build ran the generic converter end to end. T2's tests and the existing envelope, job and process tests run on T5 | Revert T5; T1 stays as an unused public type |
| T5: YAF.Core's own generated ids name a type of YAF.Core that the generator would emit before T1 | None once ordered | T5 depends on T1 | — |
| T6: removing the grant breaks a use of an internal type the search missed | Low | The build of `Registrations.Api.IntegrationTests` fails at once; then the ticket stops and reports | Revert T6 |
| T7: a job with a `Guid` id is left somewhere and the build fails | Low | T4 and T6 change all nine found; T7 runs the full build | Revert T7 |
| T9: the rule's fixtures add violations to tests of `Testing.Tests` that list every violation of their assembly | Low | The fixtures are C# types in `Testing.Tests` itself (`ContractFixtures.cs`), since `FixtureAssemblies` writes classes without members and cannot hold a typed id member. The tests that read all violations of that assembly (`YafArchitectureShapeTests`, `AuthorizationRulesTests`) assert with `Contain` and `NotContain`; the ones asserting `Equal` or `BeEmpty` read other assemblies. If one of them fails, the ticket stops and reports rather than widening its touches | Revert T9 |
| T9: ArchUnitNET does not report a struct's interfaces the way the rule reads them | Low | T9's failing test uses a real typed id, alone, nullable and in a list; if it cannot be made to pass, the ticket stops and reports | Close T9 and T10 |
| The ADR's status is still "Proposed" on `main` | Certain | The owner accepted it on 2026-12-21 (decision log); T11 sets the status to Accepted | — |

## Verification commands

Git Bash, repository root, on the ticket's branch; `BASE` is `origin/main`.

V1, every ticket: `git diff --name-only $BASE...HEAD` lists only the ticket's touches; `node docs/spec/factory/.github/factory/size.mjs $BASE HEAD` stays within 400 and near the estimate; `node .github/scripts/sync-references.mjs --check` and `node .github/scripts/validate-instructions.mjs` exit 0.

V2, every ticket that changes code, tests or XML docs of the solution, with Docker running, expected 0 errors, no warning, all tests passing:

    dotnet restore YAF.slnx && dotnet build YAF.slnx -c Release --no-restore && dotnet test --solution YAF.slnx -c Release --no-build --max-parallel-test-modules 1

V3, every ticket that changes an article (T5, T6, T7, T9): the DocFX site does not exist yet, so every included file and region is checked:

    for a in docs/articles/*.md; do
      grep -o '\[!code-[a-z]*\[\]([^)]*)' "$a" | sed 's/.*(\(.*\))/\1/' | while IFS='#' read -r file region; do
        test -f "docs/articles/$file" || { echo "$a: no file $file"; exit 1; }
        test -z "$region" || grep -q "#region $region" "docs/articles/$file" || { echo "$a: no region $region in $file"; exit 1; }
      done || exit 1
    done

V4, the generated references: `dotnet run --project tools/Compliance -c Release -- check` exits 0.

The whole plan, on `main` after the last ticket: `node docs/spec/factory/.github/factory/exit-check.mjs specs/0036-typed-ids/plan.md --post`.

```factory:exit
{
  "criteria": [
    {"text":"The full solution passes, one test project at a time","checks":["X2"]},
    {"text":"The public converter is tested and generated ids name it (T1, T5)","checks":["E1","E2"]},
    {"text":"A job with a typed id of another assembly, a process timeout and a queued command with typed ids are written and read (T2, T5)","checks":["E3"]},
    {"text":"No job of this repository, outside the analyzer tests' source snippets, carries a raw Guid id, and YAF2009 reports one (T4, T6, T7, T8)","checks":["F1","E2"]},
    {"text":"The sample's jobs are typed, their payloads unchanged, and the integration tests need no grant of Registrations.Application (T3, T6)","checks":["F2","E4","E5"]},
    {"text":"No integration event contract carries a typed id, the sample's included (T9, T10)","checks":["E6"]},
    {"text":"Generated references are in sync","checks":["G1","S1"]},
    {"text":"This plan still passes the plan gate's checks","checks":["PC"]}
  ],
  "checks": [
    {"id":"X2","title":"restore, build and all tests, with Docker","run":"dotnet restore YAF.slnx && dotnet build YAF.slnx -c Release --no-restore && dotnet test --solution YAF.slnx -c Release --no-build --max-parallel-test-modules 1","expect":0},
    {"id":"E1","title":"Core.Tests","run":"dotnet test --project tests/Core.Tests -c Release --no-build","expect":0},
    {"id":"E2","title":"Analyzers.Tests","run":"dotnet test --project tests/Analyzers.Tests -c Release --no-build","expect":0},
    {"id":"E3","title":"Infrastructure.Tests","run":"dotnet test --project tests/Infrastructure.Tests -c Release --no-build","expect":0},
    {"id":"F1","title":"no positional job record with a raw Guid id","run":"grep -rEn --include=*.cs --exclude-dir=Analyzers.Tests 'record [A-Za-z]+\\([^)]*Guid\\?? +[A-Za-z]*Id\\b[^)]*\\) *: *IJob' src tests samples","expect":1},
    {"id":"F2","title":"the grant to Registrations.Api.IntegrationTests is gone","run":"grep -c 'InternalsVisibleTo Include=\"Registrations.Api.IntegrationTests\"' samples/conference/src/Services/Registrations/Application/Registrations.Application.csproj","expect":1},
    {"id":"E4","title":"Catalog's tests on PostgreSQL","run":"dotnet test --project samples/conference/tests/Catalog/Api.IntegrationTests -c Release --no-build","expect":0},
    {"id":"E5","title":"Registrations' tests on PostgreSQL","run":"dotnet test --project samples/conference/tests/Registrations/Api.IntegrationTests -c Release --no-build","expect":0},
    {"id":"E6","title":"Testing.Tests and Architecture.Tests","run":"dotnet test --project tests/Testing.Tests -c Release --no-build && dotnet test --project tests/Architecture.Tests -c Release --no-build","expect":0},
    {"id":"G1","title":"generated references","run":"dotnet run --project tools/Compliance -c Release -- check","expect":0},
    {"id":"S1","title":"references of the bundle and instructions","run":"node .github/scripts/sync-references.mjs --check && node .github/scripts/validate-instructions.mjs","expect":0},
    {"id":"PC","title":"plan-check of this plan","run":"node docs/spec/factory/.github/factory/plan-check.mjs specs/0036-typed-ids/plan.md --base HEAD","expect":0}
  ]
}
```

## Owner's questions

None is open.

| # | Question | Options | Answer | Changes |
|---|---|---|---|---|
| Q1 | **A type that is both a job and an integration event contract.** Decision 6 reports a `Guid` id in any job and keeps the contract exemption. The two meet only in a type that implements both, which no code of this repository has | (a) The contract exemption wins, as the analyzer checks it today before anything else; no test. (b) The job rule wins: reported. One more test in T7 | (b), owner, 2026-12-21: "i would prefer separate types here under specific namespaces. one type, one responsibility, even if another type is the same in terms of data" | T7 |

## Research

None. No third-party behaviour is assumed beyond what ADR-0048 records from its scratch build with .NET SDK 11.0.101 (System.Text.Json source generation and a public generic converter named by the type's attribute), and the ArchUnitNET members the existing rules use (`ImplementedInterfaces`, `MembersIncludingInherited`, `ITypeInstance<IType>.GenericArguments`, in `src/Testing/Architecture/ShapeRules.cs`).

## Decision log

| Date | Decision | Reason | By |
|---|---|---|---|
| 2026-12-21 | Plan 0036 carries out the follow-up work of ADR-0048 (issue #2011); the planner runs on Opus | The ADR leaves the tickets and tiers to a plan | Owner, 2026-12-21 |
| 2026-12-21 | The architecture rule that no member of an integration event contract, or of a type nested in one, implements `ITypedId` is part of this plan (T9, T10) | ADR-0048 proposed it under "Enforcement" without deciding it | Owner, 2026-12-21 |
| 2026-12-21 | Templates (follow-up 6) and decision 7 (public controllers, OpenAPI) are out of scope | `templates/` does not exist; decision 7 is M9's | Planner, from the ADR |
| 2026-12-21 | The converter (T1) and the generator (T5) are separate tickets | The generator is in a sensitive path; the public type can merge in tier medium | Planner |
| 2026-12-21 | `TypedIdJsonConverter<TId>` reads and writes exactly as the nested converter: no property-name (dictionary key) support, no handling of a JSON `null` of its own | The ADR changes no format; anything more is new behaviour no requirement asks for | Planner |
| 2026-12-21 | T7's job scope is the type that implements `IJob`, itself or through a base type; a type nested in a job keeps the old rule | Decision 6 names "a type that implements `IJob`"; the "nested" wording of the ADR belongs to the contract exemption | Planner |
| 2026-12-21 | The contract rule reads every field and property, inherited ones included, and finds a typed id alone, as `Nullable<T>` and as a type argument at any depth | "That a contract carries no typed id" (ADR-0048, "Enforcement"); `SeatId?` and `IReadOnlyList<SeatId>` carry one as much as `SeatId` does. `ShapeRules.DomainEvents` reads aggregate types the same way | Planner |
| 2026-12-21 | T11 adds a dated note to ADR-0048's "Enforcement" that the rule is decided and built | The rule was "proposed, not decided here" | Planner |
| 2026-12-21 | ADR-0048 is accepted: T11 sets its status line to Accepted, citing this decision. This plan's pull request does not edit the ADR | The owner: "you can mark it accepted at your convenience" | Owner, 2026-12-21 |
| 2026-12-21 | Q1, option (b): no type is both a job and an integration event contract; they are separate types in namespaces of their own, even when they carry the same data. So the contract exemption of `YAF2009` does not cover a type that implements `IJob`: such a type with a `Guid` id is reported (T7). No rule that forbids a type being both is planned | The owner: "i would prefer separate types here under specific namespaces. one type, one responsibility, even if another type is the same in terms of data" | Owner, 2026-12-21 |
| 2026-12-21 | T7, T10, T11 and T12 are tier high by their paths; T5 too. No tier is raised above its floor | Sensitive paths: `src/Analyzers/`, `tests/Architecture.Tests/`, `docs/spec/` | Planner |

## Deviations from the specification

None. The examples of `07` §1 and `04` §9 and the rule list of `15` §4 change through dated notes that record ADR-0048 and the owner's decision of 2026-12-21 (T11).

## Tickets

T5, T7, T10, T11 and T12 are tier high and wait for the owner's approving review. T1 is tier medium (the declared public type), T9 tier medium (type `feat`). The others are tier low. T1, T2, T3, T4 and T9 depend on nothing and share no file, so they can run in parallel. Chains: T1, T2 → T5 → T6 → T7 (the order of the ADR; T5 and T7 both change `docs/articles/domain.md`, T6 and T7 `docs/articles/jobs.md`); T3 → T6; T4 → T7; T9 → T10; T5 → T8; T5, T7, T9 → T11; T6, T7 → T12.

| Key | Title | Type | Area | Requirements | Depends on | Touches | Tier | Size | Failing test first | Verify |
|---|---|---|---|---|---|---|---|---|---|---|
| T1 | feat(core): add a public JSON converter for typed ids | feat | core | ADR-0048 decision 4, follow-up 1 | — | `src/Core/Ids/TypedIdJsonConverter.cs`, `src/Core/PublicAPI.Unshipped.txt`, `tests/Core.Tests/Ids/TypedIdJsonConverterTests.cs` | medium | 110 | `TypedIdJsonConverterTests.Write_TypedId_WritesTheGuidInFormatD`, with `TenantId` in options that name `TypedIdJsonConverter<TenantId>`; fails: the type does not exist. Also: a read gives back the id; `TenantId?` writes `null` and reads it back; a `List<TenantId>` round trips; a string that is no guid and a number throw `JsonException` or `FormatException` as `Utf8JsonReader.GetGuid` does, with no value in the message. `public sealed class TypedIdJsonConverter<TId> : JsonConverter<TId> where TId : struct, ITypedId<TId>`, `Read` → `TId.From(reader.GetGuid())`, `Write` → `writer.WriteStringValue(value.Value)`. XML docs with an example of an id's attribute naming it (skill `yaf-public-api-change`). Its four lines in `PublicAPI.Unshipped.txt`, as the delta lists them. The generator does not change here | `dotnet test --project tests/Core.Tests -c Release` passes; V2; V1 |
| T2 | test(infrastructure): write and read typed ids in process timeouts and queued commands | test | infrastructure | ADR-0048 follow-up 1; `04` §9 | — | `tests/Infrastructure.Tests/Processes/ProcessTypedIdTests.cs`, `tests/Infrastructure.Tests/Processes/Fixtures/TypedIdProcess.cs` | low | 90 | `ProcessTypedIdTests.Timeout_WithATypedId_IsWrittenAndReadBack`: a process manager requests a timeout whose message carries a `UserId` of YAF.Core and an id declared in this assembly; the stored `ProcessTimeoutJob` payload holds both guid strings, and the handled timeout has the same ids. `ProcessTypedIdTests.Send_CommandWithATypedId_IsWrittenAndReadBack`: the same for a command queued with `IProcessContext.Send`, read back from its `ProcessSendJob`. Both pass on today's generator. Shown failing by a local break: the converter's `Write` of the generated id writes something else. Through the existing test doubles of `ProcessContextTests` and `ProcessSendTests`, which stay unchanged | `dotnet test --project tests/Infrastructure.Tests -c Release --filter-query "/*/*/ProcessTypedIdTests/*"` passes; `git diff --exit-code $BASE...HEAD -- src` exits 0; V2; V1 |
| T3 | test(sample): pin the stored payloads of the sample's jobs | test | sample | ADR-0048 follow-up 2 | — | `samples/conference/tests/Catalog/Api.IntegrationTests/Jobs/SessionReminderTests.cs`, `samples/conference/tests/Registrations/Api.IntegrationTests/Registrations/SessionCancellationTests.cs` | low | 90 | `SessionReminderTests.Reminder_IsStoredAsTheSessionsGuidStringAsync`: a session published over HTTP; the text of `payload` of its `catalog.send-session-reminder` row, read with SQL in the test's tenant, equals the literal JSON with key `sessionId` and the session's id in format `D`, as PostgreSQL returns `jsonb`. `SessionCancellationTests.Jobs_AreStoredAsTheIdsGuidStringsAsync`: the same for the fan-out (`sessionId`) and for one per-registration job (`registrationId`). They pass on the `Guid` jobs. Shown failing by a local break: a job renamed to another key. The literals are not changed by T6 | `dotnet test --project samples/conference/tests/Catalog/Api.IntegrationTests -c Release` and `dotnet test --project samples/conference/tests/Registrations/Api.IntegrationTests -c Release` (Docker) pass; `git diff --exit-code $BASE...HEAD -- samples/conference/src` exits 0; V2; V1 |
| T4 | test: give the job fixtures of the tests typed ids | test | tests | ADR-0048 follow-up 4 | — | `tests/Fixtures/IntegrationTestApp/Jobs/`, `tests/Testing.Integration.Tests/FactoryJobsTests.cs`, `tests/Testing.Integration.Tests/Jobs/`, `tests/Infrastructure.Tests/Jobs/Fixtures/SampleJobs.cs`, `tests/Infrastructure.Tests/Jobs/Fixtures/JobIds.cs`, `tests/Infrastructure.Tests/Jobs/JobRegistryTests.cs`, `tests/Infrastructure.Tests/Jobs/JobsBuilderTests.cs`, `tests/Infrastructure.Tests/Jobs/JobSchedulerTests.cs`, `tests/Infrastructure.Tests/Jobs/JobPayloadProtectionTests.cs`, `tests/Persistence.EfCore.PostgreSql.Tests/Jobs/`, `tests/Persistence.EfCore.PostgreSql.Tests/UnitOfWork/WriteOutsideUnitOfWorkTests.cs` | low | 135 | Check first: the `F1` grep of the exit block, run over `tests` only (it leaves out `tests/Analyzers.Tests`, whose analyzer tests write job records as source text on purpose), prints the six fixtures. `StoreNoteLater(NoteId NoteId)`, `CloseSession(SessionId SessionId)`, `CloseHall(HallId HallId)`, `Unnamed(SessionId SessionId)`, `SendReminder(SessionId SessionId, string Hall)` and `CourseReminder(CourseId CourseId)`, with `SessionId` and `HallId` declared in `Infrastructure.Tests/Jobs/Fixtures/JobIds.cs`; every use changes with them. Each id is declared in the assembly of its job's context. Tests that compare a stored payload keep their literals: the format does not change. No assertion is loosened | The `F1` grep over `tests` only prints nothing; `dotnet test --project tests/Infrastructure.Tests -c Release`, and with Docker `tests/Persistence.EfCore.PostgreSql.Tests` and `tests/Testing.Integration.Tests`, pass; `git diff --exit-code $BASE...HEAD -- src samples` exits 0; V2; V1 |
| T5 | feat(core): name the public converter in every generated typed id | feat | analyzers | ADR-0048 decision 4, follow-up 1 | T1, T2 | `src/Analyzers/TypedIds/TypedIdSource.cs`, `src/Core/Ids/TypedIdAttribute.cs`, `tests/Analyzers.Tests/TypedIds/TypedIdGeneratorTests.cs`, `tests/Infrastructure.Tests/Jobs/JobPayloadTypedIdTests.cs`, `docs/articles/domain.md` | high | 140 | `JobPayloadTypedIdTests.Job_WithATypedIdOfYafCore_IsWrittenAndReadBack`: a `public` and an `internal` job of this assembly, each with a `UserId` and a `TenantId?` of YAF.Core and a `[JsonSerializable]` entry in a context here, go through `JobPayloadSerializer.Write` and `Read`; the payload holds the guid strings and the read job equals the written one; fails: the project does not build (SYSLIB1220, SYSLIB1030). Also `TypedIdGeneratorTests.TypedId_Generated_NamesTheConverterOfYafCore`: the generated id's `[JsonConverter]` names `TypedIdJsonConverter<SessionId>` and the id has no nested type of that name; fails: it names the nested one. The generator emits `[JsonConverter(typeof(global::YAF.Core.Ids.TypedIdJsonConverter<{{name}}>))]` and no nested JSON converter. The existing generator tests and T2's tests pass unchanged. The XML doc of `TypedIdAttribute` and `domain.md`, line 19, name the converter | `dotnet test --project tests/Analyzers.Tests -c Release` and `dotnet test --project tests/Infrastructure.Tests -c Release` pass; `grep -c "class TypedIdJsonConverter" src/Analyzers/TypedIds/TypedIdSource.cs` prints 0; V3; V2; V1 |
| T6 | refactor(sample): give the sample's jobs typed ids | refactor | sample | ADR-0048 decision 5, follow-up 2 | T3, T5 | `samples/conference/src/Services/Catalog/Application/Sessions/SendSessionReminder/`, `samples/conference/src/Services/Catalog/Application/Sessions/PublishSession/PublishSessionHandler.cs`, `samples/conference/src/Services/Registrations/Application/Registrations/CancelForSession/`, `samples/conference/src/Services/Registrations/Application/Sessions/IntegrationEvents/CancelRegistrationsOnSessionCancelled.cs`, `samples/conference/src/Services/Registrations/Application/Registrations.Application.csproj`, `samples/conference/tests/Registrations/Api.IntegrationTests/Security/RegistrationsAsyncIdentity.cs`, `samples/conference/tests/Catalog/Application.Tests/Sessions/PublishSession/PublishSessionHandlerTests.cs`, `samples/conference/tests/Catalog/Application.Tests/Sessions/SendSessionReminder/SendSessionReminderHandlerTests.cs`, `samples/conference/tests/Registrations/Application.Tests/Registrations/CancelForSession/CancelForSessionTests.cs`, `samples/conference/README.md`, `docs/articles/jobs.md` | low | 120 | `RegistrationsAsyncIdentity.CreateJob` returns `new CancelRegistrationsForSession(SessionId.New())`, and the unit tests build the jobs with typed ids; fails: no constructor takes a typed id. Then `public sealed record SendSessionReminder(SessionId SessionId) : IJob`, `CancelRegistrationsForSession(SessionId SessionId)` and `CancelRegistrationOfCancelledSession(RegistrationId RegistrationId)`, each `public`, with their XML `<param>` docs saying the id is typed. The handlers lose `From(…)`, the schedulers `.Value`. The grant to `Registrations.Api.IntegrationTests` goes and the project file's comment names only the unit tests. T3's tests pass with their literals unchanged. The README's concept map gets the row "Job with a typed id in its payload" (`SendSessionReminder.cs`, `SessionReminderTests.cs`). `jobs.md`, line 31, says that the sample's jobs are public and carry typed ids, written through `TypedIdJsonConverter<TId>`, in place of the open question. `CloseFinishedSessionsOfTenant` does not change | The four sample test projects pass (`Catalog` and `Registrations` `Application.Tests`, and with Docker their `Api.IntegrationTests`); `git diff --exit-code $BASE...HEAD -- samples/conference/tests/Catalog/Api.IntegrationTests samples/conference/tests/Registrations/Api.IntegrationTests/Registrations` exits 0; the `F2` check of the exit block prints 0; V3; V2; V1 |
| T7 | feat(analyzers): report a raw Guid id in a job of any accessibility | feat | analyzers | ADR-0048 decision 6, follow-up 4; `02` §3; Q1 | T4, T5, T6 | `src/Analyzers/Ids/RawGuidIdAnalyzer.cs`, `tests/Analyzers.Tests/Ids/RawGuidIdTests.cs`, `docs/articles/analyzers.md`, `docs/articles/jobs.md`, `docs/articles/domain.md` | high | 130 | `RawGuidIdTests.InternalJobWithGuidId_ReportsYAF2009`; fails: nothing reported. Also: a `public` positional job is reported once, not twice; a job through a base record is reported; a `Guid?` named `id` in a job with a private constructor is reported; a job with a typed id, an `internal` type that is no job and a type nested in a job keep their old outcome; the contract tests stay; `JobThatIsAlsoAContractWithGuidId_ReportsYAF2009`: a record that implements both `IJob` and `IIntegrationEvent` is reported (Q1, option (b)). The analyzer looks up `YAF.Application.Jobs.IJob` and, when it exists in the compilation, reports a parameter of a member of a type that implements it whatever the accessibility. The contract exemption does not apply to a type that implements `IJob` (Q1: a job and a contract are separate types). Descriptor's description, the class's XML doc, `analyzers.md` (`YAF2009`: what it reports, an example job), `jobs.md` (a job's ids are typed and `YAF2009` reports a `Guid` id), `domain.md`, line 21. The pull request body says, for the release notes, that apps with a job with a `Guid` id get new warnings | `dotnet test --project tests/Analyzers.Tests -c Release` passes; `git diff --exit-code $BASE...HEAD -- src/Analyzers/AnalyzerReleases.Unshipped.md` exits 0; V3; V2; V1 |
| T8 | docs(application): show typed ids in the examples of jobs and process managers | docs | application | ADR-0048 follow-up 3 | T5 | `src/Application/Jobs/IJob.cs`, `src/Application/Jobs/JobAttribute.cs`, `src/Application/Jobs/IJobScheduler.cs`, `src/Application/Processes/ProcessManager{TState}.cs` | low | 15 | Check first, on today's tree: `grep -c "Guid SessionId" src/Application/Jobs/IJob.cs src/Application/Jobs/JobAttribute.cs` prints 1 for each; `grep -c "SendSessionReminder(domainEvent.SessionId.Value)" src/Application/Jobs/IJobScheduler.cs` prints 1; `grep -cE 'Guid RegistrationId\|Data\.RegistrationId = e\.RegistrationId\.Value\|ReservationTimedOut\(e\.RegistrationId\.Value\)' "src/Application/Processes/ProcessManager{TState}.cs"` prints 3; `grep -c "ReserveSeatRequestedV1(e.SessionId.Value, e.RegistrationId.Value)" "src/Application/Processes/ProcessManager{TState}.cs"` prints 1. The job examples become `SendSessionReminder(SessionId SessionId)` and `Schedule(new SendSessionReminder(domainEvent.SessionId), …)`. In the example of `ProcessManager<TState>` what the service owns becomes typed: the state, `public RegistrationId RegistrationId { get; set; }` (line 19); its assignment, `Data.RegistrationId = e.RegistrationId` (line 27); and the timeout message, a process-internal type, `new ReservationTimedOut(e.RegistrationId)` (line 29). The contract `ReserveSeatRequestedV1` on line 28 keeps `e.SessionId.Value` and `e.RegistrationId.Value`: a contract carries plain `Guid`s (ADR-0048, decision 2) | The first three `grep`s print 0 for each file; the fourth still prints 1; V4; V2; V1 |
| T9 | feat(testing): keep typed ids out of integration event contracts | feat | testing | ADR-0048 "Enforcement"; `15` §4; owner's decision of 2026-12-21 | — | `src/Testing/Architecture/ContractRules.cs`, `src/Testing/YafArchitectureRuleSet.cs`, `tests/Testing.Tests/Architecture/ContractRulesTests.cs`, `tests/Testing.Tests/Architecture/ContractFixtures.cs`, `docs/articles/testing.md` | medium | 160 | `ContractRulesTests.ContractWithATypedId_IsAViolation`: a record that implements `IIntegrationEvent` with a member of a typed id; `Violations()` names the contract and the member; fails: no violation. Also violations for a `Nullable` typed id, a list of them, an inherited member and a member of a type nested in a contract; none for a contract with `Guid`s or for a command with a typed id. The line reads `{contract}.{member} carries a typed id: an integration event contract carries plain ids (ADR-0048).` The rule joins `Violations()` and the summary of `YafArchitectureRuleSet` names it. The fixtures are C# types of `Testing.Tests` in `ContractFixtures.cs`, not `FixtureAssemblies` (risks); no other test file changes. `testing.md` lists the rule. No public API changes | `dotnet test --project tests/Testing.Tests -c Release` passes; `git diff --exit-code $BASE...HEAD -- src/Testing/PublicAPI.Unshipped.txt` exits 0; V3; V2; V1 |
| T10 | test(architecture): hold the sample's contracts to the contract rule | test | architecture | ADR-0048 "Enforcement"; `15` §4 | T9 | `tests/Architecture.Tests/SampleArchitectureTests.cs` | high | 20 | `Contracts_KeepTheYafRules`, a theory over `Conference.Contracts.Catalog` and `Conference.Contracts.Registrations`, runs `YafArchitectureRules.For(…).Check()` on each. `Check()` applies every shipped rule, not only the new one; the other rules are expected to pass on the two contracts projects, which hold only records, a context and no layer suffix. If any other rule fails on them, the ticket stops with `needs-human` and reports the violations. Shown failing by a local break: a typed id declared in the contracts project and used by one contract | `dotnet test --project tests/Architecture.Tests -c Release` passes with two more cases; V2; V1 |
| T11 | docs(specs): record where ids are typed, after ADR-0048 | docs | specs | ADR-0048 follow-ups 3 and 4, "Enforcement"; owner's decision of 2026-12-21 | T5, T7, T9 | `docs/spec/spec/02-domain.md`, `docs/spec/spec/04-application.md`, `docs/spec/spec/07-jobs-and-scheduling.md`, `docs/spec/spec/15-testing.md`, `docs/spec/adr/0048-typed-ids-inside-a-service-plain-guids-between-services.md` | high | 30 | Check first: `grep -c "0036-typed-ids"` over the five files prints 0 for each. Notes in the form of the amendments beside them, naming ADR-0048 and this plan. `07` §1: the example job carries `SessionId`. `04` §9: the state's `RegistrationId` is the typed id. `02` §3: the generated id names `TypedIdJsonConverter<TId>` of YAF.Core, and `YAF2009` also reports a `Guid` id in any job, whatever its accessibility. `15` §4: rule 11, no integration event contract, nor a type nested in one, carries a typed id. ADR-0048, "Enforcement": the proposed rule is decided (2026-12-21) and built; its status line becomes Accepted, citing the owner's decision of 2026-12-21 (decision log) | The same `grep` prints at least 1 for each; `grep -c "Status\*\* Accepted" docs/spec/adr/0048-typed-ids-inside-a-service-plain-guids-between-services.md` prints 1; V1 |
| T12 | docs(agents): teach the skills where ids are typed | docs | agents | ADR-0048 follow-up 5 | T6, T7 | `docs/spec/agents/skills/yaf-jobs-and-processes/SKILL.md`, `docs/spec/agents/skills/yaf-domain-modeling/SKILL.md`, `docs/spec/agents/skills/yaf-domain-modeling/references/examples.md`, `docs/spec/agents/skills/yaf-http-endpoints/SKILL.md` | high | 60 | Check first: `grep -ci "Guid RegistrationId" docs/spec/agents/skills/yaf-jobs-and-processes/SKILL.md docs/spec/agents/skills/yaf-domain-modeling/references/examples.md` prints at least 1 for each. `yaf-jobs-and-processes` rule 1 and its example: jobs carry typed ids and may be public. `yaf-domain-modeling` rule 1: the rule of ADR-0048 and its exception, with a pointer to it, and `YAF2009`'s job scope; `examples.md` gives `Seat`, `Seat.IMemento`, `ReserveSeat`, `SeatReserved` and the tests the domain's own `RegistrationId`, and line 224 no longer calls it a `Guid`. `yaf-http-endpoints`: one line on an API's own DTOs, in the words of `02` §3. Then `node .github/scripts/sync-references.mjs` | The same `grep` prints 0 for each; `node .github/scripts/sync-references.mjs --check` exits 0; V1 |

## Closing summary

#2011 can close when T12 has merged: ADR-0048 decided the rule, and its follow-ups 1 to 5 and the rule of "Enforcement" each have a ticket here. Follow-up 6 waits for the milestone that creates `templates/`; decision 7 for M9.
