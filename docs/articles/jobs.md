# Jobs

A job is deferred work inside one service. It is stored in the service's database in the transaction that schedules it, and the job runner runs it later, with retries. Use a job for work that must happen but not in the request that caused it: a reminder a day before a session starts, one cancellation per registration of a cancelled session, a call to a slow or unreliable system.

A job never leaves its service. Work that another service does is an integration event (see [Messaging](messaging.md)); work on a schedule is a cron job, which schedules jobs (see [Cron jobs](cron-jobs.md)).

In the sample, Catalog reminds the people of a session a day before it starts, with the job `catalog.send-session-reminder`. Registrations cancels the open registrations of a session that Catalog cancelled: the job `registrations.cancel-registrations-for-session` schedules one job `registrations.cancel-registration-of-cancelled-session` per registration.

The types live in `YAF.Application` (`YAF.Application.Jobs`: <xref:YAF.Application.Jobs.IJob>, <xref:YAF.Application.Jobs.JobAttribute>, <xref:YAF.Application.Jobs.IJobHandler`1>, <xref:YAF.Application.Jobs.IJobScheduler>, <xref:YAF.Application.Jobs.JobOptions>, <xref:YAF.Application.Jobs.JobErrors>, <xref:YAF.Application.Jobs.IJobAdmin>; `YAF.Application.Scheduling`: <xref:YAF.Application.Scheduling.QuietHours>), `YAF.Infrastructure` (`YAF.Infrastructure.Jobs`: the runners, `AddYafJobs` and <xref:YAF.Infrastructure.Jobs.JobsOptions>) and `YAF.Persistence.EfCore` (`YAF.Persistence.EfCore.Jobs`: the table, <xref:YAF.Persistence.EfCore.Jobs.IJobsDbContext> and `UseJobs`).

## Setting it up

1. The service's unit-of-work context implements `IJobsDbContext`. `ApplyYafModel` then maps the tables `yaf_jobs` and `yaf_cron_occurrences`, and the service's next `dotnet ef migrations add` creates them with the three indexes of `yaf_jobs`.
2. In that migration, call `migrationBuilder.EnableYafRowLevelSecurity("yaf_jobs")` after `CreateTable`. Nothing checks that you did. The sample's migrations `CatalogBackgroundWork` and `RegistrationsBackgroundWork` do.
3. Register the context with `AddYafPostgres<TContext>(name)` first. Then call `builder.AddYafJobs(jobs => jobs.UseJobs<TContext>().AddHandlersFrom<TMarker>())`; `AddHandlersFrom` registers the job handlers, and the cron jobs, of the assembly that declares `TMarker`.

Catalog does this in its `InfrastructureModule`, Registrations in its `BackgroundWorkModule`. `UseJobs` names the unit-of-work context, the first one registered; it throws, naming both, when the context is another one or does not implement `IJobsDbContext`. With `AddYafPostgres`, the first context that implements `IJobsDbContext` gets the PostgreSQL statements and the wake-up of the runners; a later one gets neither, so register the unit-of-work context first.

The host does not start when the job store is missing, when `Jobs` is not valid, or when a job type is refused (see [Writing a job](#writing-a-job)). A migrator host runs no runner and needs no store.

## Writing a job

A job is a record that implements `IJob` and carries `[Job(name)]`. Its handler is an `IJobHandler<TJob>`. The job's name is stored on its row and finds the handler when the row runs, so the type can be renamed or moved and the name cannot: rows already stored keep it. Start it with the service. A name has at most 189 characters, so that the actor `system:job:<name>` fits the actor columns; two job types may not share a name, and a job type has one handler. The attribute is not inherited.

Catalog's reminder, in `Application/Sessions/SendSessionReminder/SessionReminder.cs`:

[!code-csharp[](../../samples/conference/src/Services/Catalog/Application/Sessions/SendSessionReminder/SessionReminder.cs#job)]

**The payload** is the record, stored as JSON from the source-generated `JsonSerializerContext` of the job type's assembly; the sample declares one next to its jobs. Keep it to ids. A payload is at most 1 MiB, and its strings pass the check of command input when the job is scheduled: a control character or invalid Unicode is refused, and nothing is rewritten. A `[SecretData]` member is refused at start. A job type with a `[PersonalData]` or `[SensitivePersonalData]` member is stored encrypted under the key ring of purpose `messaging`, and the host does not start without a current key for it (see [Key rings](data-protection.md#key-rings)).

In the sample the jobs that carry an id are `public` and carry the domain's typed ids, such as `SessionId` above. Every typed id names `TypedIdJsonConverter<TId>` of YAF.Core, so the JSON source generator of the job's assembly reaches it and the payload holds the id as the guid's string. The handler gets the typed id back, with nothing to convert. A job's ids are typed: `YAF2009` reports a `Guid` or `Guid?` id in a job, whatever the accessibility of the job (see [Analyzers](analyzers.md#yaf2009)).

The handler, in `SendSessionReminderHandler.cs`:

[!code-csharp[](../../samples/conference/src/Services/Catalog/Application/Sessions/SendSessionReminder/SendSessionReminderHandler.cs#job-handler)]

`HandleAsync` gets the job, a `JobContext` with the job's `JobId`, `Name`, `Queue` and `Attempt` (1 at the first), and a token. It returns a `Result`. A session cancelled or gone since the job was scheduled needs no reminder, so the job succeeds: there is nothing left to do.

## Scheduling in the unit of work

Inject `IJobScheduler` and call `Schedule(job, options)`. It adds the row to `yaf_jobs` in the transaction of the current unit of work, so the job commits with the change that caused it, and a failed or rolled-back command schedules nothing. Catalog's `PublishSessionHandler` schedules the reminder of a scheduled session:

[!code-csharp[](../../samples/conference/src/Services/Catalog/Application/Sessions/PublishSession/PublishSessionHandler.cs#schedule)]

`Schedule` throws, and adds nothing, when no unit of work is open, when the job type is not registered, when the context has no tenant and no cross-tenant elevation is open, or when the payload or the queue is refused. `ScheduleDetachedAsync(job, options, ct)` is for code outside any unit of work: it writes the row in a transaction of its own, and refuses a job without a tenant.

<xref:YAF.Application.Jobs.JobOptions> sets, each optionally:

| Option | Default | Meaning |
|---|---|---|
| `NotBefore` | now | The earliest time the job runs |
| `MaxAttempts` | `Jobs:MaxAttempts` (10) | After how many failed attempts the job is parked; at least 1 |
| `Queue` | `default` | The queue it runs on |
| `DeduplicationKey` | none | See [Deduplication](#deduplication) |
| `Timeout` | the handler's | How long one attempt may run |

An attempt runs within the job's `Timeout` when it has one, else the handler type's `[Timeout]`, else `Yaf:Pipeline:DefaultTimeout`, else without a limit. An attempt that runs out of time fails like any other.

## Who a job runs as

The row captures the tenant, the correlation id, the trace context and the **initiator**: the user who scheduled the job, or the initiator of the work that scheduled it. The job runs in that tenant, with origin `job`, as the service's system principal `system:job:<name>`, and the initiator recorded for audit, stamps and correlation. It never runs as the user: the user may have lost their rights since, and the initiator grants nothing. A job never sets its own context, and application code cannot create one (analyzer `YAF4004`).

A handler is an entry point. It may dispatch requests through `IDispatcher`, and then only `[SystemOnly]` ones: the system actor is refused on any other request. A handler that needs the initiating user's present rights asks `IPrivilegeSource` for that user explicitly. Registrations' per-registration job sends the `[SystemOnly]` `CancelRegistrationCommand`, and its fan-out the `[SystemOnly]` `ListOpenRegistrationsOfSessionQuery`.

A job with no tenant is scheduled only inside a cross-tenant elevation; cron occurrences are such jobs. To schedule work in other tenants, a cron job uses `ForEachTenantAsync` (see [Cron jobs](cron-jobs.md#no-tenant-and-the-fan-out)).

## Outcomes

The runner runs the handler in a scope, execution context and unit of work of its own. For a job with a tenant, the handler's changes, its domain events, its outbox rows and the job's completion commit together. A job without a tenant is completed after that unit of work has committed, in a transaction of its own: when the process dies or the claim is lost in between, the handler's changes stay committed and the job runs again. Then:

| The handler… | The job is… |
|---|---|
| succeeds | `succeeded`, kept for `Jobs:Retention`, then purged by the cron job `yaf.jobs.purge` |
| returns `JobErrors.Retry(after)` | `pending` again, due after `after`. It counts no attempt: a job is never parked for asking to continue |
| returns `JobErrors.Abandon` | `failed`: not tried again, not parked |
| fails otherwise, or throws | `pending` again after a backoff, with one more attempt and the exception's type or the error codes as its last error |
| fails at its last attempt | `parked` |

**Backoff** is exponential with full jitter, as the outbox relay's: a random delay up to 1 second after the first failed attempt, doubling with each further one, up to 5 minutes. **Parking** sets the job aside until an operator requeues or cancels it (see [Operating it](#operating-it)). A parked job records the security event `jobs.parked`, counts in `yaf.jobs.parked`, logs `JobParked` (5016) and degrades readiness. A payload string that the input guard refuses when the row is read parks the job at once.

**Claims.** A runner claims due rows with `FOR UPDATE SKIP LOCKED` and extends its claim (`Jobs:ClaimDuration`) while the handler runs. When an instance dies, its jobs become claimable once the claim expires, and taking one over counts an attempt, since a job that kills its process never records its failure. A runner that lost the claim of a job with a tenant changes nothing: its completion rolls back the handler's unit of work. For a job without a tenant the handler's changes have committed by then. So **a job may run more than once**, and every handler is idempotent.

## Deduplication

A second `Schedule` with the `DeduplicationKey` of an **open** job, `pending` or `running`, of the same tenant and name writes nothing and raises no error. A `succeeded`, `failed` or `parked` job holds no key. A unique partial index enforces it, so concurrent schedules cannot both win.

Catalog uses the session's id as the reminder's key: a session has one open reminder. Registrations' consumer of `SessionCancelledV2` schedules the fan-out with the session as key, in the inbox's transaction:

[!code-csharp[](../../samples/conference/src/Services/Registrations/Application/Sessions/IntegrationEvents/CancelRegistrationsOnSessionCancelled.cs#consumer)]

**The fan-out.** A job that schedules more jobs uses the same `IJobScheduler`: its jobs commit with its own completion, in its tenant, with its initiator. Registrations' fan-out schedules one job per open registration, keyed by the registration:

[!code-csharp[](../../samples/conference/src/Services/Registrations/Application/Registrations/CancelForSession/CancelRegistrationsForSessionHandler.cs#fan-out)]

Each registration is then cancelled, and retried, on its own. A fan-out that runs twice adds no second job for a registration whose job is still open, and a registration already cancelled is no longer listed. The per-registration job is idempotent too: it finds the registration cancelled already, and the command succeeds.

## Delay and quiet hours

`JobOptions.NotBefore` is the framework's delay. Process manager timeouts are built on it too.

<xref:YAF.Application.Scheduling.QuietHours> moves a time out of a configured window: `NotBefore(at)` returns `at`, or the window's end, in UTC, when `at` is inside it; `NotBefore()` does the same for now. `AddQuietHours()` on the application builder registers it with <xref:YAF.Application.Scheduling.QuietHoursOptions> from the section `QuietHours`. The section has no defaults: `Start` (inclusive), `End` (exclusive) and `TimeZone`, an IANA zone the host knows, are required, and a missing one fails the start naming the key. A start after the end is a window over midnight; the window is read on the zone's wall clock, daylight saving included. Catalog's:

```json
{
  "QuietHours": { "Start": "22:00", "End": "07:00", "TimeZone": "Europe/Berlin" }
}
```

So a session that starts at 06:00 in Berlin is reminded at 07:00 the day before, not at 06:00. A session published less than a day before its start is reminded at once, or when the quiet hours end if it is published inside them; when that is not before the session starts, Catalog schedules no reminder.

## The idempotency key

A job's `JobId` is the same at every attempt. Pass it as the idempotency key of an external call, so that a job that runs twice has an effect once. Catalog's handler hands it to its application port:

[!code-csharp[](../../samples/conference/src/Services/Catalog/Application/Sessions/SendSessionReminder/ISessionReminders.cs#port)]

The service's infrastructure implements the port with its channel. The sample has no channel yet: its implementation writes a log line with the ids only, marked `SAMPLE-ONLY`.

## Queues

Every host runs the queues `default`, `cron` and `maintenance`. `cron` is reserved for the cron trigger: `Schedule` refuses it. A further queue runs when `Jobs:Queues:<name>` configures it, and scheduling on a queue the host does not configure is refused. Each instance runs at most `Jobs:Queues:<name>:MaxConcurrency` jobs of a queue at once (4 by default):

```json
{
  "Jobs": { "Queues": { "default": { "MaxConcurrency": 8 }, "exports": { "MaxConcurrency": 1 } } }
}
```

Give slow or bulky work a queue of its own, so that it cannot hold every slot of `default`.

## Waking the runners

A commit that scheduled a job wakes the runners of its own instance at once. The other instances find the job at their next poll, every `Jobs:PollInterval`, unless the service has the direct connection `ConnectionStrings:<name>-direct`, which never goes through a transaction-mode pooler. With it, the host listens for `NOTIFY yaf_jobs` on that connection and sends it after each commit that scheduled a job, as the outbox does (see [Waking the other instances](messaging.md#waking-the-other-instances)). A notification that fails is dropped; the poll finds the job. Log event `JobsWakeUpMode` (2015) says at start which mode is active, and `JobsListenerFailed` (2016) reports a listener that lost its connection and listens again. The sample sets no direct connection, so its runners poll.

## Operating it

<xref:YAF.Application.Jobs.IJobAdmin>, registered by `UseJobs`, acts on the jobs the caller's context can see: its tenant's, and every tenant's inside an elevation. It never shows a payload.

- `ListAsync(status, limit, ct)` lists jobs, oldest first, as <xref:YAF.Application.Jobs.JobInfo>: id, tenant, name, queue, status, attempts, `NotBefore`, `LastError` (a type or error codes, never a message or a value).
- `RequeueAsync(jobId, ct)` makes a parked job pending again, due at once, from attempt 0. It fails with `core.jobs.not_found`, `core.jobs.not_parked`, or `core.jobs.duplicate_open` when an open job holds its deduplication key: that job does the work.
- `CancelAsync(jobId, reason, ct)` marks a pending or parked job `failed` with the reason as its last error. It fails with `core.jobs.not_found`, or `core.jobs.not_open` when the job is running or finished.

**Telemetry.** Each attempt is the span `yaf.job {JobName}` with attribute `yaf.job.attempt`, linked to the trace that scheduled it. The metrics are the gauges `yaf.jobs.pending` and `yaf.jobs.lag` (the oldest due job's wait), each by queue only, and the histogram `yaf.jobs.duration` and the counters `yaf.jobs.failed` and `yaf.jobs.parked`, each by queue and job name. Log events: `JobRunnerStarted` (5014), `JobFailed` (5015), `JobParked` (5016), `JobRunnerFailed` (5017). The readiness check `yaf.jobs` reports degraded while a job is parked or the oldest due job has waited longer than `Jobs:LagThreshold`. Every name is in the [telemetry reference](../reference/telemetry-reference.md).

## Rules

1. Give every job a `[Job]` name and never change it. Remove a job type only after its rows have drained.
2. Schedule with `Schedule` in the unit of work of the change that causes the job. Never start background work with `Task.Run`, a timer or a hosted loop.
3. Keep payloads to ids. No secrets; personal data only with the key ring of purpose `messaging`.
4. Make every handler idempotent: a job may run more than once. Use `JobId` as the idempotency key of external calls.
5. Use a `DeduplicationKey` where the same job may be scheduled again while one is open.
6. Return `JobErrors.Retry(after)` to continue later and `JobErrors.Abandon` to give up; let other failures retry and park.
7. Dispatch only `[SystemOnly]` requests from a handler, and never treat the initiator as a grant.
8. Fan out large work into one job per item, each with its own key.

## Configuration

| Key | Default | Meaning |
|---|---|---|
| `Jobs:PollInterval` | `00:00:02` | How long a runner waits between two polls when nothing wakes it sooner |
| `Jobs:BatchSize` | `20` | How many due jobs a runner claims at a time |
| `Jobs:ClaimDuration` | `00:01:00` | How long a claim holds before another runner may take the job; extended while the handler runs |
| `Jobs:MaxAttempts` | `10` | After how many failed attempts a job is parked, unless its options say otherwise |
| `Jobs:Retention` | `3.00:00:00` | How long a finished job is kept |
| `Jobs:LagThreshold` | `00:01:00` | How long the oldest due job may wait before readiness reports degraded |
| `Jobs:Queues:<name>:MaxConcurrency` | `4` | How many jobs of the queue an instance runs at once; configuring a further name adds that queue |
| `QuietHours:Start`, `:End`, `:TimeZone` | none, required | The quiet hours, when `AddQuietHours` is called |
| `ConnectionStrings:<name>-direct` | none | The connection the runners' wake-up listens and notifies on; without it they poll |

The options classes are <xref:YAF.Infrastructure.Jobs.JobsOptions> and <xref:YAF.Application.Scheduling.QuietHoursOptions>, fixed at startup; a value out of range fails the start. Every key is in the [configuration reference](../reference/configuration-reference.md).

## Testing it

- **The scheduling**, without a host: give the handler a <xref:YAF.Testing.RecordingJobScheduler>, which records each job with its options and runs nothing. `Scheduled()` returns the jobs and options in order, `Scheduled<T>()` those of one type. The sample's `PublishSessionHandlerTests` checks that a scheduled session gets one reminder a day before, moved out of the quiet hours, under the session's key; `CancelForSessionTests` that the consumer schedules the fan-out once and that a fan-out run twice schedules the same jobs with the same keys.
- **The handler**, without a host: call `HandleAsync` with a `JobContext` you build, as `SendSessionReminderHandlerTests` does, and call it twice where it must be idempotent.
- **Over a running app**: `factory.Jobs` (<xref:YAF.Testing.Integration.JobsOperations>) lists `Scheduled<T>()` and `Parked`, and `RunDueAsync(ct)` runs every due job now. Move the factory's `Clock` to run a delayed job. Catalog's `SessionReminderTests` checks the reminder's `NotBefore`, that a refused publication schedules nothing, and that the job runs in the tenant as the system actor with the publisher as initiator and the job's id as idempotency key. The details are in [Jobs and cron](testing.md#jobs-and-cron).
