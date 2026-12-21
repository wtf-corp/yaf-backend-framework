# Process managers

A process manager follows a business process that spans several messages and takes time: it starts on one message, waits for the next, and gives up after a timeout. It **routes**. It keeps a small state between the messages, reacts to each one by publishing an integration event, sending a command or asking for a timeout, and leaves every decision to the aggregates that its commands reach. It has no business rules of its own.

Use one when the next step depends on an answer that arrives later, often from another service, and something must happen when no answer comes. Work that only has to run later, with retries, is a job; work on a schedule is a [cron job](cron-jobs.md); a single reaction to an event is a domain event handler or an integration event consumer (see [Messaging](messaging.md#consuming)).

In the sample, Registrations takes a submitted registration through its seat. `RegistrationProcess` asks Catalog for a seat and waits 10 minutes. A reserved seat confirms the registration, a refused one rejects it with Catalog's reason, and no answer cancels it and asks Catalog to release the seat, in case one was reserved after all.

The types live in `YAF.Application` (`YAF.Application.Processes`: <xref:YAF.Application.Processes.ProcessManager%601>, <xref:YAF.Application.Processes.ProcessState>, <xref:YAF.Application.Processes.IProcessContext>, <xref:YAF.Application.Processes.ICorrelationBuilder>, <xref:YAF.Application.Processes.IStartedBy%601>, <xref:YAF.Application.Processes.IHandles%601>, <xref:YAF.Application.Processes.IHandlesTimeout%601>) and `YAF.Persistence.EfCore` (`YAF.Persistence.EfCore.Processes`: <xref:YAF.Persistence.EfCore.Processes.IProcessDbContext> and `UseProcessState`).

## Setting it up

A process manager needs the jobs of the service, as its timeouts and commands are jobs, a table for its state, and its messages delivered:

1. The unit-of-work context implements <xref:YAF.Persistence.EfCore.Jobs.IJobsDbContext> and <xref:YAF.Persistence.EfCore.Processes.IProcessDbContext>. The service's next migration creates `yaf_jobs`, `yaf_cron_occurrences` and `yaf_process_state`, the last with the unique index `ix_yaf_process_state_key` on tenant, process type and correlation key. The rows of `yaf_jobs` and `yaf_process_state` belong to tenants: add `EnableYafRowLevelSecurity("yaf_jobs")` and `EnableYafRowLevelSecurity("yaf_process_state")` after `CreateTable`, as `RegistrationsBackgroundWork` does. Neither call is generated. On PostgreSQL the migrator refuses to finish without the one for `yaf_process_state`; nothing checks the one for `yaf_jobs`. `yaf_cron_occurrences` has no policy.
2. `AddYafApplication` with `AddHandlersFrom<TMarker>()` for the assembly of the process manager. It lists the process managers of that assembly and registers their adapters as handlers of their domain events.
3. `AddYafMessaging` with `AddHandlersFrom<TMarker>()` for the same assembly, when a process manager handles integration events. It registers the adapters as consumers of those events, under the process manager's consumer name.
4. `AddYafJobs` with `UseJobs<TContext>()` and `UseProcessState<TContext>()`. `AddYafJobs` registers the process router and the jobs of timeouts and commands; `UseProcessState` the store of the state. It takes the unit-of-work context only, registered before `AddYafJobs`, as the state is written in that unit of work's transaction. The `AddHandlersFrom<TMarker>()` of `AddYafJobs` registers the service's job handlers and cron jobs, not its process managers.

Registrations does this in its migration `RegistrationsBackgroundWork`, in `RegistrationsDbContext`, and in `Application/ApplicationModule.cs`, `Infrastructure/Messaging/MessagingModule.cs` and `Infrastructure/BackgroundWork/BackgroundWorkModule.cs`, which call `AddYafApplication`, `AddYafMessaging` and `AddYafJobs`.

The generator of the handler registry finds every class that derives from `ProcessManager<TState>` and emits an internal adapter for it, which hands its domain and integration events to the process router. A migrator host handles no message and needs no store.

## Writing a process manager

A process manager derives from `ProcessManager<TState>` and implements, for each message type:

- `IStartedBy<T>` for a message that starts a process. It also reaches a process that is running.
- `IHandles<T>` for a message that continues a running process.
- `IHandlesTimeout<T>` for a timeout it requests.

A message is a domain event of the same service or an integration event of another; a timeout is any small record. Each handler gets the message, an `IProcessContext` and a cancellation token, works on `Data`, the state, and returns a `Result`. Registrations' process manager, in `Application/Registrations/RegistrationProcess.cs`:

[!code-csharp[](../../samples/conference/src/Services/Registrations/Application/Registrations/RegistrationProcess.cs#process-manager)]

`RegistrationSubmitted` is a domain event, so the process starts in the transaction of the command `SubmitRegistration`: when the command fails, there is no process. `SeatReservedV1` and `SeatReservationRejectedV1` are Catalog's integration events, handled by the consumer the adapter registers, with the inbox record of the message.

## The state

`Data` is a `TState`, a class that derives from `ProcessState` and has a parameterless constructor. A start message finds a new one; every later message finds it as the last handler left it. It is stored as JSON in `yaf_process_state` with the process type, the correlation key, the status (`active` or `completed`) and a version, and is saved in the transaction of the message that changed it. The handler that reads it holds a row lock until that transaction ends, so two messages of one process are handled one after the other.

Keep ids and small values; read anything else in the handler, or in the command it sends. Registrations' state holds the registration's and the session's ids, both as Registrations' typed ids, `RegistrationId` and `SessionId`. The contracts carry plain `Guid`s, so the process turns them into typed ids where a message comes in and publishes their `Value` where one goes out.

The state is stored with its public properties and fields and the members marked `[JsonInclude]`. Until the classification analyzer and retention cover process state (M10, M12), it may hold nothing classified: no personal data, nothing secret. The start fails on a state that has, at any depth:

- a classified or secret member: keep an id and read the value in the handler;
- a member whose stored content its declaration does not show: `object`, an interface or abstract type, a type that declares derived types for JSON, extension data or JSON content, or a `[JsonConverter]` of its own;
- a member that is stored and cannot be read back, through neither a setter nor a constructor: give it a public setter, or `[JsonIgnore]` when it is computed;
- a member that is not public and carries neither `[JsonInclude]` nor `[JsonIgnore]`: it would be empty with each message.

Each failure names the process manager and the member. The remarks of <xref:YAF.Application.Processes.ProcessState> list the same refusals.

## Correlation

`Correlate` declares, once per message type the process manager starts with or handles, how a message names its process. The key is usually an id. It is stored as invariant text, at most 200 characters, so a typed id and the `Guid` it wraps give the same key: the sample correlates `RegistrationSubmitted` by its `RegistrationId` and Catalog's answers by their `Guid`, and both find one process. A type declared twice throws when the process manager is first used. Timeouts are not correlated: the timeout's job carries the key of the process that requested it.

The key is looked up in the tenant of the message. A message that finds no process, or a completed one, is acknowledged and logged as `ProcessMessageIgnored` (5021) at Information, with the message type, the process type and `unknown` or `completed`; never the key or the state. A start message creates the process when there is none.

## The four outputs

`IProcessContext` has the only outputs a process manager has:

| Call | What it writes |
|---|---|
| `Publish(event)` and `Publish(event, options)` | The integration event, to the outbox |
| `Send(command)` | A job `yaf.process.send` that dispatches the command |
| `RequestTimeout(timeout, delay)` | A job `yaf.process.timeout`, due after `delay`, that hands the timeout back to this process |
| `Complete()` | The status `completed`; later messages and timeouts are acknowledged and not handled |

Nothing is written when the call is made. The outputs are held until the handler returns, and are written in the transaction that saves the state only when it succeeds. A handler that fails or throws leaves no state change and no output. An integration event is then delivered again as any message is, and a timeout's job is tried again. A domain event is not handled again: the command that raised it fails, and its transaction is rolled back.

Some calls refuse at once, before anything is held: `RequestTimeout` with a negative delay or a timeout type the process manager has no `IHandlesTimeout<T>` for, and `Send` with a command that is not a registered `[SystemOnly]` command of this host, or that has a member refused as a timeout's is: a classified or secret member, one whose stored content its declaration does not show, or one that cannot be read back. A string with a control character or invalid Unicode in a timeout or a command is refused too.

**Commands.** `Send` queues the command as a job. The job dispatches it through the full pipeline in the tenant of the message, as the service's system principal `system:job:yaf.process.send`, with the initiator of the message: in the sample, the user who submitted the registration, who stamps the change and grants nothing. The command must therefore be `[SystemOnly]` (see [Actor and initiator](authorization.md#actor-and-initiator)). A command that fails fails the job, which is tried again after its backoff and parked after `Jobs:MaxAttempts`.

**The partition key.** Events are in order only within one tenant and partition key (see [Order](messaging.md#order)). `Publish(event, options)` takes <xref:YAF.Application.Messaging.PublishOptions> with the key. The sample publishes both of its requests, `ReserveSeatRequestedV1` and `ReleaseSeatRequestedV1`, with the session's id as key, so that Catalog receives the release after the reservation of the same registration. Without a key nothing orders them, and a release handled first would find no seat to free.

## Timeouts and compensation

Every step that waits requests a timeout. `RequestTimeout` stores the timeout's type and its JSON in a job due after the delay; when the job runs, the process router loads the process by the key the job carries and calls its `IHandlesTimeout<T>`. Registrations' timeout carries nothing, as the state holds the ids:

[!code-csharp[](../../samples/conference/src/Services/Registrations/Application/Registrations/ReservationTimedOut.cs#timeout)]

There is no automatic rollback. The handler of the timeout or of the failure message compensates in code: `RegistrationProcess` cancels the registration with the reason `registrations.registration.timed_out` and publishes `ReleaseSeatRequestedV1`, then completes. A timeout type is checked at the start as a state is, except for members that are not public.

## Completion and late messages

`Complete()` ends the process; its row stays with the status `completed`. A message that arrives after that is acknowledged and logged (5021), and so is a timeout that is due after the process completed. In the sample, a `SeatReservedV1` that arrives after the timeout changes nothing in Registrations, and the seat it reports is the one the release frees. A message delivered twice is removed by the inbox; handlers still tolerate a duplicate that comes as a different message.

## The consumer name

A process manager's consumer name is `process:` and its namespace-qualified type name, unless the class carries `[Consumer(name)]`, as Registrations' does with `registrations.registration-process`. The name is the inbox key of the integration events it handles, the value of `process_type` in `yaf_process_state` and the name its timeout jobs carry. Its integration events run as `consumer:<name>`. Give it a fixed name: renaming or moving a class without one changes all three, so a redelivered message would be handled once more and running processes would no longer be found. Deploy such a change, and the rename or removal of a timeout type or of a command a process sends, after the queue and the jobs have drained; a job whose name or type the host no longer registers fails and is parked at its limit.

## Startup checks

The host does not start when:

- two process managers have one consumer name, as they would read and overwrite each other's state; a process manager and an integration event handler with one consumer name are refused when the handlers are registered, as they would share the inbox key;
- a consumer name has more than 184 characters;
- a process manager handles a message that is neither a domain event nor an integration event, which no adapter delivers;
- the state has a member refused as in [The state](#the-state), or a timeout type has one, except a member that is not public, which a timeout does not store;
- a host with a process manager has no process router: call `AddYafJobs`;
- a host with a process manager has no state store: call `UseProcessState<TContext>()`;
- `UseProcessState` names a context whose provider registered no row locks.

The generator refuses a process manager whose message types it cannot name, and one that lists a message both as a start and as a continuation. `--yaf-check` runs the start checks (see [Startup checks](configuration.md#startup-checks)).

## Rules

1. Route, never decide. Every decision is a command to an aggregate.
2. Declare every message type in `Correlate`.
3. Give every waiting step a timeout, and compensate in its handler.
4. Write only through `IProcessContext`. Send only `[SystemOnly]` commands.
5. Keep ids and small values in the state; nothing classified until M10.
6. Give each process manager a fixed `[Consumer(name)]`.
7. Publish the events of one subject with one partition key when their order matters.
8. Expect late and repeated messages.

## Configuration

A process manager has no options of its own. Its timeouts and commands run on the job runner, whose keys are under `Jobs`, and its events leave through the outbox. Every key is in the [configuration reference](../reference/configuration-reference.md).

## Testing it

- **Over a running app**, as Registrations' `RegistrationProcessTests` in `Api.IntegrationTests` does on PostgreSQL. A registration submitted over HTTP starts the process; `factory.Messaging.Published<T>()` shows the request it published. `factory.Messaging.DeliverAsync(answer, tenant, initiator)` hands it Catalog's answer as a broker would, and `factory.Jobs.RunDueAsync` runs the command it sent. For the timeout, move the factory's `Clock` by the delay and run what is due. The tests check each path, an answer after the timeout, an answer delivered twice, a timeout after the answer, a refused submit that starts no process, and that the confirmation is stamped by `system:job:yaf.process.send` with the submitter as initiator. See [Messages](testing.md#messages) and [Jobs and cron](testing.md#jobs-and-cron).
- **The row**: read `yaf_process_state` with SQL under the tenant's row-level security for the status, the version and the state.
- **Across services**: the sample's `Messaging.IntegrationTests` run the flow with Catalog and Registrations (see [The sample across services](testing.md#the-sample-across-services)).
- **The startup checks**: `--yaf-check` fails on a refused state or a shared consumer name.
