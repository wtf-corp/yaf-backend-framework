# 18 — Build plan: recreating YAF from this specification

This file orders the work for the software factory (ADR-0029) building the framework in an empty repository. For the initial build this specification **is** the approved spec: its `spec/` files are committed to the new repository as `specs/0000-framework/` and milestones reference them by section. A milestone is one epic issue and one plan: a planner agent writes `specs/NNNN-<slug>/plan.md` from the referenced sections, a plan reviewer agent checks it, a human approves it where it is flagged, and its tickets are then created as issues and worked one by one, each in its own small pull request. The full spec-then-plan process of ADR-0024 and ADR-0025 applies to every change after the initial build.

## 1. Ground rules

1. Read `00-overview.md`, then the ADRs 0001–0006 and 0023–0029, then the spec file of the milestone. Load the matching skill before writing code in an area.
2. **M0 is installed by hand.** The factory does not build its own gates: the human owner and one agent session copy the kit (`factory/` of this specification: `.claude/`, the `factory-*` workflows, `.github/factory/`, `CODEOWNERS`, the templates) into the repository, create the GitHub App `yaf-factory`, the branch rules, the labels and the Project, and prove the gates with the acceptance criteria of `17` §7 **before any other milestone starts**. From M1 on, all work goes through the factory.

   > **Amended 2026-11-24**, by the owner's decisions of 2026-11-20 (`specs/0005-repository-skeleton/plan.md`, decision log Q1 and Q6). Only the factory kit is installed by hand. During the initial build the factory may build M0's code half and its guard files, through factory tickets that are each in tier high. The trial of `17` §7 for public API that the merged plan declares (tier medium, merges automatically) runs on M1's first ticket that declares public API; the other trials run before M1's tickets start.
3. **A milestone is an epic, a plan and its tickets.** The plan holds the approach, the declared public API, schema and error-code delta (`factory:delta`), a decision log, every deviation from this specification, and a **Tickets** table. It is merged through its own pull request after the plan reviewer's check; a human maintainer approves it when it is flagged (it declares a public API change, a schema change, a new dependency, a deviation, a ticket in tier high, or an `editorconfig` entry under ADR-0034), which is the case for most plans of the initial build. Merging the plan creates the tickets as sub-issues of the milestone's epic. There is no `tasks.md` and no progress log: status, evidence and deviations live on the tickets and their pull requests. A deviation that changes scope, security or a public contract is also made in `specs/0000-framework/` through a pull request a code owner approves, so the specification stays the single description of the framework.
4. **One ticket, one worktree, one pull request**, within the size limits of the policy (200 lines soft, 400 hard). Tickets that do not depend on each other and whose `touches` do not overlap may run in parallel, up to `limits.parallelImplementers`. A pull request in tier low or medium merges automatically; one in tier high waits for a human maintainer (`17` §2.2).
5. **The human checks the exit criteria.** When all tickets of a milestone are `Done` the orchestrator stops and reports; the human owner checks the exit criteria of §2 and closes the epic before the next milestone's tickets are picked up. The orchestrator also stops at any ticket labelled `needs-human`.
6. The repository must be **green at the end of every milestone**: builds with zero warnings, all tests pass, generated references in sync. No milestone leaves a stub that throws `NotImplementedException` in a public path.
7. Build vertically where possible: a thin end-to-end slice first (M3), then widen.
8. Take current stable versions of third-party packages from the feed; record them in `Directory.Packages.props`; where this spec's assumption about a third-party API turns out wrong, follow the library's documentation and note the deviation in the plan's decision log. Do not invent APIs.
9. Anything this specification leaves open is listed in §4. Do not guess silently: decide, record the decision in the plan's decision log or, once the plan is merged, in a comment on the ticket (or an ADR when it is architectural), and continue; ask the human when it changes scope, security or public contracts.
10. Never weaken a guard to get green (ADR-0026). A guard change needs the `guard-change` label applied by a human maintainer, unless it is a change to `.editorconfig` or `Directory.Packages.props` that the merged plan declares exactly, read from the plan on the base branch and outside `neverLowered` (ADR-0034); an agent never applies it, nor `size-accepted` or `major-release`.
11. Build only what §2 lists. The packages of §6 are not part of the initial build, even where a contract mentions them.

## 2. Milestones

| # | Milestone | Delivers | Spec sections | Exit criteria |
|---|---|---|---|---|
| M0 | Repository skeleton | Solution, build props, CPM, banned APIs, `.editorconfig`, `AGENTS.md` hierarchy, `.agents/skills`, ADRs, `specs/0000-framework/`, `ci.yml` (build + test + title check + secret scan + instruction validation); **the factory kit installed by hand**: `.claude/` agent definitions and settings, `factory-*` workflows, `.github/factory/` policy and scripts, `CODEOWNERS`, branch rules with the required checks and the merge queue, the `yaf-factory` app, labels, the `YAF factory` Project, issue and pull request templates | `01`, `17` §1–2, §6, `agents/`, `factory/`, ADR-0029 | CI green on an empty solution with one placeholder test; the gate acceptance criteria of `17` §7 pass on trial pull requests (low and medium merge automatically, high waits for a human, oversize and undeclared delta fail, the tier cannot be lowered, the gate scripts are read from the base branch) |
| M1 | Core | `YAF.Core`: results, errors, ids, classification attributes; the `Analyzers` project packed into it: typed-id generator, error-code generator, `YAF3001–3004`, `YAF2009` | `03`, `02` §2–3 | Acceptance of `03` §5 items 1, 2 and 4 |
| M2 | Domain | `YAF.Domain` complete, with typed memento members; `YAF.Testing` (pure helpers: memento, result, aggregate and state machine assertions, test clock, approval helper) | `02`, `15` | Acceptance of `02` §12 items 1 and 2; a domain test project references `YAF.Testing` and nothing from ASP.NET Core or EF Core |
| M3 | Thin slice | `YAF.Application` (contracts, built-in dispatcher, pipeline with telemetry/validation/unit of work with flush-and-dispatch rounds, read-only query transactions), `YAF.Persistence.EfCore(.PostgreSql)` (context, conventions and converters for typed members, `[MementoData]` generator, stamping, root versioning, repository base, unit of work), `YAF.Http` + `YAF.Http.MinimalApis` (result mapping, problem details), `YAF.Testing.Integration` (web factory, container fixture), sample `Catalog` with `Session` create/get; from `03`: `ResultFactory`, the `[assembly: YafService]` attribute and its static error registry | `04` §1–6, `05` §1–5, `08` §1–2, `15` §3, `03` §1, §2.1 | An HTTP test creates and reads a session on PostgreSQL; two concurrent commands that each change only a child of one aggregate do not both commit; acceptance items 3 and 5 of `03` §5 |
| M4 | Identity and tenancy | Execution context with actor and initiator, authentication schemes with signed development tokens, user id resolution, authorization markers and middleware, edge metadata derived from markers, capability catalogue and privilege cache rules, input guard, tenant filters, row-level security, runtime and migrator roles, elevation, security events, authorization inventory, cross-tenant suite | `04` §7–8, `05` §4, `09` §1–5, §8 | Security pack suites for authn/authz/tenant pass on the sample |
| M5 | Configuration and observability | Options helper, startup checks, unsafe-options registry, redaction, generated logging, spans, metrics, health, telemetry catalogue, generated references | `10`, `12` | Acceptance of `10` §5 and `12` §9 |
| M6 | Data protection and audit | Key rings, field protection in the mapping layer (repository base and read-model query helper, `YAF5001`), field ids and `fields.approved.txt`, `[StoredInClear]` and `YAF2008`, searchable hashes, subject keys, rotation and re-encryption job, audit rows with the chain sealer and anchor, monthly partitions, the maintenance role, checkpoints, business events | `05` §6–8, `09` §6 | Acceptance items of `05` §11 for protection and audit; a renamed column keeps its ciphertext readable; writes of one tenant do not wait for each other on the audit trail |
| M7 | Messaging | Outbox, relay, inbox, idempotency table, envelope with initiator, in-memory transport, conformance suite; then the RabbitMQ adapter; claim check; direct-connection and polling/lease fallbacks | `06` | Conformance green per transport; sample `Registrations` consumes `SessionPublishedV1` |
| M8 | Jobs, cron, processes | Jobs store and runner, cron trigger on Cronos, process managers, heartbeats | `07`, `04` §9 | Sample registration flow incl. timeout works end to end |
| M9 | HTTP breadth | Controllers package, REST conventions (ETag, idempotency, paging), rate limits, headers, CORS, OpenAPI transformers and committed documents, framework endpoints, parity suite | `08` | Parity suite green for both styles |
| M10 | Privacy mechanisms | The remaining analyzers of `YAF2001–2008`, retention and purge (including partition drops with checkpoints), legal hold, restrictions, `YAF.Privacy.EfCore` | `11` | Acceptance of `11` §10 for retention and holds |
| M11 | Optional adapters | `YAF.Validation.FluentValidation`, `YAF.Markup.HtmlSanitizer`, `YAF.Http.Versioning` | `04` §4, `08` | Each adapter passes the contract tests of its port; `YAF.Http` references neither library |
| M12 | Export, erasure and evidence | Exporters/erasers generator, `IDataSubjectOperations`, crypto-shredding end to end, inventory and control matrix tooling | `11` | Acceptance of `11` §10 for export, erasure and generated evidence; an end-to-end test in the sample exports and erases one data subject across `Catalog` and `Registrations` |
| M13 | Dev host and templates | `YAF.Aspire.Hosting`, sample AppHost with PostgreSQL and RabbitMQ by default, `YAF.Templates`, `yaf` CLI, end-to-end tests | `14`, `16` | Acceptance of `14` §4 and `16` §5; a clean clone runs with one command and no account |
| M14 | Release and docs | semantic-release as the `release` job of `ci.yml`, `docs.yml`, package validation baselines, SBOM and attestations, DocFX site with all articles, compliance pages, README | `17` | Acceptance of `17` §7; a `1.0.0-alpha.N` prerelease from a dry run |
| M15 | Hardening | BreakIt suite, mutation testing baseline, benchmarks, full security pack on both styles, review of every public API name | `09` §12, `15` §7 | All acceptance criteria in all spec files of the 1.0 scope ticked in a final checklist |

> **Amended 2026-11-24**, by the owner's decisions of 2026-11-24 (`specs/0006-core/plan.md`, decision log Q1 and Q5). `ResultFactory`, the `[assembly: YafService]` attribute with its static error registry, and acceptance items 3 and 5 of `03` §5 move from M1 to M3: each needs a component of M2 or M3. M1 also delivers `YAF3004` (`03` §2).

> **Amended 2026-11-24**, by the owner's decision of 2026-11-24 (`specs/0007-no-package-lock-files/plan.md`, decision log; ADR-0032): M0 no longer delivers NuGet lock files; versions are pinned in `Directory.Packages.props`.

> **Amended 2026-11-25**, by the owner's decisions of 2026-11-25 (`specs/0008-m1-maintenance/plan.md`, decision log): the raw `Guid` id analyzer of row M1 is renamed from `YAF1001` to `YAF2009` (`02` §3, `01` §2.1).

> **Amended 2026-11-25**, by the owner's decisions of 2026-11-25 (`specs/0009-domain/plan.md`, decision log Q1 and Q2). Item 3 of `02` §12 and `MementoAssert.RoundTrips<T>()` over the generated data class go with the `[MementoData]` generator in M3. Item 4 is met by `YAF2009` in M1 and by M6 and M10 for the other analyzers. Each fake of `15` §3.1 comes with the milestone of its port, and `YAF.Testing` references `YAF.Application` from M3 on.

> **Amended 2026-11-25**, by the owner's decisions of 2026-11-25 (`specs/0009-domain/plan.md`, decision log Q4 and Q5). `YafArchitectureRules`, `TestIds` and the synthetic data generators of `15` §3.1 come with M3, `[Control]` with M4, `LogAssert` with M5. The markers of `02` §11 ship in `YAF.Domain` with their readers: `[NoDataSubject]` in M6, `[Retention]` and its enumerations in M10, `[OnErasure]` in M12.

> **Amended 2026-11-27**, by the owner's decisions of 2026-11-26 (`specs/0013-thin-slice/plan.md`, decision log Q1). Of the sections row M3 cites, M3 builds the pipeline with telemetry, exception boundary, validation, unit of work and query transaction, the execution context of `04` §7 with the test host's seed (Q2), stamping, the tenant set-and-check on save, root versioning, the repository base without field protection, the connection checks of `05` §10, and `YAF4001`, `YAF4002`, `YAF4005`. The rest goes to:
>
> - **M4:** `AuthorizationMiddleware`, the request markers and `core.authorization.*`; `InputGuardMiddleware` and `[Markup]` (the sanitizer port with M11); `YAF4003`, `YAF4004`; soft delete, the named tenant and soft-delete query filters, row-level security, `TransactionScopeInterceptor` with the tenant settings, the database roles and `MigratorWorker<TDbContext>`; authentication, the execution-context middleware, the startup filter that checks the order of `UseYafHttp` (with M9), the route helpers `MapYaf*<TRequest>`, `.Dispatches<TRequest>()` and `MapYafGroup`; `TestAuth`, `factory.Auth`, `client.As(…)`, `RowLevelSecurityAssert` and the first suites of the security pack, which grows with later milestones.
> - **M5:** `TimeoutMiddleware` and `[Timeout]`, `[LogPayload]`, `TelemetryCatalog`; `Logs`, `Spans`, `Metrics`, `Eventually`.
> - **M6:** field protection in the repository base and the read-model helpers; `AuditInterceptor` and `factory.Audit`.
> - **M7, M8:** `UnitOfWorkScope.RunAsync` and the pipeline of entry points that are not requests; `factory.Messaging`, `Jobs`, `Cron`; `[NoTransaction]` (M8).
> - **M9:** `IdempotencyMiddleware`, `[Idempotent]` and `yaf_idempotency`; `Cursor` paging; `[JsonColumn]`; strict request JSON; rate limiting, security headers, CORS; the framework endpoints, `GET /errors` among them; OpenAPI; `YAF.Http.Controllers`.
>
> The engines of `YAF.Infrastructure` come with M5–M8; M3 creates the package empty. The sample grows with the milestones of the concepts it shows (`16` §3).

> **Amended 2026-12-04**, by the owner's decisions of 2026-12-01 (`specs/0018-identity-tenancy/plan.md`, decision log Q6; deviation 1). Of the sections row M4 cites, and of what the amendment above gives M4, M4 does not build the following. Each needs a piece of a later milestone:
>
> - From `09` §3: the API key scheme, `IApiKeyStore` and the `ApiKeyAttacks` suite (M6: the pepper comes from the key ring of `09` §6); failed-credential throttling and `authn.throttled` (M9, with rate limiting); `IDownstreamTokenProvider` (M9).
> - From `09` §5: `TenantKey.For` (M7, with the first cache and object keys; moved after 1.0 by the amendment of 2026-12-12 below); the tenant id on logs and traces and the log scope of `12` §1 rule 6 (M5, it needs the redaction policy).
> - From `09` §8: the table `yaf_security_events` and `ISecurityEventsDbContext` (M6, with the partitions, the append-only grants and the maintenance role); the client address (M10, `Privacy:IpTruncation`); the `data` member (M5, redaction). M4 records to the log, the metric and the sinks.
> - From `05` §4: the maintenance role (M6); row-level security of the framework tables and the standing elevation of relay and runner (M7, M8, with the tables); the option `RowLevelSecurity = false` (M5: a switch that weakens a control needs the `UnsafeOptionsRegistry` of `09` §9; until then row-level security is always on).
> - From `05` §9: partitions and seeders in the migrator (M6; M13 with the template); the readiness check for pending migrations (M5, health).
> - From `04` §7: `CronContext.ForEachTenantAsync` (M8); contexts built from envelopes and job rows, and the `AsyncIdentity` suite (M7, M8).
> - From `04` §3: `IMarkupSanitizer` (M11, as the amendment of 2026-11-27 says). M4 declares `[Markup]` and refuses to start a service that has such a member, since nothing can sanitize it yet.
> - From `08`: how a request asks for additional tenants (M9, with `ListSessionsAcrossMyTenants`; filters and policy honour `AdditionalTenants` from M4 on); the startup filter that checks the order of `UseYafHttp`, `YAF8001`–`YAF8003`, the OpenAPI security entry and `x-yaf-permission`, `GET /capabilities` (M9). Until `YAF8003` exists, a `[SystemOnly]` request on an endpoint is refused at startup.
> - From `15` §5: `ApiKeyAttacks`, `AsyncIdentity`, `TransportSecurity`, `ErrorLeaks`, `LogLeaks`, `Limits`, `StartupGuards`, each with its milestone.
> - The sample: `Registrations`, `DownloadSlides`, `ListSessionsAcrossMyTenants`, the `.http` files and the AppHost's development issuer (`16` §3, with their milestones).

> **Amended 2026-12-05**, by the owner's decisions of 2026-12-05 (`specs/0020-configuration-observability/plan.md`, decision log Q1; deviation 4). M5 proves the acceptance of `12` §9 and §6 as far as its components support it. Each remaining part goes to the milestone that builds its component:
>
> - From `12` §9: the integration event with its producer and consumer spans and links, the outbox counters and a consumer's log scope (M7); the job span, the jobs counters, a job's log scope and parked jobs degrading readiness (M8); `yaf.audit.unsealed` (M6). M5 proves the request, unit-of-work and domain-event part of the span tree, the security counter, the scope of a system actor with an initiator, and liveness and readiness.
> - From `12` §6: readiness degraded by parked or lagging outbox and jobs (M7, M8), by unsealed audit rows and pending re-encryption (M6); "transport reachable" and "topology validated" (M7); readiness degraded by an optional dependency that is down or an open circuit (M9, with resilience).
> - Feature flags (`10` §4) and resilience for outbound calls (`12` §7) go to M9.
> - The heartbeat registry (`IHeartbeatRegistry`, `07` §4) and the liveness check move from M8 to M5; the hosted loops of M7 and M8 register with it.
> - The switch that the amendment of 2026-12-04 calls `RowLevelSecurity = false` is `Persistence:DisableRowLevelSecurity` (decision log Q5; `05-persistence.md` §4).

> **Amended 2026-12-07**, by the owner's decisions of 2026-12-07 (`specs/0023-data-protection-audit/plan.md`, decision log Q1, Q2, Q3 and Q10; deviations 9 and 10). M6 is one plan, in nine lanes, where §5 suggests two or three (Q10). M6 builds and proves what its components support. Each remaining part goes to the milestone that builds its component (Q1):
>
> - From `05` §6 and §11: listing a `[StoredInClear]` member in the generated data inventory (M12, with the inventory tooling of `11` §6). M6 proves that the member is a plain column and that its reason is kept.
> - From `05` §6 and §11: evicting a destroyed subject key in other instances through `privacy.subject-erased.v1` (M12, with erasure end to end; the event needs the messaging of M7). M6 evicts in the destroying instance at once and in the others when the cache entry expires.
> - From `05` §7 and §11: the legal hold that blocks a partition drop, and dropping months by retention period, scheduled by the retention job (M10). Read audit, `[AuditRead]` and `data.read` (M12, with the query API over security events and read audit of `11` §7).
> - From `05` §6 and §7: scheduling `ReEncryptionJob` and `AuditChainVerificationJob`, and `Audit:VerifySchedule` (M8, with the job runner and cron).
> - From `09` §6 and `05` §4: the key ring of purpose `messaging` and encrypted outbox and job payloads (M7, M8); the KMS wrap operation for subject keys and `YAF.Cryptography.AwsKms` (M7). M6 wraps subject keys with the key ring and reads keys from configuration.
> - From `09` §3 and `15` §5: failed-credential throttling, `authn.throttled` and the throttling case of `ApiKeyAttacks` (M9, with rate limiting, as the amendment of 2026-12-04 says).
> - From `09` §6: refusing ASP.NET Core Data Protection with ephemeral keys in `AddYafHttp` (M9, with the HTTP breadth).
> - From `10` §2 row `Audit`: `Audit:Anchor` (with the first anchor adapter; 1.0 ships the table anchor only). M6 registers the table anchor as the default `IAuditAnchor`, which an app may replace.
> - From `05` §9: idempotent seeders in the migrator (M13, with the template).
> - From `16` §3: `Attendee`, `GetAttendee` with `[AuditRead]` and `ListAttendees` (M7, with `Registrations`); `Conference.IMemento.WebhookSecret` (M9). The sample shows field protection on a session's speakers until then (`16-reference-sample.md` §3).
>
> Until M8 the background work runs as follows (Q2). The sealer is a hosted singleton loop, as `05` §7 says. Re-encryption, chain verification and partition maintenance are services with one entry each (`IReEncryption.RunAsync`, `IAuditChainVerifier.VerifyAsync`, `IPartitionMaintenance`), which apps and tests call. M8 wraps the first two in a job and a cron job; M10 calls the third from the retention job.
>
> M6 builds the drop of one expired month of `yaf_audit`, with the same month of `yaf_audit_seals`, as the maintenance role and only after its checkpoints (Q3). Until M10 "expired" means any month before the current one: there is no retention period yet, so the checkpoints are the only guard, and the database function enforces the order (`05-persistence.md` §4). M10 adds retention periods, the scheduled purge, legal holds and the drop of the event tables' months.

> **Amended 2026-12-09**, by the owner's decision of 2026-12-09 (`specs/0026-m6-second-followups/plan.md`, decision log Q2 (a); deviation 1). A further part of M6 goes to a later milestone:
>
> - From `05` §6 (as amended 2026-12-08): refusing `RetentionAction.Shred` at start for a class marked `[SharedAcrossTenants(ProtectedData = true)]` (M10, with the `[Retention]` reader).

> **Amended 2026-12-09**, by the owner's decisions of 2026-12-09 (`specs/0027-messaging-core/plan.md`, decision log: decisions 1 and 3, the answer to Q3; Q1 and Q7, confirmed in the owner's approving review of the plan; deviations 1, 3, 4 and 6). M7 is two plans, as §5 allows:
>
> - **Plan 0027, core messaging:** the contracts, the outbox with its relay, the consumer runtime with the inbox, the CloudEvents envelope with the initiator, the in-memory transport, the transport conformance suite, and the sample's `Registrations`, which keeps a projection from Catalog's `SessionPublishedV1`. Its exit: the conformance suite green for the in-memory transport, and `Registrations` consuming `SessionPublishedV1`.
> - **Plan 0028:** the RabbitMQ adapter with its conformance run, the direct connection with `LISTEN/NOTIFY`, the polling and lease fallbacks, and the sample's transport switch with its CI job. It also brings the RabbitMQ resource of `YAF.Aspire.Hosting` and a test fixture over `Aspire.Hosting.Testing`, from which the adapter's conformance and integration tests take their broker (decision 3); M13 delivers the rest of `14`. Row M7's exit criterion for this plan: conformance green for in-memory and RabbitMQ on every run, with RabbitMQ hosted by Aspire (Q7). Whether the claim check (`IClaimCheckStore`, `IObjectStore`, `FakeObjectStore`, `Messaging:ClaimCheckThreshold`) ships in 1.0 is an open question of plan 0028; until it is answered, a payload above the broker's limit fails the publish.
> - The owner's answer to Q8 on row M7's AWS packages is written by plan 0027's ticket T65.
> - Row M7's "idempotency table" is M9's: `yaf_idempotency` and `IIdempotencyDbContext` come with `IdempotencyMiddleware` and `[Idempotent]`, as the amendment of 2026-11-27 says (the owner's answer to Q3).
>
> Of row M7, and of what the amendments above give M7, plan 0027 does not build (Q1):
>
> - **Plan 0028:** what is listed above for it; from `09` §5, `TenantKey.For`, with the first keys that need it (the claim check's object keys if plan 0028 keeps the claim check in 1.0, otherwise the first later plan that builds an object key or a cache key); from `06` §6, `Messaging:AllowUnordered` with its startup error, handing a delay to a transport with `NativeDelay`, checking `Inbox:Retention` against the broker's redelivery horizon, and the TLS check of a broker endpoint. Until then the relay holds every delayed row itself.
> - **M8:** jobs, cron, process managers and `[NoTransaction]`; the job part of `12` §9's span tree; from `16` §3, `Registration`, `RegistrationProcess`, `SubmitRegistration`, the seat flow and `SessionCancelledV2`.
> - **M9:** the admin endpoint over `IOutboxAdmin`; controllers for `Registrations` (`16-reference-sample.md` §3).
> - **M10:** deleting published outbox rows after `Outbox:Retention` and inbox rows after `Inbox:Retention`, with the retention job; `YAF2003`, `YAF2004` and `[AllowPersonalData]` (`06-messaging.md` §5).
> - **M12:** `[AuditRead]` on `GetAttendee`; export and erasure of attendees. **M13:** the `yaf` CLI's outbox commands, the AppHost and the end-to-end tests.
> - `Telemetry:CaptureMessagePayloads` (`10` §2) is left out: no section says what it does, and no span or log captures a payload.

> **Amended 2026-12-11**, by the owner's triage of 2026-12-11 on #1551 (`specs/0029-messaging-followups/plan.md`, "Where each item goes"; T1). No scope changes. Beyond what the amendment above lists for it, plan 0028 also settles:
>
> - (i) that the producer's topic comes from `Messaging:App` and `Messaging:Service` and the consumer's from the event's wire name, and that a mismatch between them is silent today (`06-messaging.md` §6);
> - (ii) whether "finished or returned" on stop (`06-messaging.md` §6.2, §7) lets a transport abandon a handler that ignores cancellation, and that a subscription's `DisposeAsync` returns only after the last settlement is recorded;
> - (iii) that a partition key reaches a transport as `<tenant id>:<key>`, with up to 237 characters (`06-messaging.md` §3.1, amendment of 2026-12-11), within the broker's limits.

> **Amended 2026-12-09**, by the owner's answer of 2026-12-09 to Q8 (`specs/0027-messaging-core/plan.md`, decision log; deviation 2; ADR-0043): row M7 no longer delivers the AWS SNS/SQS adapter, `YAF.Storage.AwsS3` or `YAF.Cryptography.AwsKms`, nor the SNS/SQS part of its exit criterion; row M13 no longer delivers the opt-in LocalStack. They join §6. The KMS wrap of subject keys, which the amendment of 2026-12-07 hands from M6 to M7, goes with `YAF.Cryptography.AwsKms`: in 1.0 subject keys stay wrapped by the key ring and keys come from configuration, as M6 built them.

> **Amended 2026-12-12**, by the owner's answers of 2026-12-12 to Q1 and Q5–Q10 and the owner's amendment of 2026-12-12 (`specs/0028-messaging-rabbitmq/plan.md`, decision log; ADR-0046; deviations 1–11). M7's second plan is plan 0028:
>
> - **What it builds:** `YAF.Messaging.RabbitMq` over `RabbitMQ.Client`, with topology by convention and `Provision` by default (`06-messaging.md` §6; ADR-0046 supersedes ADR-0012 decision 9 in part), order by single active consumer and retry in place (§6.1), publisher confirms, the stop rule, and its conformance run; the outbox wake-up through `LISTEN/NOTIFY` on `ConnectionStrings:<name>-direct` only, with polling otherwise (`05-persistence.md` §10; ADR-0046 supersedes ADR-0012 decision 4 in part); `YafRabbitMqFixture` over Testcontainers in `YAF.Testing.Integration`; `AddYafRabbitMq` of `YAF.Aspire.Hosting`; the sample's transport switch with its CI job, its cross-service tests over one broker, a first AppHost with PostgreSQL, RabbitMQ, the migrators and the APIs, and its end-to-end tests under that AppHost.
> - **Replaced:** the amendment of 2026-12-09 gave plan 0028 a test fixture over `Aspire.Hosting.Testing` and an exit with "RabbitMQ hosted by Aspire". By the owner's amendment of 2026-12-12, tests take RabbitMQ from Testcontainers, and Aspire runs the sample, by hand and in its end-to-end tests. Row M7's exit criterion for plan 0028 reads: conformance green for in-memory and RabbitMQ on every run, RabbitMQ started by Testcontainers; switching the sample between transports changes configuration only; `Registrations` consumes `SessionPublishedV1` over one broker; the sample runs under its AppHost with RabbitMQ and its end-to-end tests pass.
> - **Items (i)–(iii) of the amendment of 2026-12-11, settled:** (i) the producer publishes to `<Messaging:App>.<Messaging:Service>.events` and a consumer binds to the first two segments of the wire name; an event published under another service's name is a warning at start (log 5013), not an error (Q9). (ii) A transport never abandons a handler: disposal returns after the last settlement is recorded, and the host's shutdown timeout bounds a handler that ignores cancellation (`06-messaging.md` §7). (iii) On RabbitMQ the partition key `<tenant id>:<key>` travels in a header, which has no length limit there.
> - **Moved:** the claim check, its conformance case and `TenantKey.For` after 1.0, with the first object store or the first key that needs it (Q1; §6 below); `Messaging:AllowUnordered` and handing a delay to a transport with `NativeDelay`, to the transport that needs them (Q5, Q6); the lease fallback and `IDistributedLock` to M8, with `ISingletonWorker` (Q7).
> - **Brought forward from M13:** `AddYafRabbitMq`, the first sample AppHost and the sample's end-to-end tests (deviation 11). Row M13 keeps the rest of `14`: `AddYafService`, `AddYafDevSecrets`, `AddYafDevIssuer`, the storage emulator, the templates and the `yaf` CLI. Until the development issuer, the AppHost passes the `dotnet user-jwts` key to the APIs (Q10).

> **Amended 2026-12-15**, by the owner's answers of 2026-12-15 to Q1, Q4, Q6 and Q7 (`specs/0032-jobs-cron-processes/plan.md`, decision log; deviations 1, 5, 7 and 9). M8 is two plans, as §5 allows:
>
> - **Plan 0032, the framework:** jobs with their store, runner and admin port, cron as a trigger on Cronos, process managers on the outbox, the inbox and jobs, `ISingletonWorker` with its session lock and lease lock, `[NoTransaction]`, `QuietHours`, `factory.Jobs` and `factory.Cron`, the job cases of `AsyncIdentity`, and the job part of `12` §6 and §9. Its exit: the acceptance of `07` §5, proved on the test app.
> - **Plan 0033, written after these answers:** row M8's exit criterion, the sample's registration flow with its timeout, and what the amendment of 2026-12-09 gives M8 from `16` §3: `Registration`, `SubmitRegistration`, `RegistrationProcess` with its timeout and compensation, the seat flow in Catalog, `SessionCancelledV2`, `SendSessionReminder` with quiet hours and `CloseFinishedSessions`; the tables of plan 0032 in both services; the job part of `AsyncIdentity` and of `12` §9's span tree in the sample; the audit sealer under `ISingletonWorker` (Q6; `07` §4); the articles `jobs.md`, `cron-jobs.md` and `process-managers.md`; the skill `yaf-jobs-and-processes` aligned with what was built.
> - **Framework cron jobs of M8** (Q7): `yaf.jobs.purge` (default `0 15 3 * * *`), `yaf.audit.verify` (`0 17 * * * *`) and `yaf.reencrypt` (`0 30 2 * * *`). `yaf.idempotency.purge` comes with M9; `yaf.outbox.purge`, `yaf.inbox.purge` and `yaf.retention.purge` with M10, as the amendments above place them.
> - **Replaced:** the amendment of 2026-12-07 gives M8 `Audit:VerifySchedule`. The schedule of chain verification is `Cron:Jobs:yaf.audit.verify`, its one key (Q4; `10` §2).

Dependencies: M1 → M2 → M3 → {M4, M5} → M6 → M7 → M8; M9 after M4; M10 after M6–M8; M11 after M9; M12 after M10; M13 after M9 and M12; M14 can start after M3 (CI parts and alpha prereleases) and finish last.

Parallelism: within a milestone the orchestrator runs tickets in parallel worktrees when they do not depend on each other and their `touches` do not overlap. Independent packages (the two broker adapters, the two HTTP styles, the three optional adapters of M11) are the natural candidates, each against the conformance or parity suite, whose ticket comes first and blocks them. Tickets that touch a shared file (`Directory.Packages.props`, `PublicAPI.Unshipped.txt`, `errors.approved.txt`, a migration folder) run one after another.

`1.0.0` is not a milestone of the agents' work: after M15 a maintainer cuts it with the reviewed pull request described in `17` §3. Until then `main` publishes prereleases only.

## 3. Definition of done for the whole recreation

- Every "Acceptance criteria" list in `spec/02`–`12` and `14`–`17` is satisfied and traceable to tests, apart from items that concern a package of §6.
- `docs/compliance/controls.md` has a passing test for every tenet S1–S10 and every control C-* that belongs to the 1.0 scope; controls of later packages are listed as "not shipped".
- The sample runs from a clean clone with one command and no account or secret beyond what the AppHost generates.
- `dotnet new yaf-solution` + `yaf-service` produce a running, tested service in each HTTP style (minimal APIs, controllers).
- No reference in code, docs or history to any product the specification was derived from.
- No package, option or sample code for anything listed in §6.

## 4. Open points the implementer must settle (and record)

| Topic | What to decide | Default if nothing argues otherwise |
|---|---|---|
| HTML sanitizer for `[Markup]` | Which library `YAF.Markup.HtmlSanitizer` wraps | A maintained, permissively licensed sanitizer library behind `IMarkupSanitizer` |
| API versioning package | Compatibility of `Asp.Versioning` with the pinned OpenAPI package on `net11.0` | Current stable in `YAF.Http.Versioning`; verify document-per-version support |
| Aspire AppHost project shape | SDK vs package-reference style | Whatever the current stable Aspire prescribes |
| LocalStack wiring | Own container wrapper vs community integration | Own wrapper in `YAF.Aspire.Hosting` (§`14`), opt-in; settled with `YAF.Messaging.AwsSqs` after 1.0 (§6) |
| semantic-release before 1.0.0 | Whether a never-used `stable` release branch with `main` as a prerelease branch gives `1.0.0-alpha.N` as intended | The arrangement of `17` §3; otherwise the nearest configuration that publishes only prereleases from `main` |
| Commit-safe order for the audit sealer | How the sealer knows that no transaction older than a row can still commit | Seal only rows whose transaction id is below the oldest running transaction's snapshot minimum; verify with a concurrency test |
| Partitions of append-only tables | Native declarative partitioning managed by the retention job vs an extension | Native partitioning; the maintenance role creates the next months ahead and drops expired ones |
| Read-model decryption helper | Exact shape of the query helper so that it composes with paging and projection | `ToUnprotectedListAsync()` / `FirstOrDefaultUnprotectedAsync()` over row types with `[Protected]` members |
| OpenTelemetry messaging attribute names | They are not stable | Use the current convention behind constants |
| Regulatory clause identifiers | Verify against official texts | Publish only verified identifiers; mark the rest "unverified" |
| Package id prefix reservation and licence | Owner's decision | MIT; `YAF.` prefix |
| Merge queue | Whether the repository's GitHub plan offers the merge queue, and how it combines with code-owner review and auto-merge | Use it when available; otherwise require branches to be up to date before merging and let auto-merge serialise |
| Sub-issues and issue dependencies | Whether sub-issues and "blocked by" links are available through the API the scripts use | Use them; otherwise a task list in the epic and a `Blocked by: #n` line in the ticket body, read by `factory-status.yml` |
| Branch rules | Rulesets vs classic branch protection: required checks, code-owner review with no general approval count, the release app's bypass, pinning the gate workflows to the base branch | Rulesets; verify each rule with the trial pull requests of M0 |
| Agent identity for local work | How a local session obtains a `yaf-factory` installation token without a long-lived secret on disk | A short-lived token minted from the app's key held in the operating system's credential store; a machine user with a fine-grained token as the fallback |
| CI reviewer and secrets | Whether commands the reviewing agent runs can read the model API key, and how to limit that | Environment `factory-review` with a spend-limited key and no other secret; verify against the action's documentation |
| Claude Code specifics | Agent definition fields, worktree isolation, headless flags and the review action's inputs change between versions | Take them from the current documentation when installing the kit; record the versions verified against |
| Docs hosting of `type` URIs for problem details | Whether a public error-doc site exists | `urn:yaf:error:<code>` until an app configures a base URI |

Settled elsewhere and therefore not open: the test libraries (ADR-0018), the cron library and the policy for later .NET versions (ADR-0003), the dispatcher (ADR-0009), `[Union]` support on `Result` (ADR-0031; `specs/0006-core/plan.md`, decision log Q3).

> **Amended 2026-12-01**, by the owner's decisions of 2026-12-01 (`specs/0016-m3-maintenance/plan.md`, decision log): the row "`[Union]` support on `Result`" moves from the table to the sentence above.

> **Amended 2026-12-07**, by the owner's decisions of 2026-12-07 (`specs/0023-data-protection-audit/plan.md`, decision log Q7): the row "Commit-safe order for the audit sealer" is settled. Each audit row records the id of the transaction that wrote it in `xact_id` (`bigint`). The sealer takes, under an advisory transaction lock, only rows with `xact_id` below `pg_snapshot_xmin(pg_current_snapshot())::text::bigint`, ordered by `(xact_id, id)`. The write path takes no lock (`05-persistence.md` §7).

## 5. Suggested first plans

`0001-repository-skeleton` (M0, done by hand with the human owner; its plan is the kit's install checklist and the trial pull requests that prove the gates), `0002-results-and-errors`, `0003-typed-ids`, `0004-domain-building-blocks`, `0005-thin-slice`, then one plan per row of §2 (split M6, M7 and M9 into two or three plans each). Each folder holds `plan.md` and, where needed, `research.md`. A plan cites the requirements it implements by file and section of `specs/0000-framework/`, maps each acceptance criterion to a ticket and a test level, and ends with the Tickets table: key, title, sections, depends on, touches, expected tier, size estimate, failing test first, verification command. The implementation is reviewed against the specification, the merged plan and the ticket. The requirements are not copied into a second spec.

> **Amended 2026-11-24**, by the owner's decision of 2026-11-20 (`specs/0005-repository-skeleton/plan.md`, decision log Q2). The folder names above are suggestions; a plan's folder takes the next free number under `specs/`. The factory's own plans took 0001–0004, so M0's plan is `0005-repository-skeleton`.

Slice for small pull requests: a ticket is one concern that fits the soft size limit, names the failing test it starts with, and leaves the repository green when merged. A generator, its analyzer and its documentation are three tickets, not one. Dependent tickets are stacked and merge in order.

## 6. After 1.0

Planned for later releases, each through the full process (its own spec, plan and tickets) and each as an addition that breaks nothing:

| Addition | Spec sections that already describe it | Needs first |
|---|---|---|
| `YAF.Messaging.AzureServiceBus`, with the Service Bus emulator in `YAF.Aspire.Hosting` | `06`, `14` | The transport conformance suite (M7) |
| `YAF.Storage.AzureBlob`, `YAF.Cryptography.AzureKeyVault` | `06`, `05` §6 | The object-store and key-provider contract tests |
| `YAF.Messaging.AwsSqs`, with the opt-in LocalStack resource in `YAF.Aspire.Hosting`, the template option `--aws` and the CI rows that need the LocalStack token | `06`, `14`, `15`, `17` | The transport conformance suite (M7) |
| `YAF.Storage.AwsS3`; `YAF.Cryptography.AwsKms`, with the KMS wrap of subject keys | `01` §2.3, `05` §6, `09` §6 | The object-store and key-provider contract tests |
| `YAF.Persistence.EfCore.PostgreSql.AwsRds` | `01` §2.3 | `YAF.Persistence.EfCore.PostgreSql` (M3) |
| `YAF.Http.FastEndpoints` | `08` | The parity suite (M9), widened to a third style |
| Privacy coordinator bounded context: data subject request aggregate and orchestration across services, with a `Privacy` service in the sample | `11`, `16` | `IDataSubjectOperations` (M12), `YAF.Privacy.EfCore` (M10) |
| Incident register (`IIncidentRegister`), `DecisionRecord` | `11`, `13` | `YAF.Privacy.EfCore` |
| `YAF.AI` | `13` | Redaction and classification (M5, M10) |

Third-party mediator adapters are not on this list: they were decided against (ADR-0003, ADR-0009).

> **Amended 2026-12-09**, by the owner's answer of 2026-12-09 to Q8 (`specs/0027-messaging-core/plan.md`, decision log; deviation 2; ADR-0043): the three AWS rows join this table.
