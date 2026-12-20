# ADR-0048 — Typed ids inside a service, plain guids in what services share

> **Status** Proposed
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

C is the real alternative to A. A is chosen because a job payload is the application's own data: it never leaves the service, so the owner's reason for plain ids ("incoming … or outgoing data") does not reach it.

## Decision

1. **The rule.** An id is a typed id in every type that one service owns and compiles against its own domain. An id is a plain `Guid` only in a type that carries data into or out of the service: an integration event contract, and a DTO or row type that an adapter keeps to itself. On the wire and in a store both are the same guid string, so the choice never changes a format.

2. **By boundary.**

   | Boundary | The id is | The code today | Must change |
   |---|---|---|---|
   | Domain: aggregates, entities, domain events, mementos, specifications | typed | typed | no |
   | Commands, queries, responses, query results, ports | typed | typed (`SubmitRegistrationCommand`, `GetRegistrationResponse`, `SessionSummary`, `ISessionReminders`) | no |
   | Integration event contracts | `Guid` | `Guid` in all seven contracts of the sample; no contracts project declares a typed id | no |
   | Job payloads | typed | `Guid` in `SendSessionReminder`, `CancelRegistrationsForSession` and `CancelRegistrationOfCancelledSession`, all `internal` | **yes** |
   | Process manager state | typed | typed (`RegistrationProcess.State`) | no |
   | Read models | typed in the interface and its results. A row type private to the read model, or a hand-written data class of a read-side table, mirrors its columns | so: `SpeakerRow(Guid Id)`, `AttendeeListRow`, `SessionSummaryData.SessionId` are mapped before anything is returned | no |
   | HTTP requests and responses | typed where the endpoint binds a command, a query, their `Input` or a response, which is the normal case. `Guid` in a DTO the API project declares for itself, which is `internal` and mapped in the endpoint | every endpoint binds typed ids from the route and the body; no API project has a DTO with an id | no |
   | Logs and telemetry | the value written is `id.Value` | `LoggingSessionReminders` passes `sessionId.Value` | no |

3. **Where the mapping happens.** In the first code of the service that receives the plain value, and nowhere later: the consumer or the process manager's handler for a contract (`RegistrationId.From(message.RegistrationId)`), the endpoint for an API's own DTO, the read model for a row. Outwards, the code that builds the contract passes `id.Value`. There is no helper and no generator for this: it is one call each way, and which typed id a contract's member means is knowledge only the receiving service has.

4. **Jobs carry typed ids.** YAF.Core gains one public converter, `YAF.Core.Ids.TypedIdJsonConverter<TId>`, written over `ITypedId<TSelf>.From` and `Value`, as the store's `TypedIdConverter<TId>` is. The typed-id generator names it in the `[JsonConverter]` attribute it emits and no longer emits a nested converter. A job is then declared as a command is: `public sealed record SendSessionReminder(SessionId SessionId) : IJob`.

5. **Visibility of a job.** A job type may be `public` or `internal`; nothing in the framework needs either. Visibility is not a way past `YAF2009`. A job that a test project other than its assembly's own must build is `public`. The sample's jobs become `public`, and the grant of `Registrations.Application` to `Registrations.Api.IntegrationTests` goes.

6. **`YAF2009` keeps its scope.** It exempts integration event contracts and nothing else: no exemption for jobs, process state, read models or HTTP types.

What this changes outside the repository's own code:

- **Public API:** one addition in `YAF.Core`, `TypedIdJsonConverter<TId>`. Nothing is removed: the nested converter was `internal`.
- **Wire and stored formats:** none. A typed id and a `Guid` are both written as the guid string in format `D`, so a job row scheduled before the change is read after it, and contracts, HTTP bodies and process state are untouched.
- **Analyzer behaviour:** only if the owner accepts the extension proposed under Enforcement.

## Consequences

**Positive**

- A service author needs one sentence: plain in contracts and adapter-private shapes, typed everywhere else.
- A job is scheduled and handled with the domain's type; the handler's first line no longer converts.
- The spec's example of a job, the analyzer and the sample agree.
- A typed id, an app's or YAF.Core's, can stand in any type that a JSON context of another assembly describes.

**Negative / costs**

- `YAF.Core` owns one more public type, for good.
- The rule still has an exception, and a consumer converts every id of every contract by hand. A wrong `From` there (a session's guid into `RegistrationId.From`) compiles; only a test finds it.
- Row types and API DTOs are told apart from application types by where they are declared and by being `internal`. That is a convention the analyzer does not see.
- The System.Text.Json generator still does not see an attribute that another generator adds to a type of the same assembly, so the run-time `TypedIdConverterFactory` of the envelope and job serializers stays.

**Follow-up work** (not part of this record; a plan decides tickets and tiers)

1. `YAF.Core`: the public `TypedIdJsonConverter<TId>`; the generator names it. `PublicAPI.Unshipped.txt`, XML docs, generator tests, and a test that a job with a typed id of another assembly is written and read through `JobPayloadSerializer` (skill `yaf-public-api-change`).
2. Sample: the three jobs carry typed ids and are `public`; their handlers lose the conversion; the `InternalsVisibleTo` for `Registrations.Api.IntegrationTests` is removed; `RegistrationsAsyncIdentity.CreateJob` builds the job with a typed id. First a characterisation test that the stored payload is the same string before and after.
3. Spec: `07` §1's example gets `SessionId`; `02` §3 gets a dated note that names this record and the converter. Both files are tier high.
4. `YAF2009`: its tests gain a public job with a `Guid` id that is reported; `docs/articles/analyzers.md` and `jobs.md` state the rule. The extension below, if accepted.
5. Skills: `yaf-jobs-and-processes` rule 1 and its example (`CancelRegistrationOfCancelledSession(Guid RegistrationId)`) show a typed id; `yaf-domain-modeling` rule 1 states the rule and its exception with a pointer here; `yaf-http-endpoints` gets one line on an API's own DTOs.
6. Templates: `templates/` does not exist yet. The milestone that creates it writes a job with a typed id and a contract with `Guid`s.

## Enforcement

| Mechanism | What it checks |
|---|---|
| Analyzer `YAF2009` (exists) | A raw `Guid` or `Guid?` parameter named `id` or `*Id` on a public or protected member of a public type, a positional record included; not in an integration event contract |
| The build (after follow-up 1) | A job with a typed id compiles in a source-generated context; today SYSLIB1220 stops it |
| `contracts.approved.txt` and `git grep TypedId -- <contracts project>` in the sample | A contract's members; no typed id in a contracts project |
| Proposed, not decided here: `YAF2009` also reports a `Guid` id parameter of a type that implements `IJob`, whatever its accessibility | Closes the way out of decision 5, an `internal` job with a `Guid`. It is new warnings for an app that has such jobs, so a build with warnings as errors fails until they are changed |
| Review only | Ids declared as properties instead of constructor parameters, which `YAF2009` does not see; process state; that a `Guid` in an adapter stays in an `internal` type; that the mapping is in the first receiving code; `id.Value` in logs and tags |

## Guidance for agents

- Ask one question of the type you are writing: does it carry data into or out of the service? If it is an integration event contract, its ids are `Guid`s. If it is anything in Domain or Application, its ids are typed.
- In a consumer or a process manager's handler, turn each id of the message into your own service's typed id before you call anything: `SessionId.From(message.SessionId)`. Publish with `id.Value`.
- Never declare a typed id in a contracts project, and never reference another service's domain to reuse its id. Your domain declares its own id for the other service's aggregate (`Registrations` has its own `SessionId`).
- Give a job, a command, a query, a response and a process state typed ids. Until follow-up 1 has merged, a job with a typed id does not build: keep the existing `internal` jobs as they are and do not add `InternalsVisibleTo`, a suppression of SYSLIB1220 or SYSLIB1030, or a converter of your own to get around it. Stop and ask.
- Do not make a type `internal`, or turn a constructor parameter into a property, to quiet `YAF2009`.
- Pass `id.Value` to a `[LoggerMessage]` method and to a span or metric tag.
- A `Guid` in Infrastructure or Api belongs in an `internal` or `private` row or DTO type, mapped before the value leaves the class.

## Related

- ADR-0007 — domain model patterns ("Typed ids", with its note of 2026-12-18)
- ADR-0013 and ADR-0047 — jobs
- ADR-0041 — `InternalsVisibleTo` grants of YAF's packages
- `spec/02-domain.md` §3, `spec/06-messaging.md` §2 and §5, `spec/07-jobs-and-scheduling.md` §1, `spec/04-application.md` §2
- `specs/0033-m8-sample-flow/plan.md`, "Ids in contracts" and the decision log of 2026-12-18
- Issues #2011, #1945; pull requests #1982, #2007, #2008
