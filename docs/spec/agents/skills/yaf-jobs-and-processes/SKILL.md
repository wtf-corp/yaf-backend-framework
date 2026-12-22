---
name: yaf-jobs-and-processes
description: Deferred and long-running work in a YAF service - jobs and IJobScheduler, delays and quiet hours, cron jobs and tenant fan-out, process managers (correlation, timeouts, compensation), singleton workers and heartbeats. Load BEFORE adding an IJob, IJobHandler, ICronJob or ProcessManager; before calling an external system from a handler; before adding a hosted service, a timer or a background loop; and before changing Jobs or Cron configuration.
license: MIT
metadata:
  owner: yaf
  version: "1"
---

# YAF jobs, cron and process managers

Work that cannot or should not finish inside the request goes into the service's own database first and runs later, with retries, as the service's system principal in the tenant of whoever caused it, with that user recorded as the initiator.

## When to load

- A handler needs to call an external system, send a notification, or do slow work.
- Something must happen later, or on a schedule.
- A business process spans several messages and can time out.
- You are about to write `BackgroundService`, `Task.Run`, `Timer` or `Task.Delay` in a service.

## Where does this go?

First match wins.

| Need | Use |
|---|---|
| Do X once, soon, same service, with retries | `IJob` + `IJobHandler<T>`, `IJobScheduler.Schedule(job)` |
| Do X at or after a time | The same, with `JobOptions.NotBefore` |
| Tell another context | Integration event (`yaf-messaging`) |
| Do X every night / every 15 minutes | `ICronJob` + `Cron:Jobs:<name>` |
| The scheduled work touches tenant data | Cron job that **fans out** one ordinary job per tenant |
| Several messages, waiting, timeouts, compensation | `ProcessManager<TState>` |
| Exactly one instance must run a loop | `ISingletonWorker` (rare) |
| A custom hosted loop | Last resort; it must report a heartbeat |

## Rules

Jobs

1. **REQUIRED** Jobs are records with a stable `[Job("<service>.<name>")]` (at most 189 characters) and a `[JsonSerializable]` entry in a `JsonSerializerContext` of their assembly, from which the payload is written. Payloads are ids and small values, classified like any contract; a `[SecretData]` member is refused when the handlers are registered. A job carries its service's typed ids, as a command does (ADR-0048), and may be `public` or `internal`; `YAF2009` reports a raw `Guid` id in a job of either. A job that a test project other than its assembly's own builds is `public`.
2. **REQUIRED** Schedule with `IJobScheduler.Schedule` inside the current unit of work so a failed command schedules nothing. Use `ScheduleDetachedAsync` only outside any unit of work.
3. **REQUIRED** A job runs in the tenant it was scheduled in, as the system principal `Principal.System("job:<name>")` (`Actor`); the scheduling user is the `Initiator`, for stamps, audit and correlation only. Never set tenant or principal inside a handler (YAF4004), and never decide access on the initiator: if the work depends on what the user may do **now**, ask `IPrivilegeSource` for the initiator explicitly. A job handler may dispatch requests through `IDispatcher`, and only `[SystemOnly]` ones.
4. **REQUIRED** Handlers are idempotent: a job can run more than once. Use `JobContext.JobId` as the idempotency key for external calls.
5. **REQUIRED** Handlers return `Result`; use `JobErrors.Retry(after)` / `JobErrors.Abandon` to control the outcome explicitly. `Retry` is a reschedule, not a failure: it counts no attempt, so a job that asks to continue is never parked. `Abandon` fails the job with no retry. Any other failure counts an attempt and parks the job at `MaxAttempts` (default 10). Do not catch-and-swallow.
6. **RECOMMENDED** Use `JobOptions.DeduplicationKey` when the same work may be requested repeatedly. The key is held while a job with it is pending or running: a second schedule then is a no-op, and requeueing a parked job with that key is refused (`core.jobs.duplicate_open`).
7. **RECOMMENDED** Put slow or bursty work on its own queue (`JobOptions.Queue`), configured under `Jobs:Queues:<name>` with its own `Jobs:Queues:<name>:MaxConcurrency` (default 4). Scheduling on a queue the host does not configure throws; `cron` is reserved for the cron trigger.

Cron

8. **REQUIRED** A cron job is a trigger with `[CronJob("<service>.<name>")]`; it runs as `Principal.System("cron:<name>")` with **no tenant** and sees no tenant data unless it elevates.
9. **REQUIRED** Tenant work fans out: elevate, list tenants or work items, then `CronContext.ForEachTenantAsync(tenants, (tenant, scheduler, ct) => …, ct)`. The delegate runs once per tenant in that tenant's context and in a unit of work of its own; schedule with the `scheduler` it receives, not the cron job's own, which has no tenant, and pass the cron job's token. A tenant that fails rolls back alone and the cron job is retried for every tenant, so the delegate is idempotent per tenant (a deduplication key does it). That method is the only way application code starts work in another tenant's context; the context factory is internal to the framework.
10. **REQUIRED** Every registered cron job has configuration or `DefaultSchedule`; every configured name has a job (startup check). Do not rely on in-process timers for schedules. Expressions are parsed by Cronos behind YAF's schedule type (five fields, or six with seconds); do not reference Cronos or write a parser in a service.
11. **REQUIRED** Cron handlers are short. Long work is a job they schedule.

Process managers

12. **REQUIRED** A process manager routes; it holds no business rules. Decisions stay in aggregates.
13. **REQUIRED** Every handled message type is correlated in `Correlate(...)`; outputs go through `IProcessContext` (`Publish`, `Send`, `RequestTimeout`, `Complete`), never directly, so that a failed handler leaves none. When a consumer must receive two events in order, give both the same partition key with `Publish(integrationEvent, new PublishOptions(PartitionKey: …))`. A command passed to `Send` is `[SystemOnly]`; the job `yaf.process.send` dispatches it with actor `system:job:yaf.process.send`.
14. **RECOMMENDED** Give the class a fixed `[Consumer("<service>.<name>")]`. Without it the consumer name is `process:` and the namespace-qualified type name, so moving or renaming the class changes the inbox key and the stored `process_type`. The name has at most 184 characters and is shared with no other process manager or integration event handler.
15. **REQUIRED** Every waiting step has a timeout, and the timeout handler compensates explicitly. There is no automatic rollback.
16. **REQUIRED** Process state holds ids and small values, each read back through a public setter or a constructor, and no classified or secret member: until M10 such a member in a state or a timeout fails the start, and `Send` refuses a command with one. From M10, personal data in state is classified and falls under retention and erasure.
17. **REQUIRED** Handlers tolerate duplicates and late messages (a message for a completed process is acknowledged and ignored).

Loops

18. **REQUIRED** Any hosted loop registers with `IHeartbeatRegistry`; no `Task.Run` fire-and-forget, no `Task.Delay` polling in application code.
19. **REQUIRED** `ISingletonWorker` (`AddYafSingletonWorker<T>`) and the runners' wake-up use a session advisory lock and `LISTEN/NOTIFY` only on `ConnectionStrings:<name>-direct`, with or without a pooler. Without it a worker holds a lease row in `yaf_leases`, which needs `AddYafLeaseLock<TContext>()` on a context that implements `ILeasesDbContext`, and the runners poll. A host with a worker and neither fails its start. Do not take advisory locks yourself.

Registration

20. **REQUIRED** `builder.AddYafJobs(jobs => jobs.UseJobs<TContext>().AddHandlersFrom<TMarker>())` registers the runners, the cron trigger, the process router and the job handlers and cron jobs of the marker's assembly, not its process managers.
21. **REQUIRED** A host with a process manager also adds `.UseProcessState<TContext>()` to `AddYafJobs`, lists the process manager's assembly in `AddYafApplication`'s `AddHandlersFrom<TMarker>()`, which registers its generated adapter for domain events, and, when it handles integration events, in `AddYafMessaging`'s `AddHandlersFrom<TMarker>()`, which registers the adapter as their consumer. Without the router or the state store the host fails its start.

## How to

Job:

1. Test: command succeeds → one `yaf_jobs` row with the caller's tenant and the caller as initiator; command fails → none. Handler test with fakes.
2. Job record, its serializer context, handler, `Schedule` call.

```csharp
[Job("registrations.cancel-registration-of-cancelled-session")]
public sealed record CancelRegistrationOfCancelledSession(RegistrationId RegistrationId) : IJob;

[JsonSerializable(typeof(CancelRegistrationOfCancelledSession))]
internal sealed partial class CancelForSessionJobsContext : JsonSerializerContext;

internal sealed class CancelRegistrationOfCancelledSessionHandler(IDispatcher dispatcher) : IJobHandler<CancelRegistrationOfCancelledSession>
{
    public async ValueTask<Result> HandleAsync(CancelRegistrationOfCancelledSession job, JobContext context, CancellationToken ct) =>
        await dispatcher.SendAsync(new CancelRegistrationCommand(job.RegistrationId, "registrations.registration.session_cancelled"), ct);
}

// in the fan-out job's handler, once per open registration:
scheduler.Schedule(new CancelRegistrationOfCancelledSession(registration),
    new JobOptions(DeduplicationKey: $"registrations.cancel-registration-of-cancelled-session:{registration}"));
```

Cron fan-out:

```csharp
[CronJob("catalog.close-finished-sessions", DefaultSchedule = "0 */15 * * * *")]
internal sealed class CloseFinishedSessions(ISessionReadModel sessions, ITenantElevation elevation, TimeProvider time) : ICronJob
{
    private static readonly JobOptions s_once = new(DeduplicationKey: "catalog.close-finished-sessions");

    public async ValueTask<Result> ExecuteAsync(CronContext ctx, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var tenants = new List<TenantId>();
        await using (await elevation.CrossTenantAsync("cron: find the tenants with finished sessions", ct))
        {
            IReadOnlyList<TenantId> page;
            do
            {
                page = await sessions.ListTenantsWithFinishedSessionsAsync(now, tenants.Count, 100, ct);
                tenants.AddRange(page);
            }
            while (page.Count == 100);
        }

        await ctx.ForEachTenantAsync(tenants, static (_, jobs, _) =>
        {
            jobs.Schedule(new CloseFinishedSessionsOfTenant(), s_once);
            return ValueTask.CompletedTask;
        }, ct);
        return Result.Success();
    }
}
```

Process manager:

```csharp
[Consumer("registrations.registration-process")]
internal sealed class RegistrationProcess : ProcessManager<RegistrationProcess.State>,
    IStartedBy<RegistrationSubmitted>, IHandles<SeatReservedV1>, IHandles<SeatReservationRejectedV1>, IHandlesTimeout<ReservationTimedOut>
{
    public ValueTask<Result> HandleAsync(RegistrationSubmitted message, IProcessContext context, CancellationToken ct)
    {
        Data.RegistrationId = message.RegistrationId;
        Data.SessionId = message.SessionId;
        context.Publish(new ReserveSeatRequestedV1(message.SessionId.Value, message.RegistrationId.Value), BySession());
        context.RequestTimeout(new ReservationTimedOut(), TimeSpan.FromMinutes(10));
        return ValueTask.FromResult(Result.Success());
    }

    // The compensation: nothing rolls back by itself.
    public ValueTask<Result> HandleAsync(ReservationTimedOut timeout, IProcessContext context, CancellationToken ct)
    {
        context.Send(new CancelRegistrationCommand(Data.RegistrationId, "registrations.registration.timed_out"));   // a [SystemOnly] command
        context.Publish(new ReleaseSeatRequestedV1(Data.SessionId.Value, Data.RegistrationId.Value), BySession());
        context.Complete();
        return ValueTask.FromResult(Result.Success());
    }
    // the handlers of SeatReservedV1 and SeatReservationRejectedV1…

    protected override void Correlate(ICorrelationBuilder c) => c
        .On<RegistrationSubmitted>(e => e.RegistrationId)
        .On<SeatReservedV1>(e => e.RegistrationId)
        .On<SeatReservationRejectedV1>(e => e.RegistrationId);

    private PublishOptions BySession() => new(PartitionKey: Data.SessionId.ToString());

    internal sealed class State : ProcessState
    {
        public RegistrationId RegistrationId { get; set; }
        public SessionId SessionId { get; set; }
    }
}
```

## Anti-patterns

| Wrong | Why | Instead |
|---|---|---|
| `_ = Task.Run(() => SendMailAsync())` in a handler | Lost on crash, no context, no retry | Schedule a job |
| HTTP call inside the command handler | Re-runs on retry; outlives a rollback | Job with an idempotency key |
| Setting the tenant inside a job handler | The job already runs in its scheduler's tenant | Schedule under the right context |
| Sending a `[RequiresPermission]` command from a job "as the user" | The job's actor is the system principal; the user's rights may have changed since | A `[SystemOnly]` command; check `IPrivilegeSource` for the initiator when it matters |
| Cron job querying tenant tables directly | Sees nothing (fail closed), or everything under elevation | Fan out per tenant |
| `PeriodicTimer` for a nightly task | Runs on every instance, skips on restart | `ICronJob` |
| Business decisions in a process manager | Untested rules outside the aggregate | Send a command; the aggregate decides |
| Waiting step without a timeout | The process hangs forever | `ctx.RequestTimeout(...)` + compensation |
| Large object graphs in a job payload | Stale data, personal data at rest in the queue | Ids only |
| `catch { }` in a job handler | Hides failures; job "succeeds" | Return the failed result |

## Verify

- `dotnet test --project <service>/tests/Application.Tests` (handlers, process manager steps).
- Integration tests: rollback schedules nothing; tenant and initiator restored in the handler with the system principal as actor; cron with several hosts triggers once; fan-out schedules one job per tenant under that tenant; process start/correlate/timeout/duplicate.
- Startup check passes with your `Cron` configuration (`dotnet run --project <Api> -- --yaf-check`).
- No parked jobs after the test run.

## References

- `docs/articles/jobs.md`, `docs/articles/cron-jobs.md`, `docs/articles/process-managers.md`.
- `adr/0013-jobs-cron-and-process-managers.md`, `adr/0047-background-work-direct-connection-and-jobs-without-a-tenant.md`.
- `samples/conference/src/Services/Catalog/Application/Sessions/CloseFinishedSessions/` (cron fan-out); `samples/conference/src/Services/Catalog/Infrastructure/InfrastructureModule.cs` (registration).
- `samples/conference/src/Services/Registrations/Application/Registrations/RegistrationProcess.cs` (process manager); `samples/conference/src/Services/Registrations/Application/Registrations/CancelForSession/` (job fan-out), scheduled by `samples/conference/src/Services/Registrations/Application/Sessions/IntegrationEvents/CancelRegistrationsOnSessionCancelled.cs`; `samples/conference/src/Services/Registrations/Infrastructure/BackgroundWork/BackgroundWorkModule.cs` (registration with process state).
- Skills: `yaf-messaging`, `yaf-use-cases`, `yaf-testing` (testing background work).
