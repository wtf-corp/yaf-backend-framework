# ADR-0048 — Typed ids inside a service, plain guids in what services share

> **Status** Accepted, by the owner's decision of 2026-12-21 (`specs/0036-typed-ids/plan.md`, decision log)
> **Date** 2026-12
> **Deciders** maintainers
> **Supersedes** nothing. It sets the scope of "Typed ids" of ADR-0007, whose decision stands

## Context

ADR-0007 decided that ids are typed ids and that analyzer `YAF2009` reports a raw `Guid` named `*Id`. It did not say where the rule ends. Milestone M8 met the question four times (issue #2011):

- **Integration event contracts.** On 2026-12-18 the owner decided that contracts carry raw `Guid` ids: "typed ids are a domain concept […] incoming data via api or outgoing data uses unwrapped ids, but as soon as a dto transfers adapter/application boundary it shold be transformed to a domain data model" (`specs/0033-m8-sample-flow/plan.md`, decision log). `YAF2009` no longer reports a type that implements `IIntegrationEvent`. Commands, queries and responses keep typed ids (the same log, Q5).
- **Process manager state** holds typed ids (`RegistrationProcess`).
- **Job payloads.** The sample's three jobs with an id are `internal` records with a `Guid`. A job with a typed id does not build, and a public job with a `Guid` is reported by `YAF2009`. The example of `spec/07-jobs-and-scheduling.md` §1, `public sealed record SendSessionReminder(Guid SessionId) : IJob`, is such a job.
- **Tests.** Because its jobs are `internal`, `Registrations.Application` grants `InternalsVisibleTo` to `Registrations.Api.IntegrationTests`, so that the async identity suite can build a job.

Why a job with a typed id does not build: a payload is written from a source-generated `JsonSerializerContext` in the job's assembly (`JobPayloadSerializer`), and the typed-id generator emits the id's JSON converter as an `internal` nested class. Checked on 2026-12-20 with .NET SDK 11.0.101, in a scratch solution with an id in one project and a job with its context in another:

| The id's converter | Build of the job's project | Run |
|---|---|---|
| `internal`, nested in the id (today) | SYSLIB1220 and SYSLIB1030, errors under `TreatWarningsAsErrors`; the same for an `internal` job, a converter named on the context, a converter on the member, or a converter factory in the options | `NotSupportedException`: no metadata for the id |
| `public`, nested in the id | clean | `{"sessionId":"<guid>"}`, round trip |
| one `public` generic converter, `TypedIdJsonConverter<TId>`, named by the id's attribute | clean | the same |
| `internal`, with `InternalsVisibleTo` from the id's project to the job's | clean | the same |

So the cause is the converter's accessibility and nothing else. YAF.Core's own ids (`TenantId`, `UserId`, `JobId` and three more) have the same limit in any app's job.

## Drivers

1. One rule a service author applies without asking.
2. The guarantee of ADR-0007 holds wherever both ends are the same service: an id of one aggregate cannot be passed for another's.
3. The owner's decision on contracts stands: nothing shared between services carries a domain type.
4. No wire or stored format changes.
5. No guard is passed by lowering a type's visibility.

## Options considered

| Option | For | Against |
|---|---|---|
| **A — typed in every type one service owns, plain only in what services share; one public generic JSON converter in YAF.Core makes typed ids usable in jobs** (chosen) | One rule with one exception, and the exception is the owner's decision. Scheduler and handler of a job are the same service, so the compiler checks the id between them. Jobs may be public, as the spec shows them | One new public type in YAF.Core. The sample's three jobs, `07` §1's example and two skills change |
| A2 — as A, with the nested converter made `public` | No new type in YAF.Core | A public nested type on every id of every app, and on YAF.Core's six ids |
| A3 — as A, with `InternalsVisibleTo` from Domain to Application | No public API | A grant per service, written by hand; no answer for YAF.Core's ids, whose grants never name an app (ADR-0041) |
| B — plain at every serialised boundary: commands, queries, responses, process state and jobs carry `Guid`s | "Serialised means plain" is easy to say | Reverses the owner's answer of 2026-12-18 (Q5: commands, queries and responses keep typed ids). Every handler converts. `YAF2009` would have to exempt most public application types and would guard little |
| C — plain in contracts and in job payloads; `YAF2009` exempts `IJob` as it exempts `IIntegrationEvent` | The smallest change: one exemption, no public API, `07` §1's example is right as written | A second exception to remember. A job decouples nothing: both ends are one service. `Schedule(new SendSessionReminder(registration.Id.Value))` compiles, which is the mistake typed ids exist to stop |
| D — leave it: `internal` jobs with `Guid`s | No work | A type's visibility decides whether a guard applies. A grant of internals per test suite. `07` §1's example fails the analyzer |

C is the real alternative to A. A is chosen because a job payload is the application's own data: it never leaves the service, so the owner's reason for plain ids ("incoming … or outgoing data") does not reach it. The owner confirmed A over C on 2026-12-20, with the public converter of decision 4 and the analyzer change of decision 6.

## Decision

1. **The rule.** An id that a service declares is a typed id in every type the service owns and compiles against its own domain. It is a plain `Guid` only in an integration event contract and in a DTO or row type that an adapter keeps to itself. On the wire and in a store both are the same guid string, so the choice never changes a format.

   The rule is about the members a service declares. The framework's own base contracts are outside it and stay as they are: `IEntityMemento.Id`, `ITenantOwnedMemento.TenantId`, `IDataSubjectOwnedMemento.DataSubjectId`, the stamps `CreatedBy`, `ModifiedBy` and `DeletedBy` (`spec/02-domain.md` §5, "Base contracts"), and `BusinessEvent.SubjectId`. They are `Guid`s because one generic contract serves every id type and the persistence layer fills or reads most of them. A service implements them and adds no `Guid` id of its own beside them.

2. **By boundary.**

   | Boundary | The id is | The code today | Must change |
   |---|---|---|---|
   | Domain: aggregates, entities, domain events, specifications, and the members a service declares on its memento interfaces | typed | typed; the base memento contracts of `YAF.Domain.Mementos` are `Guid`, see decision 1 | no |
   | Commands, queries, responses, query results, ports | typed | typed (`SubmitRegistrationCommand`, `GetRegistrationResponse`, `SessionSummary`, `ISessionReminders`) | no |
   | Integration event contracts | `Guid`, also for a tenant or a user: no `TenantId` or `UserId` of YAF.Core in a contract | `Guid` in all seven contracts of the sample; no contracts project declares or uses a typed id | no |
   | Job payloads | typed | `Guid` in `SendSessionReminder`, `CancelRegistrationsForSession` and `CancelRegistrationOfCancelledSession`, all `internal` | **yes** |
   | Process manager state | typed | typed (`RegistrationProcess.State`) | no |
   | Process timeout messages and commands queued by `IProcessContext.Send` (stored as `yaf.process.timeout` and `yaf.process.send`) | typed | the sample's `ReservationTimedOut` has no member, and the commands it sends carry typed ids. Both are written with the reflection-based options that write the state, so the `internal` converter is reachable | no |
   | Read models | typed in the interface and its results. A row type private to the read model, or a hand-written data class of a read-side table, mirrors its columns | so: `SpeakerRow(Guid Id)`, `AttendeeListRow`, `SessionSummaryData.SessionId` are mapped before anything is returned | no |
   | HTTP requests and responses | typed where the endpoint binds a command, a query, their `Input` or a response, which is the normal case. `Guid` in a DTO the API project declares for itself, as `02` §3 (note of 2026-12-18) allows it: `internal`, or with its ids declared as properties; mapped in the endpoint | every endpoint binds typed ids from the route and the body; no API project has a DTO with an id | no. Public controllers and OpenAPI are open, see decision 7 |
   | Logs and telemetry | the value written is `id.Value` | `LoggingSessionReminders` passes `sessionId.Value` | no |

3. **Where the mapping happens.** In the first code of the service that receives the plain value, and nowhere later: the consumer or the process manager's handler for a contract (`RegistrationId.From(message.RegistrationId)`), the endpoint for an API's own DTO, the read model for a row. Outwards, the code that builds the contract passes `id.Value`. There is no helper and no generator for this: it is one call each way, and which typed id a contract's member means is knowledge only the receiving service has.

4. **Jobs carry typed ids.** YAF.Core gains one public converter, `YAF.Core.Ids.TypedIdJsonConverter<TId>`, written over `ITypedId<TSelf>.From` and `Value`, as the store's `TypedIdConverter<TId>` is. The typed-id generator names it in the `[JsonConverter]` attribute it emits and no longer emits a nested converter. A job is then declared as a command is: `public sealed record SendSessionReminder(SessionId SessionId) : IJob`.

5. **Visibility of a job.** A job type may be `public` or `internal`; nothing in the framework needs either. Visibility is not a way past `YAF2009`: decision 6 makes the analyzer report a job of either. A job that a test project other than its assembly's own must build is `public`. The sample's three jobs with an id become `public`, and the grant of `Registrations.Application` to `Registrations.Api.IntegrationTests` goes. `CloseFinishedSessionsOfTenant`, which carries nothing, is not touched by this record.

6. **`YAF2009` gains jobs and no exemption.** It also reports a raw `Guid` or `Guid?` parameter named `id` or `*Id` in a type that implements `IJob`, whatever the accessibility of the type or the member. So an `internal` job with a `Guid` id is reported as a public one is. The owner decided this on 2026-12-20 and accepts the new warnings, before `1.0.0`. The exemption of integration event contracts stands, and this record adds none: not for jobs, process state or read models. The change lands only after the converter of decision 4 and after every job of this repository carries typed ids, or the build fails (follow-up 4).

7. **Left open for M9, as the owner accepted on 2026-12-18** (`specs/0033-m8-sample-flow/plan.md`, Q5). This record does not decide whether a public controller needs an exemption from `YAF2009`, nor how the OpenAPI document shows a typed id (`spec/08` §5). It narrows neither Q5 nor `02` §3: what the note of 2026-12-18 allows an HTTP adapter stands as written.

What this changes outside the repository's own code:

- **Public API:** one addition in `YAF.Core`, `TypedIdJsonConverter<TId>`. Nothing is removed: the nested converter was `internal`.
- **Wire and stored formats:** none. A typed id and a `Guid` are both written as the guid string in format `D`, so a job row scheduled before the change is read after it, and contracts, HTTP bodies and process state are untouched.
- **Analyzer behaviour:** `YAF2009` reports more (decision 6). An app with a job that has a `Guid` id, `internal` ones included, gets new warnings, and its build fails where warnings are errors, until the jobs carry typed ids. The id, category and severity of the rule stay. Accepted by the owner before `1.0.0`; it goes into the release notes.

## Consequences

**Positive**

- A service author needs one sentence: an id you declare is plain in an integration event contract and in a type private to an adapter, and typed everywhere else.
- A job is scheduled and handled with the domain's type; the handler's first line no longer converts.
- Once follow-ups 2 to 5 are done, the examples of the spec, the XML docs and the skills, the analyzer and the sample agree. Today several examples show a `Guid` where the rule asks for a typed id (follow-ups 3 and 5).
- A typed id, an app's or YAF.Core's, can stand in any type that a JSON context of another assembly describes.

**Negative / costs**

- `YAF.Core` owns one more public type, for good.
- An app that updates YAF gets `YAF2009` on every job with a `Guid` id and has to change those jobs with the update. The stored payloads stay readable, so it is a change of code only.
- `YAF2009` now has two scopes, public members everywhere and jobs of any accessibility, which is one more thing to explain. Six job fixtures in `tests/` have a `Guid` id and change with it.
- The rule still has an exception, and a consumer converts every id of every contract by hand. A wrong `From` there (a session's guid into `RegistrationId.From`) compiles; only a test finds it.
- Row types and API DTOs are told apart from application types by where they are declared. That is a convention the analyzer does not see.
- The framework's base contracts keep `Guid` ids, so a service's `Snapshot` and `Restore` still convert `Id` by hand, and the rule has to say "an id you declare".
- Nothing mechanical keeps a typed id out of a contract (Enforcement).
- The System.Text.Json generator still does not see an attribute that another generator adds to a type of the same assembly, so the run-time `TypedIdConverterFactory` of the envelope and job serializers stays.

**Follow-up work** (not part of this record; a plan decides tickets and tiers). The order of 1, 2 and 4 is fixed: the converter first, then the jobs, then the analyzer. In another order the build breaks.

1. `YAF.Core`: the public `TypedIdJsonConverter<TId>`; the generator names it. `PublicAPI.Unshipped.txt`, XML docs, generator tests, and a test that a job with a typed id of another assembly is written and read through `JobPayloadSerializer` (skill `yaf-public-api-change`). Also a test that a process timeout message and a command queued by `IProcessContext.Send` with a typed id are written and read: no test has one today.
2. Sample: the three jobs with an id carry typed ids and are `public`; their handlers lose the conversion; the `InternalsVisibleTo` for `Registrations.Api.IntegrationTests` is removed; `RegistrationsAsyncIdentity.CreateJob` builds the job with a typed id. First a characterisation test that the stored payload is the same string before and after.
3. Spec and XML docs, the examples that show a `Guid` where the rule asks for a typed id:
   - `07` §1: the job `SendSessionReminder(Guid SessionId)`; the same example in the XML docs of `IJob` and `JobAttribute`.
   - `04` §9: the process state with `public Guid RegistrationId`; the same in the XML docs of `ProcessManager<TState>`.
   - `02` §3 gets a dated note that names this record and the converter.

   The spec files are tier high.
4. `YAF2009`, after 1 and 2 (decision 6): it reports a `Guid` id parameter in a type that implements `IJob`, whatever its accessibility. Tests: an `internal` job with a `Guid` id is reported; a public one is reported once, not twice; a job with a typed id and an `internal` type that is no job are not. Before or with it, the job fixtures of `tests/` that have a `Guid` id get typed ids: `StoreNoteLater`, `CloseSession`, `CloseHall`, `Unnamed`, `SendReminder`, `CourseReminder`, and any the framework's own jobs hold. `02` §3, the analyzer's XML docs and descriptor, `docs/articles/analyzers.md` and `jobs.md` state the rule. The architecture rule proposed under Enforcement, if accepted.
5. Skills:
   - `yaf-jobs-and-processes` rule 1 and its example (`CancelRegistrationOfCancelledSession(Guid RegistrationId)`) show a typed id.
   - `yaf-domain-modeling` rule 1 states the rule and its exception with a pointer here. Its `references/examples.md` gives `Seat`, `Seat.IMemento`, `ReserveSeat` and the event `SeatReserved` a `Guid RegistrationId` "because it is another context's id"; they get the domain's own `RegistrationId`, as the sample's `Seat` has.
   - `yaf-http-endpoints` gets one line on an API's own DTOs, in the words of `02` §3.
6. Templates: `templates/` does not exist yet. The milestone that creates it writes a job with a typed id and a contract with `Guid`s.

## Enforcement

| Mechanism | What it checks |
|---|---|
| Analyzer `YAF2009` (exists) | A raw `Guid` or `Guid?` parameter named `id` or `*Id` on a public or protected member of a public type, a positional record included; not in an integration event contract |
| The build (after follow-up 1) | A job with a typed id compiles in a source-generated context; today SYSLIB1220 stops it |
| Analyzer `YAF2009`, extended by decision 6 (follow-up 4) | The same parameter in a type that implements `IJob`, whatever its accessibility: an `internal` job with a `Guid` id |
| Proposed, not decided here: a rule in `YAF.Testing.Architecture` that no member of an integration event contract, or of a type nested in one, implements `ITypedId` | That a contract carries no typed id, an app's or YAF.Core's. Today nothing checks it: `contracts.approved.txt` prints `string(uuid)` for a `Guid` and a typed id alike |
| Review only | That a contract carries no typed id, until the rule above exists; ids declared as properties instead of constructor parameters, which `YAF2009` does not see, in a job too; process state, timeout messages and queued commands; that a `Guid` in an adapter stays in a type private to it; that the mapping is in the first receiving code; `id.Value` in logs and tags |

> **Amended 2026-12-22**, by the owner's decisions of 2026-12-21 (`specs/0036-typed-ids/plan.md`, decision log): the rule proposed above is decided and built. `YafArchitectureRuleSet.Violations()` of `YAF.Testing` reports a member of an integration event contract, or of a type nested in one, whose type implements `ITypedId`, and a type that implements both `IJob` and `IIntegrationEvent` (`spec/15-testing.md` §4, rules 11 and 12); the sample's contracts are held to both. So that a contract carries no typed id is no longer review only, and the cost "Nothing mechanical keeps a typed id out of a contract" no longer holds. Follow-up 1 is done: a job with a typed id builds, so the interim guidance "Until follow-up 1 has merged, a job with a typed id does not build" no longer applies. Decision 6 is narrowed by the owner's answer to Q1: the exemption of integration event contracts from `YAF2009` does not cover a type that also implements `IJob`, which is reported as a job (`spec/02-domain.md` §3). The rest of the decision is unchanged.

## Guidance for agents

- Ask one question of the type you are writing: is it an integration event contract, or a type private to an adapter? Then the ids you declare in it are `Guid`s, `TenantId` and `UserId` included. In anything else, which is everything in Domain and Application, a command bound from a request body and a response included, they are typed.
- Leave the framework's base contracts as they are: `IEntityMemento.Id` and its like are `Guid`s. Convert in `Snapshot` and `Restore`.
- Do not decide here whether a public controller may carry `Guid` ids or how OpenAPI shows a typed id: both are M9's. Stop and ask.
- In a consumer or a process manager's handler, turn each id of the message into your own service's typed id before you call anything: `SessionId.From(message.SessionId)`. Publish with `id.Value`.
- Never declare a typed id in a contracts project, and never reference another service's domain to reuse its id. Your domain declares its own id for the other service's aggregate (`Registrations` has its own `SessionId`).
- Give a job, a command, a query, a response, a process state and a timeout message typed ids. Until follow-up 1 has merged, a job with a typed id does not build: keep the existing `internal` jobs as they are and do not add `InternalsVisibleTo`, a suppression of SYSLIB1220 or SYSLIB1030, or a converter of your own to get around it. Stop and ask.
- Do not make a Domain or Application type `internal`, or turn its constructor parameter into a property, to quiet `YAF2009`. An HTTP adapter's own DTO is the one place where `02` §3 allows either.
- Pass `id.Value` to a `[LoggerMessage]` method and to a span or metric tag.
- A `Guid` id in Infrastructure or Api belongs in a row or DTO type private to that adapter, mapped before the value leaves it.

## Related

- ADR-0007 — domain model patterns ("Typed ids", with its note of 2026-12-18)
- ADR-0013 and ADR-0047 — jobs
- ADR-0041 — `InternalsVisibleTo` grants of YAF's packages
- `spec/02-domain.md` §3 and §5 ("Base contracts"), `spec/06-messaging.md` §2 and §5, `spec/07-jobs-and-scheduling.md` §1, `spec/04-application.md` §2 and §9 (process managers), `spec/08` §5 (OpenAPI, M9)
- `specs/0033-m8-sample-flow/plan.md`, Q5: public controllers and OpenAPI are decided with M9
- `specs/0033-m8-sample-flow/plan.md`, "Ids in contracts" and the decision log of 2026-12-18
- Issues #2011, #1945; pull requests #1982, #2007, #2008
