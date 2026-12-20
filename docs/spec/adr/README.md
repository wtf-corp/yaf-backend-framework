# Architecture decision records

The decisions the YAF repository starts with. An accepted ADR is immutable except for its status; a changed decision is a new ADR that supersedes the old one (ADR-0001). Agents draft ADRs as `Proposed`; a human accepts them, by a code owner's approving review on the pull request that carries the ADR. A change under `adr/` is always in the highest risk tier (ADR-0029).

Every ADR has the sections Context, Drivers, Options considered, Decision, Consequences, **Enforcement** (the analyzer, test, CI gate or startup check that keeps the decision true) and **Guidance for agents** (the working rules that follow from it). The template is `0000-adr-template.md`.

## Foundations

| ADR | Decision |
|---|---|
| [0001](0001-record-architecture-decisions.md) | Record architecture decisions |
| [0002](0002-architecture-principles.md) | Architecture principles: bounded contexts, clean layers, transactional inside and eventual across |
| [0003](0003-technology-stack-and-dependency-policy.md) | Technology stack; own the contracts, plug the engines; dependency allow-list (row `YAF.Testing` superseded by 0033; the AWS adapters of the first release superseded in part by 0043) |
| [0033](0033-architecture-rules-in-the-testing-package.md) | ArchUnitNET as a dependency of `YAF.Testing`, for the architecture rule set; supersedes the row `YAF.Testing` of 0003 |
| [0035](0035-jwt-bearer-in-the-http-package.md) | `Microsoft.AspNetCore.Authentication.JwtBearer` as a dependency of `YAF.Http`, for bearer authentication; extends the row `YAF.Http` of 0003 |
| [0037](0037-diagnostics-middleware-in-the-http-package.md) | `Microsoft.AspNetCore.Diagnostics.Middleware` as a dependency of `YAF.Http`, for HTTP logging redaction and per-request log buffering; extends the row `YAF.Http` of 0003; guidance superseded in part by 0039 |
| [0039](0039-experimental-diagnostics-apis-in-the-http-package.md) | Experimental diagnostics APIs (`EXTEXP0013`, `EXTEXP0003`) suppressed in `YAF.Http` and its tests only; supersedes in part the guidance of 0037 |
| [0040](0040-microsoft-gen-logging-replaces-the-logging-generator.md) | `Microsoft.Gen.Logging` from `Microsoft.Extensions.Telemetry.Abstractions` replaces the `[LoggerMessage]` generator in every project that references `YAF.Http` or `YAF.Application`, apps included |
| [0004](0004-security-by-design.md) | **Security by design** (the guidance on the tenant memento interface superseded in part by 0047, for `yaf_jobs` alone) |
| [0005](0005-compliance-by-design.md) | **Compliance by design** |
| [0006](0006-repository-structure-and-packaging.md) | Repository structure and NuGet packaging (`InternalsVisibleTo` rule superseded by 0041; the AWS adapter packages superseded in part by 0043) |
| [0041](0041-internals-visible-to-allow-list.md) | `InternalsVisibleTo` names the package's own test project or a grant on an explicit allow-list; supersedes the `InternalsVisibleTo` rule of 0006; allow-list extended by 0042 |
| [0042](0042-internals-for-the-messaging-engines-and-their-test-hooks.md) | `YAF.Application` grants its internals to `YAF.Infrastructure` (the messaging engines) and `YAF.Infrastructure` to `YAF.Testing.Integration` (the test hooks); no grant is a security boundary; supersedes the allow-list of 0041 in part |

## Building blocks

| ADR | Decision |
|---|---|
| [0007](0007-domain-model-patterns.md) | Domain model patterns (the scope of "Typed ids" set by 0048) |
| [0048](0048-typed-ids-inside-a-service-plain-guids-between-services.md) | Ids are typed in every type one service owns and plain `Guid`s only in integration event contracts and adapter-private shapes; one public JSON converter in `YAF.Core` lets jobs carry typed ids; supersedes nothing |
| [0008](0008-results-and-error-catalogue.md) | Own result type and approved error catalogue (superseded by 0031) |
| [0031](0031-results-and-error-catalogue-revised.md) | Own result type and approved error catalogue, revised for M1: `[Union]` on `Result<T>` only, factories without a code parameter, `YAF3004` |
| [0009](0009-application-pipeline-and-dispatcher.md) | Application pipeline and own dispatcher behind YAF's request contracts |
| [0010](0010-persistence-tenancy-and-unit-of-work.md) | Persistence, tenancy and unit of work (the tenant filter, the framework tables and `[SharedAcrossTenants]` superseded in part by 0047, for `yaf_jobs` alone) |
| [0036](0036-tenant-settings-before-a-save.md) | Tenant settings before a save travel in a command of their own; amends item 2 of the tenant isolation of 0010 |
| [0011](0011-data-protection-at-rest.md) | Data protection at rest (the AWS KMS adapter in 1.0 superseded in part by 0043) |
| [0012](0012-messaging-outbox-inbox-and-transports.md) | Messaging: outbox, inbox, CloudEvents, pluggable transports (decision 11 superseded in part by 0043; decisions 4, 9 and 10 in part by 0046) |
| [0043](0043-aws-adapters-after-the-first-release.md) | The first release ships the in-memory and RabbitMQ transports; the AWS adapters (`YAF.Messaging.AwsSqs`, `YAF.Storage.AwsS3`, `YAF.Cryptography.AwsKms`, `YAF.Persistence.EfCore.PostgreSql.AwsRds`) and LocalStack come after 1.0; supersedes in part 0012 decision 11 and the AWS parts of 0003, 0006, 0011, 0018 and 0019 |
| [0044](0044-rabbitmq-client-in-the-rabbitmq-adapter.md) | `RabbitMQ.Client` as a dependency of `YAF.Messaging.RabbitMq` only, the vendor's client directly, with no messaging library over it; supersedes nothing |
| [0046](0046-topology-wake-up-and-claim-check-for-the-first-release.md) | `Messaging:Topology` defaults to `Provision` in every environment; the relay listens for `NOTIFY` only on `ConnectionStrings:<name>-direct`; the claim check comes after 1.0 with the first object store; supersedes in part 0012 decisions 4, 9 and 10 |
| [0013](0013-jobs-cron-and-process-managers.md) | Jobs, cron and process managers (the direct connection, the tenant of a job row and deduplication superseded in part by 0047) |
| [0047](0047-background-work-direct-connection-and-jobs-without-a-tenant.md) | The job runners listen and `ISingletonWorker` takes its session lock only on `ConnectionStrings:<name>-direct`, polling and a lease row otherwise; a job row may have no tenant, is reachable only inside an elevation and is settled outside its handler's transaction; a deduplication key holds while a job is pending or running; supersedes in part 0013, and for `yaf_jobs` alone 0010 and 0004 |
| [0014](0014-http-adapters.md) | HTTP adapters: minimal APIs and controllers (FastEndpoints later) |
| [0015](0015-identity-authentication-and-authorization.md) | Identity, authentication and authorization |
| [0016](0016-observability.md) | Observability |
| [0017](0017-configuration.md) | Configuration |
| [0038](0038-options-binding-at-run-time.md) | Options are bound at run time inside the registration helper; supersedes the binding sentence of decision 2 of 0017 |
| [0022](0022-governed-ai-use.md) | Governed AI use (package planned after 1.0) |

## Engineering

| ADR | Decision |
|---|---|
| [0018](0018-testing-strategy.md) | Testing strategy (the LocalStack consequence superseded in part by 0043) |
| [0030](0030-benchmark-library.md) | BenchmarkDotNet as the benchmark library, test-only |
| [0019](0019-local-development-host.md) | Local development host: Aspire with PostgreSQL and RabbitMQ; LocalStack opt-in (superseded in part by 0043: LocalStack after 1.0) |
| [0045](0045-test-brokers-and-the-sample-apphost.md) | Tests take a broker from Testcontainers (`Testcontainers.RabbitMq` in `YAF.Testing.Integration`); Aspire 17.0.1 only in `YAF.Aspire.Hosting`, the sample's AppHost and its end-to-end tests, with the licence of every transitive package; supersedes nothing |
| [0020](0020-versioning-and-release-automation.md) | Automatic versioning and release (GitHub example) |
| [0032](0032-nuget-restore-without-lock-files.md) | Restore NuGet packages without lock files; replaces the lock-file mechanism named in 0003 and 0020 |
| [0021](0021-documentation-and-generated-references.md) | Documentation site and generated references |

## Agentic process

| ADR | Decision |
|---|---|
| [0023](0023-agentic-development-process.md) | Agentic development process: spec → plan → tickets → code → review, separate writing and reviewing agents, human approval placed by risk (superseded in part by 0034) |
| [0024](0024-specifications.md) | Specifications, reviewed by an agent and approved by a human |
| [0025](0025-implementation-plans.md) | Implementation plans: approach, declared delta and ticket list (superseded in part by 0034) |
| [0026](0026-coding-rules-for-agents-and-humans.md) | Coding rules for agents and humans (superseded in part by 0034) |
| [0027](0027-review.md) | Review: local code review and the pull-request review in CI (superseded in part by 0034) |
| [0028](0028-agent-instructions-and-skills.md) | Agent instructions (`AGENTS.md`), skills and agent definitions |
| [0029](0029-software-factory.md) | Software factory: tickets, risk tiers and automatic merge (superseded in part by 0034) |
| [0034](0034-guard-changes-declared-by-a-plan.md) | Guard changes declared by a merged plan: exact `.editorconfig` sections and package pins are tier medium, except on `neverLowered` paths; supersedes 0029 §4 in part |

Normative detail for each building block is in `../spec/`; the ADRs hold the decision and its reasons.
