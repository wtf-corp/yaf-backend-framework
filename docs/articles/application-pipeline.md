# Application pipeline

The application layer turns a call from outside, such as an HTTP request, a message or a job, into a use case. Each use case is a request: a command that changes state or a query that only reads. Exactly one handler handles each request. YAF's own dispatcher finds that handler and runs it inside an ordered pipeline of middleware: telemetry, the exception boundary, the timeout, authorization, the input guard for a command, validation, and a unit of work for a command or a read-only transaction for a query.

The types live in `YAF.Application`. YAF uses no third-party mediator. Handlers are registered from a registry that a source generator writes at build time, so nothing is scanned at runtime, and a missing or duplicate handler stops the build or the host before the first request.

## Commands and queries

A request is an immutable record that implements <xref:YAF.Application.ICommand%601> or <xref:YAF.Application.IQuery%601>, both of which derive from <xref:YAF.Application.IRequest%601>. Implement one of the two, not `IRequest<TResult>` itself: the pipeline uses the difference to choose a unit of work or a read-only transaction. The result type is <xref:YAF.Core.Results.Result> or <xref:YAF.Core.Results.Result%601>, so middleware can inspect the outcome of any request (`YAF4001` reports any other result type).

A command's members are its input. In the sample's Catalog service, creating a session is a command whose result carries the new session's id:

[!code-csharp[](../../samples/conference/src/Services/Catalog/Application/Sessions/CreateSession/CreateSessionCommand.cs#command)]

Reading a session is a query:

[!code-csharp[](../../samples/conference/src/Services/Catalog/Application/Sessions/GetSession/GetSessionQuery.cs#query)]

A read whose items are streamed rather than returned at once is an <xref:YAF.Application.IStreamQuery%601>, handled by an <xref:YAF.Application.IStreamQueryHandler%602>. It is not a request and has no result type: the dispatcher's `StreamAsync` returns its items as an `IAsyncEnumerable<TItem>`.

## Handlers

A handler implements <xref:YAF.Application.IRequestHandler%602> for one request, with one method, `HandleAsync(request, ct)`. It returns a result: a business outcome is a failure with an error of a catalogue, never an exception (see [Results and errors](results-and-errors.md)). Handlers are `internal sealed` and take their dependencies through the constructor.

The command handler creates the aggregate and adds it to the repository. It does not save: the unit of work around it does.

[!code-csharp[](../../samples/conference/src/Services/Catalog/Application/Sessions/CreateSession/CreateSessionHandler.cs#command-handler)]

The query handler reads from a read model and reports a missing session as `NotFound`. The read-only transaction around it belongs to the pipeline.

[!code-csharp[](../../samples/conference/src/Services/Catalog/Application/Sessions/GetSession/GetSessionHandler.cs#query-handler)]

A handler never dispatches another request (`YAF4002` reports an <xref:YAF.Application.IDispatcher> in a handler). Requests are composed at the entry point, or a handler raises a domain event.

## Validators

A validator checks the shape of a request before the handler runs: required members, lengths, ranges, known codes. It derives from <xref:YAF.Application.Validation.Validator%601> and declares its rules in its constructor. Each check names an `ErrorDescriptor` of a catalogue; there is no inline message.

[!code-csharp[](../../samples/conference/src/Services/Catalog/Application/Sessions/CreateSession/CreateSessionValidator.cs#validator)]

- `Rule(x => x.Member)` starts a chain of checks: `NotNull`, `NotEmpty`, `MaxLength`, `MinLength`, `InRange`, `Matches`, `Must` and `MustAsync`. Within one chain the checks run in order, and the first that fails ends the chain.
- `RuleForEach` checks each item of a collection, `When` applies rules only under a condition, `Include` adds another validator of the same input, and `Nested` validates a member with the validator of its type.
- Every rule runs, so a failure lists every broken rule. An error's `Target` is the camelCase path of the member, as in the JSON contract: `title`, `speakers[1]`, `venue.name`.
- A validator checks the input. The aggregate still checks its own invariants: in the sample, `Session.Create` rejects a blank title too.

## The dispatcher

Entry points, such as endpoints, consumers and jobs, send a request through <xref:YAF.Application.IDispatcher>:

- `SendAsync(request, ct)` runs the pipeline and the handler once and returns the result: the handler's, or that of the middleware that stopped the request early.
- `StreamAsync(query, ct)` runs the query steps of the pipeline around a stream handler and holds the read-only transaction until the caller has finished enumerating the items.

The dispatcher is registered per scope. The handler and every middleware are resolved from the caller's scope, so they share its unit of work and execution context.

There is no reflection when a request is dispatched. In every assembly that references the YAF analyzers, through the `YAF.Core` package, the handler registry generator emits a registry and an `[assembly: YafHandlers(…)]` attribute that names it. The registry lists the requests the assembly declares and the ones it handles, registers its request handlers, stream query handlers, domain event handlers and validators as scoped services, and holds a switch from a request's type to the call that runs its handler. Do not implement the registry or apply the attribute by hand.

A request handled twice in one project fails the build (`YAF4005`). An analyzer sees one project only. So at startup the host also refuses to start, naming every such request together, when a request is handled by two registered assemblies, or declared by one and handled by none.

## The pipeline

Middleware implements <xref:YAF.Application.Pipeline.IRequestMiddleware%602>. `InvokeAsync(request, next, ct)` either calls `next` to run the rest of the pipeline and the handler, or returns a failure without calling it. A middleware for every request is an open generic type with the two type parameters of the interface. A middleware for one request is a closed type.

The order is data. Middleware is registered explicitly with <xref:YAF.Application.Pipeline.PipelineBuilder>, outermost first, and the order becomes the service's <xref:YAF.Application.Pipeline.IPipelineDescriptor>. Nothing is ordered by attributes or by discovery. `UseDefaults()` registers the built-in steps:

| Step | Runs for | Does |
|---|---|---|
| `TelemetryMiddleware` | all requests | Runs the rest in the activity `yaf.request {RequestName}` of source `YAF.Application`, records `yaf.request.duration` with the request's name, kind and outcome, and logs the request's name and error codes, never values |
| `ExceptionBoundaryMiddleware` | all requests | Turns `ConcurrencyConflictException` into `core.concurrency.conflict`, `DependencyUnavailableException` into `core.dependency.unavailable`, `InvalidCursorException` into `core.paging.invalid_cursor` and `ElevationDeniedException` into `core.authorization.forbidden`. Cancellation and any other exception propagate unchanged, to be logged once by the entry point |
| `TimeoutMiddleware` | all requests | Runs the rest with a cancellation that also fires after the request's limit, and returns `core.request.timeout` when the limit, not the caller, cancelled it (see [Timeouts](#timeouts)) |
| `AuthorizationMiddleware` | all requests | Checks the request type's authorization marker against the actor and the tenant of the execution context, and returns the refusal without running the rest when it fails (see [The two checks](authorization.md#the-two-checks)) |
| `InputGuardMiddleware` | commands | Returns `core.input.invalid_characters` without running the rest when a string of the command holds a control character other than tab, carriage return and line feed, or an unpaired surrogate. It never changes the command |
| `ValidationMiddleware` | all requests | Runs every validator of the request, in registration order, and returns their combined errors without running the handler when any fails |
| `UnitOfWorkMiddleware` | commands | Runs the rest inside the `IUnitOfWork` |
| `IdempotencyMiddleware` | commands | For a command marked `[Idempotent]` and sent with an idempotency key: claims the key inside the unit of work, and returns the stored success without running the handler, or stores the handler's success so that it commits with the change. Any other command goes straight on |
| `QueryTransactionMiddleware` | queries | Runs the rest inside one read-only `IQueryTransaction` |

The builder places an app's own middleware relative to the steps already registered:

- `Use(type)` or `Use<TMiddleware>()` appends a step as the innermost so far.
- `InsertBefore(existing, type)` and `InsertAfter(existing, type)` place a step directly outside or inside a registered one. The anchor is named as it was registered: `InsertAfter(typeof(ValidationMiddleware<,>), typeof(TenantQuotaMiddleware<,>))`.
- `ForCommands(…)` and `ForQueries(…)` limit the steps they register to commands or to queries.

A type that is not a middleware, or an anchor that is not registered, throws while the pipeline is built, so the service fails at startup. This test of the builder places a closed middleware inside an open generic one:

[!code-csharp[](../../tests/Application.Tests/Pipeline/PipelineBuilderTests.cs#insert-after)]

`Render()` of the descriptor lists the steps, one line each, with their scope. The sample's Catalog service runs the default order, as its approved file `pipeline.approved.txt` records:

[!code-text[](../../samples/conference/tests/Catalog/Application.Tests/pipeline.approved.txt)]

### Timeouts

<xref:YAF.Application.Pipeline.TimeoutAttribute> declares how long a request may run, in seconds, from 1 to 4 294 967 (about 49 days): `[Timeout(10)]` on the request record. A request without the marker runs under `Yaf:Pipeline:DefaultTimeout` (<xref:YAF.Application.Pipeline.PipelineOptions>), a time span such as `00:00:30`. The default is unset, and while it is unset an unmarked request has no limit. A value that is not a positive time span of at most `49.17:02:47` fails startup.

<xref:YAF.Application.Pipeline.TimeoutMiddleware%602> runs the rest of the pipeline and the handler with a cancellation token linked to the caller's. When the limit fires, the request fails with `core.request.timeout` (<xref:YAF.Application.Errors.ApplicationErrors>, kind `Unavailable`). A cancellation by the caller passes unchanged. The limit is measured with the registered `TimeProvider`, so a test moves a fake clock instead of waiting. The marker is not inherited: a derived request declares its own. The step runs inside the exception boundary and outside authorization, so the limit covers authorization, validation and the unit of work.

The handler must pass the token it receives to everything it awaits: work that ignores the token is not stopped by the limit.

### Logging a request's payload

The telemetry step logs a request's name and error codes, never its values. A request marked <xref:YAF.Application.Telemetry.LogPayloadAttribute> is also logged at `Debug`, as event 1004 `Payload`, formatted through <xref:YAF.Application.Telemetry.IRedactingFormatter>: each classified member is redacted by the host's redaction policy and an unclassified member is erased. `AddYafRedaction` in `YAF.Infrastructure` registers the formatter. Without a registered formatter, or with `Debug` off for the category, nothing is logged. Like `[Timeout]`, the marker is not inherited.

Mark a request only when its values help diagnose a failure, and classify each of its members first: an unclassified member is erased, not logged.

## The unit of work and domain events

<xref:YAF.Application.UnitOfWork.IUnitOfWork> runs a command's work as one transaction:

1. It runs the rest of the pipeline and the handler.
2. It saves the changes, then publishes the domain events that the changed aggregates raised. Repositories track every aggregate they add, load for change or remove in the scope's <xref:YAF.Application.UnitOfWork.IAggregateTracker>; after each save the unit of work takes the queued events from it.
3. Event handlers may change further aggregates, which raise further events, so it repeats step 2 until no event is left. Events still raised after ten rounds fail the command with `core.unit_of_work.event_depth_exceeded`.
4. It commits.

A failed result of the handler or of any event handler rolls everything back and is returned. The work may run again after a transient store failure, so a handler and a middleware have no effect outside the transaction.

<xref:YAF.Application.IDomainEventHandler%601> reacts to a domain event inside the command's transaction. Domain events do not go through the dispatcher or the pipeline. The publisher stamps each event's occurrence time from the `TimeProvider`, then runs its handlers in registration order and stops at the first that fails. An event handler sends no email, calls no other service and publishes nothing directly: the transaction may be rolled back or run again.

A query runs in one <xref:YAF.Application.UnitOfWork.IQueryTransaction>, a `READ ONLY` transaction: the store rejects a write, and the handler sees one consistent snapshot.

`YAF.Application` declares both contracts and implements neither. `AddYafDbContext` in `YAF.Persistence.EfCore` registers the implementations for an EF Core context (see the persistence article).

## Entry points that are not requests

A consumed integration event does not come through the dispatcher. Its handler runs inside a shorter pipeline that the service cannot change:

1. **Exception boundary.** A concurrency conflict and an unavailable dependency become the same errors as in the pipeline above. Any other exception goes to the consumer runtime, which logs it once and has the message delivered again.
2. **Timeout.** `[Timeout]` on the handler class, or `Yaf:Pipeline:DefaultTimeout`.
3. **Input guard.** The same check of every string of the event.
4. **Unit of work.** The handler's changes, the inbox row and the events it publishes commit together or not at all.

There is no authorization step, because the handler runs as the service's system principal, and no validation step. A request the handler sends through `IDispatcher` runs the whole pipeline: it must be `[SystemOnly]`, and it joins the handler's transaction, which the handler's result decides. See [Consuming](messaging.md#consuming) for the handler itself. Jobs, which come later, run the same way.

## Rules

1. Every use case is a command or a query, an immutable record whose result is `Result` or `Result<T>` (`YAF4001`). It carries exactly one authorization marker (see [Markers](authorization.md#markers)).
2. Exactly one handler per request (`YAF4005`, and the startup check across assemblies).
3. Handlers, validators and middleware are `internal sealed`. Middleware in a `YAF.*` assembly may be public, so that an app can name it as an anchor.
4. Handlers return results for business outcomes and never dispatch other requests (`YAF4002`).
5. Every validation check names an error of a catalogue. Validators check the input; aggregates keep checking their invariants.
6. The pipeline order is registered explicitly and approved in a test. Change `pipeline.approved.txt` only on purpose.
7. A middleware is safe to run twice and never swallows a failed result.
8. A handler or middleware has no effect outside the transaction: no HTTP call, no email, no direct publish.
9. Domain event handlers run inside the command's transaction, in registration order, and a failure rolls the command back.
10. Logs and spans carry request names and error codes, never request values. The one exception is the redacted payload of a request marked `[LogPayload]`, at `Debug`.
11. A handler passes its cancellation token on, so that `[Timeout]` can stop it.

## Configuration

`AddYafApplication` adds the application layer to the service collection. Its builder names the assemblies whose handlers are registered, with `AddHandlersFrom<TMarker>()`, where `TMarker` is any type of the assembly, and the pipeline, with `UsePipeline(…)`. It registers the dispatcher, the aggregate tracker and the domain event publisher per scope, the pipeline descriptor, the service's error catalogue, and the startup checks of the handlers and of duplicate error codes. It also registers the scope's execution context and tenant scope (see [The execution context's tenant](tenancy.md#the-execution-contexts-tenant)), the permission evaluator (see [The permission evaluator](authorization.md#the-permission-evaluator)) and a default security event recorder, which logs and counts, so the host must register logging and metrics, as every .NET host builder does. It adds `TimeProvider.System` only when no `TimeProvider` is registered yet. A second call adds to the same configuration and registers nothing twice. An assembly without a generated registry makes `AddHandlersFrom` throw.

Each service wraps the call in one method of its application project. The sample's Catalog service calls `builder.AddCatalogApplication()`:

[!code-csharp[](../../samples/conference/src/Services/Catalog/Application/ApplicationModule.cs#add-application)]

`AddYafApplication` binds the options of the privilege cache and of step-up authentication; their keys are listed under [Configuration](authorization.md#configuration) in the authorization article. It also binds <xref:YAF.Application.Pipeline.PipelineOptions> from the section `Yaf:Pipeline`, whose one key, `Yaf:Pipeline:DefaultTimeout`, is described under [Timeouts](#timeouts).

## Testing it

- Test a handler directly, without a host or a dispatcher: construct it with in-memory fakes of its ports, call `HandleAsync` and assert on the result and on what was stored. `YAF.Testing` has `InMemoryRepository<TAggregate, TId>`, `FakeUnitOfWork` and `FakeExecutionContext` (see the [testing article](testing.md#application-fakes)).
- Test the failure paths as well, and assert on error codes, never on messages: `result.ShouldFailWith(Session.Errors.TitleRequired)`.
- Test each validator rule with one broken member at a time, and check the error's code and its `Target`.
- Test your own middleware on its own, passing `next` as a delegate, including a request it stops early.
- A test name says the method, the scenario and the outcome, for example `Handle_BlankTitle_FailsAndStoresNothingAsync`.

### The approval test of the pipeline

Each service has one test that renders its pipeline and compares it with the committed file `pipeline.approved.txt`, so a reordered, added or removed step shows up in review. The sample's test registers the Catalog application as its host does and reads the descriptor:

[!code-csharp[](../../samples/conference/tests/Catalog/Application.Tests/PipelineApprovalTests.cs#pipeline-approval)]

`Approvals.Verify(text, "pipeline")` compares the text with `pipeline.approved.txt` in the directory of the test's source file. When they differ, or the file is missing, it writes `pipeline.received.txt` beside it and fails. Read the difference: the order decides, for example, whether a failed validation is recorded in telemetry and whether a step runs inside the transaction. When the change is intended, replace the approved file with the received file and commit it with the change. The test project sets `DeterministicSourcePaths` to `false`, as for every approval file.
