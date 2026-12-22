# 07 — Jobs and scheduling

## 1. Jobs

A job is deferred work inside one bounded context: it is stored in the service's database in the scheduling transaction and executed later by the job runner, with retries.

```csharp
[Job("catalog.send-session-reminder")]                // stable name on the row; renames are safe
public sealed record SendSessionReminder(Guid SessionId) : IJob;

internal sealed class SendSessionReminderHandler(...) : IJobHandler<SendSessionReminder>
{
    public async ValueTask<Result> HandleAsync(SendSessionReminder job, JobContext ctx, CancellationToken ct) { … }
}

public interface IJobScheduler
{
    void Schedule<T>(T job, JobOptions? options = null) where T : IJob;          // inside the current unit of work
    ValueTask ScheduleDetachedAsync<T>(T job, JobOptions? options, CancellationToken ct) where T : IJob;  // own transaction
}
public sealed record JobOptions(DateTimeOffset? NotBefore = null, int? MaxAttempts = null, string? Queue = null,
                                string? DeduplicationKey = null, TimeSpan? Timeout = null);
```

- `Schedule` adds a row to `yaf_jobs` in the current unit of work: a failed command schedules nothing.
- The row captures the tenant, the correlation id, the trace context and the **initiator**: the user who scheduled the job (or the initiator of the work that scheduled it), when there is one. A job runs in the tenant it was scheduled in, origin `job`, with `Actor` = the service's system principal and `Initiator` = the stored reference. It never runs *as* the user: the user may have lost their rights since, and the initiator grants nothing. A job never sets its own context. To schedule for another tenant, a cron job uses `CronContext.ForEachTenantAsync` (§3); application code cannot create an execution context (`IExecutionContextScopeFactory` is internal to the framework; analyzer `YAF4004`).
- A job handler is an entry point: it may dispatch requests through `IDispatcher`, and then only `[SystemOnly]` ones. A handler that needs the initiating user's present rights asks `IPrivilegeSource` for that user explicitly.
- `DeduplicationKey`: a second schedule with the same key while one is pending is a no-op (unique partial index).
- Payloads are JSON, classified like any contract; `[SecretData]` members are refused. Keep payloads to ids. Strings in a payload pass the same check as command input (control characters and invalid Unicode are refused at scheduling; nothing is rewritten). A payload with classified members is encrypted at rest with key-ring purpose `messaging`.
- `yaf_jobs` carries `tenant_id` and is under row-level security; the runner works under the system principal with an audited standing elevation, since it claims rows of every tenant.

`yaf_jobs`: `id`, `tenant_id`, `name`, `queue`, `payload`, context columns (initiator, correlation id, trace context), `not_before`, `attempts`, `max_attempts`, `claimed_by`, `claimed_until`, `last_error`, `dedup_key`, `created_at`, `completed_at`, `status` (`pending|running|succeeded|failed|parked`).

> **Amended 2026-12-15**, by the owner's answers of 2026-12-15 to Q2 and the owner's acceptance of deviation 10 on 2026-12-15 (`specs/0032-jobs-cron-processes/plan.md`, decision log; deviations 2 and 10; ADR-0047):
>
> - `tenant_id` is nullable. A job without a tenant (a cron occurrence, maintenance work) is scheduled only inside an elevation; outside one the scheduler throws. The policy `yaf_tenant` matches a null to no tenant, so such a row is reachable only inside an elevation. The runner settles it from its own scope after the handler's unit of work has committed, not in it: the one exception to "the job's completion commits together" (§1.1). The isolation policy is unchanged; `yaf_jobs` is marked `[SharedAcrossTenants]` and the job stores' tenant predicate takes the place of the tenant filter (`05-persistence.md` §4).
> - `yaf_jobs` also has `timeout` (interval, nullable; `JobOptions.Timeout`) and `claim_no` (§1.1).
> - A deduplication key is held by an **open** row, `pending` or `running`, not only by a pending one: a second schedule with the key of an open row is a no-op, also while the first job runs. The unique index is over `(tenant_id, name, dedup_key)` where `status in ('pending', 'running')` and `dedup_key` is not null, nulls not distinct. A `succeeded`, `failed` or `parked` row holds no key. Requeueing a parked job whose key an open row holds is refused with `core.jobs.duplicate_open`: the open job does the work. Two partial indexes serve the claim: `(queue, not_before, id)` where `status = 'pending'`, and `(queue, claimed_until)` where `status = 'running'`.
> - Actor names: the runner claims as `Principal.System("job-runner")` under one standing elevation of reason `job-runner`. A job runs with origin `job` as `Principal.System("job:<name>")`, a row of queue `cron` with origin `cron` as `Principal.System("cron:<name>")` and no tenant; tenant, correlation id and initiator come from the row. A job name is at most 189 characters, so that `system:job:<name>` fits the 200-character actor columns of the audit, business-event and security-event tables; a longer one fails the start.

> **Amended 2026-12-22**, by ADR-0048, accepted by the owner on 2026-12-21, and the owner's decision of 2026-12-20 (`specs/0036-typed-ids/plan.md`, decision log): a job carries the service's typed ids, so the example job reads `public sealed record SendSessionReminder(SessionId SessionId) : IJob;` and its handler takes `job.SessionId` without converting it. The sample's job of this example is `SessionReminder(SessionId SessionId)`, stored as `catalog.send-session-reminder`. A job may be `public` or `internal`. The payload is written through `TypedIdJsonConverter<TId>` of `YAF.Core` (`02` §3) as the same guid string as before, so a row scheduled with a `Guid` is read with the typed id. `YAF2009` reports a raw `Guid` id in a job of either accessibility (`02` §3).

### 1.1 The runner

`JobRunner` (hosted service per queue; default queue `default`, plus `cron` and `maintenance`):

- Claims with `FOR UPDATE SKIP LOCKED` (as the outbox does), bounded by `Jobs:<queue>:MaxConcurrency`.
- Runs the handler in its own scope, rebuilt execution context and unit of work (domain events, outbox writes and the job's completion commit together).
- Extends `claimed_until` (heartbeat) while the handler runs; a crashed instance's jobs become claimable when the claim expires.
- On failure: `attempts + 1`, backoff with jitter; after `max_attempts` (default 10) → `parked`, event `yaf.jobs.parked`, health degraded. `IJobAdmin` lists, requeues and cancels.
- A handler can return `JobErrors.Retry(after)` or `JobErrors.Abandon` to control the outcome explicitly.
- Succeeded rows are kept for `Jobs:Retention` (default 3 days) for diagnosis, then purged.
- Wake-up and metrics mirror the outbox (`yaf.jobs.pending`, `yaf.jobs.lag`, `yaf.jobs.duration`, `yaf.jobs.failed`, `yaf.jobs.parked`), including the rule for poolers: `LISTEN/NOTIFY` is used only on a session-mode connection (`ConnectionStrings:<name>-direct` when the main one goes through a transaction-mode pooler), with polling as the fallback.

Handlers must be idempotent: a job may run more than once (claim expiry while still running). The `JobContext` exposes `Attempt` and `JobId`; using `JobId` as an idempotency key for external calls is the documented pattern.

> **Amended 2026-12-15**, by the owner's answers of 2026-12-15 to Q3 and Q4 and the owner's decisions of 2026-12-15 on lost claims and on `Retry` (`specs/0032-jobs-cron-processes/plan.md`, decision log; deviations 3, 4 and 11; ADR-0047):
>
> - The concurrency key is `Jobs:Queues:<queue>:MaxConcurrency` (default 4), so that a queue's name cannot collide with a setting of `Jobs`. `default`, `cron` and `maintenance` always run; a further queue runs when `Jobs:Queues:<name>` configures it. The queue `cron` is reserved for the cron trigger (§3).
> - The runners listen for `NOTIFY yaf_jobs` only on `ConnectionStrings:<name>-direct`, whether or not a pooler is in front of the main connection, and poll otherwise, as the outbox relay does (`05-persistence.md` §10).
> - **Claims.** `claimed_by` is `job-runner:<queue>:<instance>`. A claim takes due `pending` rows and `running` rows whose claim expired. It is identified by its holder and its claim number: `claim_no` grows by one with every claim and counts nothing toward `max_attempts`. Every settling statement changes a row only while it is `running` with that holder and claim number. A runner that lost its claim therefore changes nothing, and a completion that finds the claim lost rolls the handler's unit of work back. At stop the runner claims no more, waits for its running handlers within the host's shutdown timeout and releases the claims it still holds.
> - **Outcomes.** Success: `succeeded`, `completed_at`. `JobErrors.Retry(after)` is a reschedule, not a failure: `pending` again with `not_before = now + after`, `attempts` unchanged, `last_error` untouched; a job is never parked for asking to continue (the owner's decision of 2026-12-15). `JobErrors.Abandon`: `failed`, no retry, no parking. A payload string the input guard refuses: parked at once (`04-application.md` §6). Any other failure or exception: `attempts + 1`, `not_before` after the backoff, `last_error` with the exception's type and the error codes only; at `max_attempts`: `parked`, the security event `jobs.parked` (`09-security.md` §8). A row keeps its deduplication key through every outcome; only an open row holds it against a new schedule (§1).
> - **A lost claim is an attempt** (the owner's decision of 2026-12-15; deviation 11). Taking over a row whose claim expired adds one to `attempts`, since a job that kills its process never records its failure and would otherwise be claimed again without end. A row claimed with `attempts` at `max_attempts` is parked without being run. A `Retry` and the release of a claim at stop are not attempts.

## 2. Delays and timeouts

`JobOptions.NotBefore` is the framework's portable delay. It also backs process manager timeouts and long message delays on transports without native support.

`QuietHours` (in `YAF.Application.Scheduling`) computes "not before" outside a configured window in a configured IANA time zone (`QuietHoursOptions`: `Start`, `End`, `TimeZone` — no default zone; the option is required when the feature is used).

## 3. Cron jobs

```csharp
[CronJob("catalog.close-finished-sessions")]
internal sealed class CloseFinishedSessions(...) : ICronJob
{
    public async ValueTask<Result> ExecuteAsync(CronContext ctx, CancellationToken ct) { … }
}
```

```json
{ "Cron": { "TimeZone": "UTC", "Jobs": {
    "catalog.close-finished-sessions": { "Schedule": "0 */15 * * * *", "Enabled": true },
    "yaf.retention.purge": "0 0 3 * * *" } } }
```

- A cron job is a **trigger**: on each tick (default every 30 s) every instance computes due occurrences per job and tries to insert `(job_name, scheduled_for)` into `yaf_cron_occurrences` together with a `yaf_jobs` row (queue `cron`) in one transaction. The unique index picks one winner; no leader election.
- Catch-up: occurrences missed while no instance ran are collapsed to the latest one within `Cron:CatchUpWindow` (default 1 h); older ones are recorded as skipped.
- A cron job runs with `Principal.System("cron:<name>")` and **no tenant**. Tenant-owned data is invisible to it (filters and row-level security fail closed) unless it explicitly elevates. The documented pattern is fan-out: under a cross-tenant elevation, list the tenants or work items, then call `CronContext.ForEachTenantAsync(tenantIds, schedule)`, which runs the `schedule` delegate once per tenant inside that tenant's execution context (still as the cron job's system principal) so that it can `Schedule` an ordinary job there. This is the only way application code reaches another tenant's context; the factory behind it is not public.

  > **Amended 2026-12-17**, by the owner's decision of 2026-12-16 (`specs/0034-m8-followups/plan.md`, T1; #1720): a tenant whose delegate or unit of work fails rolls back alone, and the other tenants commit. The cron job then fails and is retried, and the retry runs the delegate again for every tenant listed, those that committed included. The delegate must therefore be idempotent per tenant.
- A cron job, like a job handler, may dispatch `[SystemOnly]` requests.
- Startup validation: every configured name has a registered job, every registered job has configuration or `[CronJob(DefaultSchedule = …)]`, every expression parses. Expressions are parsed and their occurrences computed by Cronos (five- and six-field expressions, `*`, lists, ranges, steps, `L`, `W`, `#`, `?`; daylight-saving transitions handled in the configured zone). The library is referenced only by `YAF.Infrastructure` and hidden behind YAF's `CronSchedule` type, so no application code sees it.
- Framework cron jobs: `yaf.outbox.purge`, `yaf.inbox.purge`, `yaf.jobs.purge`, `yaf.idempotency.purge`, `yaf.audit.verify`, `yaf.retention.purge`, `yaf.reencrypt`. Each is registered by the feature that needs it and can be rescheduled or disabled in configuration.

> **Amended 2026-12-15**, by the owner's answers of 2026-12-15 to Q4, Q5 and Q7 (`specs/0032-jobs-cron-processes/plan.md`, decision log; deviations 6 and 9):
>
> - The fan-out is `ForEachTenantAsync(IReadOnlyCollection<TenantId> tenants, Func<TenantId, IJobScheduler, CancellationToken, ValueTask> schedule, CancellationToken ct)`. The delegate receives the tenant, that tenant's scheduler and a token, and runs once per tenant in a scope and unit of work of its own, in that tenant's context, as the cron job's system principal. The cron job's own scheduler belongs to a scope without a tenant.
> - The trigger works as `Principal.System("cron-trigger")` under one standing elevation of reason `cron-trigger`. `Cron` is reloadable (`10-configuration.md` §1 rule 6): the trigger reads `IOptionsMonitor<CronOptions>.CurrentValue` on each tick, so a changed schedule, time zone or `Enabled` holds from the next tick, and an invalid reload is rejected while the last valid value stays.
> - A cron job with no recorded occurrence starts at its next one, so a first deploy triggers nothing from the past. `yaf_cron_occurrences` has `job_name`, `scheduled_for` (together the key), `status` (`triggered` or `skipped`), `job_id` and `created_at`. Jitter (`H`) and macros are refused.
> - A cron job name is at most 188 characters, so that `system:cron:<name>` fits the 200-character actor columns (§1); a longer one fails the start.
> - Framework cron jobs of M8 (Q7): `yaf.jobs.purge` (default `0 15 3 * * *`), `yaf.audit.verify` (`0 17 * * * *`) and `yaf.reencrypt` (`0 30 2 * * *`); the other four as `18-build-plan.md` §2 places them. A host that has the feature and calls `AddYafJobs` runs them on their default schedules; `Cron:Jobs:<name>` reschedules one and `Cron:Jobs:<name>:Enabled = false` turns it off. `yaf.jobs.purge` removes `succeeded` and `failed` jobs older than `Jobs:Retention`, and cron occurrences older than it except the latest recorded occurrence of each job, which the catch-up rule reads.

## 4. Singleton background work

`ISingletonWorker` runs a loop on exactly one instance at a time, with automatic takeover; used sparingly (the relay and runners do not need it; the audit chain sealer of `05-persistence.md` does). The guard is a session-level PostgreSQL advisory lock, which needs a session-mode connection: the worker takes it on the direct connection string (`ConnectionStrings:<name>-direct`) when the main one goes through a transaction-mode pooler. When no session-mode connection is configured, the guard is a lease row in `yaf_leases` (owner, expiry, renewed on each heartbeat; takeover after expiry) instead. A worker's work must tolerate a brief overlap at takeover in lease mode, so it is written to be idempotent.

> **Amended 2026-12-12**, by the owner's answer of 2026-12-12 to Q7 (`specs/0028-messaging-rabbitmq/plan.md`, decision log; deviation 6): the lease fallback, `yaf_leases` and `IDistributedLock` (`05-persistence.md` §10) come with `ISingletonWorker` in M8, not with M7's direct connection: no loop of M7 needs a session lock.

> **Amended 2026-12-15**, by the owner's answers of 2026-12-15 to Q3 and Q6 (`specs/0032-jobs-cron-processes/plan.md`, decision log; deviations 3 and 7; ADR-0047): the worker takes its session advisory lock only on `ConnectionStrings:<name>-direct`, whether or not a pooler is in front of the main connection, and holds a lease row in `yaf_leases` otherwise; a startup log line says which. The audit chain sealer moves under `ISingletonWorker` with plan 0033, with the samples' tables; until then it stays the loop M6 built, on every instance.

> **Amended 2026-12-17**, by the owner's answer of 2026-12-17 to Q1, option (a) (`specs/0033-m8-sample-flow/plan.md`, decision log; deviation 3). The audit chain sealer is the singleton worker `yaf.audit-sealer` (`05-persistence.md` §7), no longer a loop on every instance:
>
> - A run of a singleton worker may last as long as the worker holds the lock. The sealer's one run opens one scope and one standing cross-tenant elevation, and seals every `Audit:SealInterval` until its token is cancelled, which happens when the lock is lost or the host stops. `elevation.started` is so recorded once per run, not at every interval.
> - Only the holder measures the unsealed rows: the gauges `yaf.audit.unsealed` and `yaf.audit.seal.lag` and the readiness check `yaf.audit.<context>` report the backlog on the holder, and none on the other instances.
> - Its heartbeat is the worker host's, `yaf.singleton.yaf.audit-sealer`; the heartbeat `yaf.audit-sealer` is gone.
> - The audit registration registers the lease lock itself for an audited context that implements `ILeasesDbContext`. An audited host with neither that nor `ConnectionStrings:<name>-direct` fails its start, naming the context and both remedies. A migrator host seals nothing and is not checked.

> **Amended 2026-12-21**, by the owner's decision of 2026-12-18 on #1968, option (a) (`specs/0033-m8-sample-flow/plan.md`, decision log, T28; `specs/0035-m8-second-followups/plan.md`, T20): an audited host without the execution context services of `AddYafApplication` fails its start through the start check `audit-sealer-lock`, which names the context and the remedy, since the sealer could neither take its lease lock nor open its scope there (deny by default; `10-configuration.md` §1, fail at startup). It does not start and log that it does not seal. A migrator host is not checked.

Every hosted loop in the framework reports a **heartbeat** (`IHeartbeatRegistry`); the liveness check fails when a loop has not ticked for three intervals, so a stuck loop restarts the instance.

## 5. Acceptance criteria

- Scheduling inside a rolled-back command leaves no row; in the handler the tenant and correlation id are those of the scheduling request, `Actor` is the system principal and `Initiator` the scheduling user; a job scheduled by a user who has since lost a permission still runs, and a `[UserScoped]` request dispatched from it is refused; dedup key suppresses a duplicate.
- Two runners never run one job concurrently; a killed runner's job is retried after claim expiry; backoff and parking.
- Cron: with three instances an occurrence produces exactly one job; catch-up collapse; invalid configuration fails startup; a cron job without elevation reads zero tenant rows; fan-out schedules one job per tenant under that tenant's context; occurrences across a daylight-saving change in a configured zone match a table of expected instants.
- Singleton worker: with three instances exactly one runs the loop, in advisory-lock mode and in lease mode; another takes over after the holder is killed.
- Heartbeat: a blocked loop turns liveness unhealthy.
