# 10 — Configuration

## 1. Rules

1. **Typed options are the only access path.** Application and infrastructure code injects `IOptions<T>` / `IOptionsMonitor<T>`. `IConfiguration` is used only in composition roots and `Add*` extensions. Analyzer `YAF10001` flags `IConfiguration` injected elsewhere; `Environment.GetEnvironmentVariable` is a banned API outside composition roots.
2. **Every options class is validated at startup.** Registration goes through one helper:

```csharp
services.AddYafOptions<OutboxOptions>("Outbox");
// = AddOptions<T>().BindConfiguration(section).Validate with the source-generated validator .ValidateOnStart()
```

   Each options class has a `[OptionsValidator] partial class <Name>Validator : IValidateOptions<T>` using data annotations, `[ValidateObjectMembers]`, `[ValidateEnumeratedItems]`, plus hand-written cross-field checks. Async checks that need I/O (does the topic exist, is the key usable) are `IStartupCheck`s, not validators.
   `interface IStartupCheck { string Name { get; } ValueTask<StartupCheckResult> RunAsync(CancellationToken ct); }` with `StartupCheckResult.Ok()` / `.Failed(message, configurationKey?)`.
3. **All failures are reported together.** `StartupChecks` runs after the container is built and before the server listens: options validation and every `IStartupCheck`. The host logs each failure with its configuration key and exits non-zero. There is no degraded start.
4. **Secrets are never defaults and never in committed files.** A member that holds a secret is marked `[SecretData]`; a test in the template asserts that no `[SecretData]` option has a non-null default and that committed `appsettings*.json` files contain no value for one. Secrets come from user secrets (Development), environment variables, or a vault provider added by the app.
5. **Precedence** is the host default: `appsettings.json` < `appsettings.{Environment}.json` < user secrets (Development) < environment variables < command line. The environment is selected only by `DOTNET_ENVIRONMENT` / `ASPNETCORE_ENVIRONMENT`.
6. **Reloadable vs fixed.** Options are fixed for the process unless documented as reloadable (rate limits, cron schedules, log levels, feature flags, sampling). Reloadable options use `IOptionsMonitor<T>`; a reload that fails validation is rejected and logged, the previous value stays.
7. **Pluggable providers use keyed services.** `Messaging:Transport`, `Storage:Provider`, `Encryption:KeyProvider` name a key; each adapter registers itself under its key; a missing registration is a startup failure naming the package to reference.
8. **Configuration binding and options validation are source generated** (`EnableConfigurationBindingGenerator`): no reflection at startup, and binding errors surface at build time.

   > **Amended 2026-12-05**, by the owner's decisions of 2026-12-05 (`specs/0020-configuration-observability/plan.md`, decision log Q4): the binding generator cannot intercept a call inside the generic `AddYafOptions<T>`, so the call shape `AddYafOptions<T>("Section")` stays and binds with the configuration binder at run time, once at startup; a value that does not convert fails startup naming its key. Validation stays source generated (`[OptionsValidator]`). ADR-0038 supersedes the binding sentence of ADR-0017 decision 2 the same way.
9. **No option weakens authentication.** There is no setting that accepts unsigned tokens or skips token validation; local runs use signed development tokens (`09-security.md` §3).

## 2. Configuration sections

Every section is documented in the package's article and in `docs/articles/configuration-reference.md`, which is **generated** from the options classes (name, type, default, required, secret, reloadable, description from XML docs). A CI step fails when the generated file differs from the committed one.

| Section | Options class | Package |
|---|---|---|
| `Yaf:Service` | `ServiceOptions` (`App`, `Name`, `Code`, `Version`) | Application |
| `Auth:Jwt`, `Auth:ApiKey`, `Auth:StepUp` | `JwtAuthOptions`, `ApiKeyAuthOptions`, `StepUpOptions` | Http |
| `Tenancy` | `TenantResolutionOptions` | Http |
| `Http`, `Cors`, `RateLimiting`, `ApiDocs` | `HttpOptions`, `CorsOptions`, `RateLimitingOptions`, `ApiDocsOptions` | Http |
| `Encryption` (`KeyProvider`, `Keys:<purpose>:<id>`, `Current:<purpose>`, `AllowEphemeralKey`, `SubjectKeyCacheSeconds`); purposes: `encryption`, `lookup`, `redaction`, `api-key-pepper`, `messaging`, `audit` | `EncryptionOptions` | Infrastructure |
| `Redaction` (`Hmac:KeyId`, `Hmac:Key`) | `RedactionOptions` | Infrastructure |
| `Messaging` (`Transport`, `Topology`, `ClaimCheckThreshold`, `ShutdownGrace`, `MaxConcurrency`), `Messaging:RabbitMq` | `MessagingOptions` + per-transport | Infrastructure + adapters |
| `Outbox` (incl. `OnParked` per event type), `Inbox`, `Idempotency` | `OutboxOptions`, `InboxOptions`, `IdempotencyOptions` | Infrastructure |
| `Jobs`, `Cron` | `JobsOptions`, `CronOptions` | Infrastructure |
| `Persistence` (`RowLevelSecurity`, `CommandTimeout`, `Paging:MaxLimit`) | `PersistenceOptions` | Persistence.EfCore |
| `Audit` (`Anchor`, `VerifySchedule`, `SealLagThreshold`) | `AuditOptions` | Persistence.EfCore |
| `Privacy` (`IpTruncation`, `Retention`) | `PrivacyOptions` | Privacy |
| `Storage` | `StorageOptions` | Infrastructure + adapters |
| `Telemetry` (`Sampling`, `LogBuffering`, `CaptureMessagePayloads`) | `TelemetryOptions` | Infrastructure |
| `Security` (`AcknowledgedUnsafe`, `OutboundUrlPolicy`) | `SecurityOptions` | Infrastructure |

Sections of packages planned for a later release (`Messaging:AwsSqs`, `Storage:AwsS3`, `Aws:LocalStack` with `Enabled`, `Endpoint` and `Region`, `Messaging:AzureServiceBus`, `Storage:AzureBlob`, `Privacy:Dsr`, `Ai`) are added with those packages.

> **Amended 2026-12-09**, by the owner's answer of 2026-12-09 to Q8 (`specs/0027-messaging-core/plan.md`, decision log; deviation 2; ADR-0043): `Messaging:AwsSqs`, `Storage:AwsS3` and `Aws:LocalStack` move from the table to the sentence above, with the AWS adapters.

> **Amended 2026-12-09**, by the owner's answer of 2026-12-09 to Q10 (`specs/0027-messaging-core/plan.md`, decision log; deviation 9). M7's first plan binds these keys of rows `Messaging`, `Outbox` and `Inbox`: `Messaging:App` and `Messaging:Service` (required when `AddYafMessaging` is called), `Messaging:Transport` (required), `Messaging:Topology`, `Messaging:ShutdownGrace` (20 s), `Messaging:MaxConcurrency` (8), `Messaging:InMemory:MaxDeliveries` (5); `Outbox:PollInterval` (2 s), `Outbox:BatchSize` (100), `Outbox:MaxAttempts` (20), `Outbox:ClaimDuration` (1 min), `Outbox:LagThreshold` (1 min, the readiness threshold of `12-observability.md` §6), `Outbox:Retention` (7 days), `Outbox:OnParked:<type>`; `Inbox:Retention` (14 days), `Inbox:MaxDeliveries` (10, used only on a transport without `DeadLetter`). A migrator host skips the checks of the required messaging keys, but still checks any messaging value it is given against its range. `Messaging:ClaimCheckThreshold` comes with M7's second plan if the claim check ships in 1.0, `Idempotency` with M9 (`18-build-plan.md` §2). `Telemetry:CaptureMessagePayloads` is left out: no section says what it does.

> **Amended 2026-12-09**, by the owner's decision of 2026-12-09 (`specs/0027-messaging-core/plan.md`, decision log; deviation 18): "A migrator host validates none of them" read as more than the plan builds. A migrator host does not require `Messaging:App`, `Messaging:Service` or `Messaging:Transport`, but the generated validator of each section runs in every host, so a value that is set is still checked against its annotation. The defaults pass.

> **Amended 2026-12-12**, by the owner's amendment of 2026-12-12 and the owner's answer of 2026-12-12 to Q1 (`specs/0028-messaging-rabbitmq/plan.md`, decision log; ADR-0046; deviations 4, 9 and 10):
>
> - Row `Messaging:RabbitMq` (`RabbitMqTransportOptions`, in `YAF.Messaging.RabbitMq`) has four keys: `Messaging:RabbitMq:ConnectionName` (default `rabbit`), `Messaging:RabbitMq:MaxDeliveries` (10), `Messaging:RabbitMq:RetryDelay` (5 s) and `Messaging:RabbitMq:MaxMessageBytes` (16 777 216). The broker's URI is the connection string `ConnectionStrings:<ConnectionName>`, by default `ConnectionStrings:rabbit`, the name the AppHost's RabbitMQ resource injects (`14-dev-host-and-templates.md` §1). A connection string is not an option and has no line in the generated reference.
> - `Messaging:Topology` defaults to `Provision` in every environment; `Validate` and `None` are opt-ins (`06-messaging.md` §6). ADR-0046 supersedes ADR-0012 decision 9 in part: its default of `Provision` in Development and tests and `Validate` elsewhere. A broker account in production therefore needs the right to create the exchanges and queues, or the deployment sets `Validate`.
> - `Messaging:ClaimCheckThreshold` comes with the claim check, after 1.0 (`06-messaging.md` §5).

> **Amended 2026-12-05**, by the owner's decisions of 2026-12-05 (`specs/0020-configuration-observability/plan.md`, decision log Q5) and the plan approved by the owner on 2026-12-04 (deviations 1, 5 and 6):
>
> - The generated reference is `docs/reference/configuration-reference.md`, since `docs/reference/` holds the generated pages and `docs/articles/` the hand-written ones (`17-ci-release-docs.md` §5). The owner treats a file path as not a decision: ADR-0017 decision 8 is not superseded, and its path reads as `docs/reference/configuration-reference.md` from now on.
> - Row `Persistence`: the switch is `DisableRowLevelSecurity` (`Persistence:DisableRowLevelSecurity`), `false` by default, an unsafe option (`09-security.md` §9). What it changes is in `05-persistence.md` §4.
> - Row `Security`: `SecurityOptions` is in `YAF.Application`, beside the unsafe-options check, which must also run in a host with `YAF.Http` and no `YAF.Infrastructure`.
> - Row `Telemetry`: `Telemetry:LogBuffering` is bound by `YAF.Http` (`LogBufferingOptions`), since per-request buffering is HTTP's; `TelemetryOptions` in `YAF.Infrastructure` holds `Sampling`.

> **Amended 2026-12-07**, by the owner's decisions of 2026-12-07 (`specs/0023-data-protection-audit/plan.md`, decision log Q1 and Q2; deviation 6): row `Audit` also has `SealInterval` (default 5 seconds), the interval of the audit sealer's loop; `SealLagThreshold` keeps its default of 1 minute (`05-persistence.md` §7). M6 binds these two. `Anchor` comes with the first anchor adapter and `VerifySchedule` with the cron trigger of M8, each with its reader; until then the table anchor is the default `IAuditAnchor`.

> **Amended 2026-12-15**, by the owner's answer of 2026-12-15 to Q4 (`specs/0032-jobs-cron-processes/plan.md`, decision log; deviations 4 and 5):
>
> - Row `Jobs`: `Jobs:PollInterval` (2 s), `Jobs:BatchSize` (20), `Jobs:ClaimDuration` (1 min), `Jobs:MaxAttempts` (10), `Jobs:Retention` (3 days), `Jobs:LagThreshold` (1 min), `Jobs:Queues:<name>:MaxConcurrency` (4). The section is fixed for the process.
> - Row `Cron`: `Cron:TimeZone` (`UTC`), `Cron:TickInterval` (30 s), `Cron:CatchUpWindow` (1 h), and `Cron:Jobs:<name>` as a string, or with `:Schedule` and `:Enabled`. The section is reloadable (§1 rule 6; `07-jobs-and-scheduling.md` §3).
> - A row `QuietHours` (`QuietHoursOptions`, in `YAF.Application`): `QuietHours:Start`, `QuietHours:End` and `QuietHours:TimeZone`, with no default zone (`07-jobs-and-scheduling.md` §2).
> - Row `Audit` has no `VerifySchedule`. The schedule of chain verification is `Cron:Jobs:yaf.audit.verify` (default `0 17 * * * *`), its one key; this replaces what the amendment above says of `VerifySchedule`.

> **Amended 2026-12-23**, by the owner's answers of 2026-12-23 (`specs/0038-m9-http-breadth/plan.md`, "Public API, schema and error-code delta"). M9's first plan binds these keys of rows `Http`, `Cors`, `RateLimiting` and `Idempotency`:
>
> - Row `Http` (`HttpOptions`): `Http:MaxRequestBodyBytes` (1 048 576), `Http:RequestTimeout` (30 s), `Http:TrustedProxies` and `Http:TrustedNetworks` (empty), `Http:SecurityHeaders:ContentSecurityPolicy` (`default-src 'none'; frame-ancestors 'none'`), `Http:SecurityHeaders:ReferrerPolicy` (`no-referrer`), `Http:SecurityHeaders:PermissionsPolicy` (`accelerometer=(), camera=(), geolocation=(), microphone=(), payment=(), usb=()`), `Http:RequireIfMatch` (`false`).
> - Row `Cors`: `Cors:AllowedOrigins` (empty), bound by `YafCorsOptions` in `YAF.Http.Cors`, the name the plan's delta declares.
> - Row `RateLimiting` (`RateLimitingOptions`, in `YAF.Http.RateLimiting`): `RateLimiting:PerPrincipal:PermitsPerMinute` (300), `RateLimiting:PerAddress:PermitsPerMinute` (60), `RateLimiting:PerTenant:PermitsPerMinute` (unset: the named policy is off), `RateLimiting:FailedCredentials:PermitsPerMinute` (5).
> - Row `Idempotency` (`IdempotencyOptions`, in `YAF.Infrastructure.Idempotency`): `Idempotency:Retention` (24 h). The framework cron job `yaf.idempotency.purge` (default `0 45 3 * * *`) is rescheduled under the existing `Cron:Jobs:<name>`.
> - Row `Encryption`: the purposes also include `idempotency`, required only when an `[Idempotent]` command's result type has a classified member (`09-security.md` §6).
> - `ApiDocs` comes with plan 0039 (`18-build-plan.md` §2).

Connection strings use `ConnectionStrings:<name>`; under Aspire they are injected by the AppHost. Three may exist per database:

| Name | Role | Used by |
|---|---|---|
| `<name>` | runtime | The service |
| `<name>-direct` (optional) | runtime | Outbox relay, job runner and singleton workers, when `<name>` goes through a transaction-mode pooler (`05-persistence.md` §10) |
| `<name>-maintenance` | maintenance | The retention job only (`05-persistence.md` §4, §7); required when the retention job is enabled (startup check) |

The migrator worker has its own connection string with the migrator role.

> **Amended 2026-12-12**, by the owner's answer of 2026-12-12 to Q8 (`specs/0028-messaging-rabbitmq/plan.md`, decision log; ADR-0046; deviation 1): `<name>-direct` is the only connection on which the outbox relay listens for notifications, whether or not `<name>` goes through a pooler; without it the relay polls. Outside Development it needs `SslMode=VerifyFull`, as `<name>` does (`05-persistence.md` §10). ADR-0046 supersedes ADR-0012 decision 4 in part: the connection the relay listens on.

## 3. Startup diagnostics

- At Information level, once: the configuration **fingerprint** and a dump of effective options with every `[SecretData]` member masked and every member classified personal redacted. The dump is produced by the same redacting formatter as logs.
- `dotnet run -- --yaf-check` (a host extension `RunYafChecksAndExit`) builds the container, runs all startup checks and exits with the result, without listening. CI uses it for each sample service ("the config that ships is valid").

> **Amended 2026-12-05**, by the plan approved by the owner on 2026-12-04 (`specs/0020-configuration-observability/plan.md`, deviation 7): the host extension is `RunYafChecksAndExitAsync`. It returns the exit code (`Task<int>`) for the app to return from `Main` instead of ending the process: `if (args.Contains("--yaf-check")) return await app.RunYafChecksAndExitAsync();`.

## 4. Feature flags

`IFeatureFlags` (`IsEnabledAsync(name, context)`) with a default implementation over configuration (`Features:<name>`), tenant-aware targeting through an optional adapter for `Microsoft.FeatureManagement`. Flags gate endpoints (`[FeatureGate("…")]` equivalent provided as `RequireFeature("…")` metadata that works in every HTTP style) and requests (`[RequiresFeature]` marker checked by the pipeline). A disabled feature answers `404`.

## 5. Acceptance criteria

- Unit tests per options class: defaults valid or explicitly invalid-until-configured; each validation rule.
- Host tests: several invalid sections produce one aggregated failure listing all of them; `--yaf-check` exit codes; secrets absent from the startup dump; reload of an invalid value is rejected.
- The generated configuration reference is in sync (CI).
