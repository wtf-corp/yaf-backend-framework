# Cron jobs

A cron job is work that runs on a schedule: every 15 minutes, every night at 03:15. It is a **trigger**. When an occurrence is due, one instance of the service records it and schedules one job for it on the queue `cron`; the job runner then runs the cron job like any other job, with retries. A cron job should be short: long work, and every piece of work that touches a tenant's data, is an ordinary job that the cron job schedules.

In the sample, Catalog closes the sessions that have ended. Its cron job `catalog.close-finished-sessions` runs every 15 minutes, finds the tenants with finished sessions and schedules the job `catalog.close-finished-sessions-of-tenant` in each of them.

The types live in `YAF.Application` (`YAF.Application.Scheduling`: <xref:YAF.Application.Scheduling.ICronJob>, <xref:YAF.Application.Scheduling.CronJobAttribute>, <xref:YAF.Application.Scheduling.CronContext>), `YAF.Infrastructure` (`YAF.Infrastructure.Jobs.Cron`: the trigger, <xref:YAF.Infrastructure.Jobs.Cron.CronOptions> and <xref:YAF.Infrastructure.Jobs.Cron.CronSchedule>) and `YAF.Persistence.EfCore` (`YAF.Persistence.EfCore.Jobs`: the table of occurrences, <xref:YAF.Persistence.EfCore.Jobs.CronOccurrenceRow>).

## Setting it up

Cron jobs need the jobs of the service: a unit-of-work context that implements <xref:YAF.Persistence.EfCore.Jobs.IJobsDbContext>, a migration with `yaf_jobs` and `yaf_cron_occurrences`, and `AddYafJobs` with `UseJobs<TContext>()`. `AddHandlersFrom<TMarker>()` registers the cron jobs of the marker's assembly with its job handlers. Catalog does all three: its context `CatalogDbContext` implements `IJobsDbContext`, its migration `CatalogBackgroundWork` creates the two tables, and its `InfrastructureModule` calls `AddYafJobs`.

Every host that calls `AddYafJobs` runs a cron trigger, except a migrator host, which runs no trigger and is not checked.

## Writing a cron job

A cron job is a class that implements `ICronJob` and carries `[CronJob(name)]`. The name is stable: it finds the schedule under `Cron:Jobs:<name>` and is recorded with each occurrence. Start it with the service, as in `catalog.close-finished-sessions`. A name has at most 188 characters, so that the actor `system:cron:<name>` fits the actor columns, and two cron job types may not share a name; the host does not start otherwise. The attribute is not inherited: a derived cron job declares its own.

Catalog's cron job, in `Application/Sessions/CloseFinishedSessions/CloseFinishedSessions.cs`:

[!code-csharp[](../../samples/conference/src/Services/Catalog/Application/Sessions/CloseFinishedSessions/CloseFinishedSessions.cs#cron-job)]

`ExecuteAsync` gets a `CronContext` with the cron job's `Name`, the occurrence it runs for (`ScheduledFor`, the time the schedule named, not the time the job started) and `ForEachTenantAsync`. It returns a `Result`; a failed result or an exception fails the job, which is tried again after its backoff and parked after `Jobs:MaxAttempts`, as any job. A cron job, like a job handler, may dispatch `[SystemOnly]` requests only.

## The schedule

A cron job's schedule is `Cron:Jobs:<name>` when that is configured, and its `DefaultSchedule` otherwise. Catalog's runs on its default, `0 */15 * * * *`. A configured entry is either the expression itself or a section with `Schedule` and `Enabled`:

```json
{
  "Cron": {
    "TimeZone": "Europe/Berlin",
    "Jobs": {
      "catalog.close-finished-sessions": { "Schedule": "0 */5 * * * *", "Enabled": true },
      "yaf.jobs.purge": "0 45 4 * * *",
      "yaf.reencrypt": { "Enabled": false }
    }
  }
}
```

**Expressions** have five fields (minute, hour, day of month, month, day of week) or six, with seconds first. Every field takes `*`, lists, ranges and steps; the day of month also takes `L`, `W` and `?`, the day of week `L`, `#` and `?`; months and days may be named `JAN`–`DEC` and `SUN`–`SAT`. Refused are other numbers of fields, jitter (`H`) and macros such as `@hourly`. YAF parses them with the library Cronos behind its own `CronSchedule` type, so a service references neither Cronos nor a parser of its own.

**The time zone** is `Cron:TimeZone`, `UTC` by default, an IANA zone the host knows. Every schedule is read in it, daylight saving included: an occurrence in the hour the clocks skip happens once, at the first instant after it. In the hour that repeats, an expression with `*`, a range or a step in its second, minute or hour field occurs in both passes, any other in the first only.

**Reload.** `Cron` is reloadable. The trigger reads the options on each tick, so a changed schedule, time zone or `Enabled` holds from the next tick. A reload that fails validation is rejected, and the last valid value stays.

## Startup checks

The host does not start, and a reload is rejected, when:

- a name under `Cron:Jobs` has no cron job ("register it, or remove the entry");
- a configured schedule does not parse;
- a cron job has no `DefaultSchedule` and no configured `Schedule`, and is not disabled.

The start also fails when a default schedule does not parse, and on a refused name (too long, or taken by another type). The failures in the list name their key, `Cron:Jobs:<name>`, never the value. These name the cron job instead: a default schedule that does not parse by the cron job's name and type, a name that is too long by the type and the name's length, a name that is taken by the name and both types. `--yaf-check` runs the same checks (see [Startup checks](configuration.md#startup-checks)).

## One job per occurrence

Every instance runs the trigger, by default every 30 seconds (`Cron:TickInterval`), as `Principal.System("cron-trigger")` under one standing cross-tenant elevation of reason `cron-trigger`. On each tick, for each enabled cron job, it computes the occurrences after the last one recorded and tries to insert the due one into `yaf_cron_occurrences` together with its job row, in one transaction. The key of the table is `(job_name, scheduled_for)`, so of the instances that try one occurrence exactly one wins; the others write nothing. There is no leader election.

Each attempt is the span `yaf.cron {JobName}`, to which the job's own span `yaf.job` is linked. The winner counts the occurrence in `yaf.cron.triggered`. The trigger logs `CronTriggerStarted` (5018) when it starts and `CronTriggerFailed` (5019) when a tick fails for a cron job, by the exception's type and the job's name; the other cron jobs go on, and the next tick tries that one again. It beats the heartbeat `yaf.cron-trigger`.

A cron job with no recorded occurrence starts at its next occurrence after the instance first saw it, so a first deploy runs nothing from the past.

## Catch-up and skipped occurrences

When no instance ran for a while, the occurrences missed are collapsed: only the latest is triggered, and only if it is no older than `Cron:CatchUpWindow` (1 hour by default, at least one tick). Every other one is recorded with the status `skipped` and no job.

The trigger hands the skipped occurrences to the store oldest first, at most 500 at a time, each batch in a transaction of its own. `yaf.cron.skipped` and the warning `CronOccurrencesSkipped` (5020) count the occurrences this instance wrote, also when a later batch fails: those already written are counted and logged. An instance that wrote none, because another recorded them first, counts and logs nothing.

## No tenant, and the fan-out

A cron job runs as `Principal.System("cron:<name>")` with **no tenant**. The query filter and row-level security fail closed, so it sees no tenant's rows unless it opens a cross-tenant elevation with `ITenantElevation.CrossTenantAsync` (see [Elevation](tenancy.md#elevation)). The pattern for tenant data is the fan-out:

1. Inside the elevation, list the tenants or the work items. Close the elevation.
2. Call `ctx.ForEachTenantAsync(tenants, (tenant, scheduler, ct) => …, ct)`.
3. In the delegate, schedule an ordinary job with the `scheduler` it receives.

The delegate runs once per tenant, in a scope and unit of work of its own, in that tenant's execution context, still as the cron job's system principal. Use the scheduler it receives: the cron job's own scheduler belongs to a scope without a tenant. `ForEachTenantAsync` is the only way application code reaches another tenant's context; the factory behind it is internal. A list with the empty tenant id is refused before any tenant runs.

The job then runs in its tenant as the service's system principal, without an elevation. Catalog's job closes at most 100 sessions in one run; the next occurrence closes the rest:

[!code-csharp[](../../samples/conference/src/Services/Catalog/Application/Sessions/CloseFinishedSessions/CloseFinishedSessionsOfTenantHandler.cs#tenant-job)]

**Idempotent per tenant.** A tenant whose delegate or unit of work fails rolls back alone, and the other tenants commit. The failure is logged as `JobFailed` (5015) with the cron job's name, the tenant, the exception's type and the unit of work's error codes. Then `ForEachTenantAsync` throws an `AggregateException`, the cron job fails and is retried, and the retry runs the delegate again for every tenant listed, those that committed included. So the delegate must be idempotent per tenant. Catalog's schedules its job with the deduplication key `catalog.close-finished-sessions`: while a tenant's job is pending or running, a second schedule in that tenant adds none. The handler is idempotent too: it lists published sessions only, so a session already closed is not listed again.

## The framework's cron jobs

A host that has the feature and calls `AddYafJobs` runs these on their default schedules, in `Cron:TimeZone`:

| Cron job | Registered by | Default schedule | What it does |
|---|---|---|---|
| `yaf.jobs.purge` | `AddYafJobs` | `0 15 3 * * *` | Removes succeeded and failed jobs older than `Jobs:Retention`, and older cron occurrences except the latest of each cron job, which the catch-up reads |
| `yaf.idempotency.purge` | `AddYafIdempotency` | `0 45 3 * * *` | Deletes the expired idempotency keys of every tenant |
| `yaf.audit.verify` | The audit trail | `0 17 * * * *` | Verifies every tenant's audit chain (see [The audit trail](persistence.md#the-audit-trail)) |
| `yaf.reencrypt` | Field protection | `0 30 2 * * *` | Schedules a pass of re-encryption (see [Data protection](data-protection.md)) |

`Cron:Jobs:<name>` reschedules one, and `Cron:Jobs:<name>:Enabled` set to `false` turns it off. The purges of the outbox and the inbox and the retention purge are in the specification and not built yet.

## Rules

1. Give every cron job a `[CronJob]` name and never change it.
2. Give it a `DefaultSchedule`, or configure a schedule. Do not use timers, `Task.Delay` or a hosted loop for a schedule.
3. Keep it short. Long work is a job it schedules.
4. Never read or write tenant data in the cron job itself. Elevate only to list, then fan out with `ForEachTenantAsync`.
5. Schedule in the delegate with the scheduler it receives, and make the delegate idempotent per tenant, with a deduplication key where a job may still be open.
6. Make the jobs it schedules idempotent: each can run more than once.
7. Dispatch only `[SystemOnly]` requests from it.

## Configuration

| Key | Default | Meaning |
|---|---|---|
| `Cron:TimeZone` | `UTC` | The IANA time zone every schedule is read in |
| `Cron:TickInterval` | `00:00:30` | How often each instance looks for due occurrences |
| `Cron:CatchUpWindow` | `01:00:00` | How old a missed occurrence may be and still be triggered; at least `Cron:TickInterval` |
| `Cron:Jobs:<name>` or `Cron:Jobs:<name>:Schedule` | the cron job's `DefaultSchedule` | The cron expression |
| `Cron:Jobs:<name>:Enabled` | `true` | Whether the cron job is triggered |

The options class is <xref:YAF.Infrastructure.Jobs.Cron.CronOptions>; the section is reloadable, and a value out of range fails the start. The cron jobs run on the queue `cron` of the job runner, whose keys are under `Jobs`. Every key is in the [configuration reference](../reference/configuration-reference.md).

## Testing it

- **The cron job**, without a host: call `ExecuteAsync` with a `CronContext` double that records the tenants and runs the delegate with a recording scheduler, as the sample's `CloseFinishedSessionsTests` in `Application.Tests` does with `RecordingCronContext`. It checks that each tenant with finished sessions gets one job, that the tenants are listed inside the elevation only, and that two runs schedule under one deduplication key.
- **The tenant's job**, without a host: call `HandleAsync`, and call it twice, as `CloseFinishedSessionsOfTenantHandlerTests` does.
- **Over a running app**: `factory.Cron.TriggerAsync(name, ct)` runs the cron job now, whatever its schedule and also when it is disabled, and returns once the jobs it fanned out have run (see [Jobs and cron](testing.md#jobs-and-cron)). Catalog's `CloseFinishedSessionsTests` in `Api.IntegrationTests` triggers `catalog.close-finished-sessions` for two tenants and checks that each tenant's finished session is closed, stamped by the job's actor in that tenant, and that its running one is not.
- **The schedule**: move the factory's `Clock` to the next occurrence and wait with `Eventually.Async` for the row in `yaf_cron_occurrences`, as `Host_StartsWithTheDefaultScheduleAsync` does.
- **The configuration**: `--yaf-check` with the service's `Cron` section fails on an unknown name or an expression that does not parse.
