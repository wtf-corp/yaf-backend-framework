# Testing

`YAF.Testing` holds the helpers of tests that need no host: assertions on results, approval files, memento round trips, raised events, aggregate invariants and state machines, a clock the test moves by hand, fakes of the application ports, deterministic ids, synthetic personal data, the approval of an error catalogue and the architecture rules. A domain or application test project references `YAF.Testing` and, through it, `YAF.Application`, `YAF.Domain` and `YAF.Core`. It needs no host, no container and no database.

`YAF.Testing.Integration` holds the helpers of tests that start the app: a PostgreSQL container, a RabbitMQ container, a web application factory that runs the app in memory over a database of its own, a test issuer whose tokens the app validates, the operations on the app's messages, the security test pack and the transport conformance suite. It brings ASP.NET Core's test host, EF Core and Testcontainers, so only an integration test project references it.

The helpers depend on no test framework and no assertion library. When an assertion fails they throw <xref:YAF.Testing.YafAssertionException>, which any test framework reports as a failed test. Its message names what was expected and what was found by error codes, type names, ids and member paths, never by error messages or values, which may contain personal data. The approval helper is the one that shows text: it lists the lines that differ, which is why an approved file holds codes and names, never personal data.

The snippets come from the tests of `YAF.Testing` itself, which use a small booking model: the aggregate `Booking` with the child entity `BookingLine`, and the data classes `BookingData` and `BookingLineData` that implement their memento interfaces.

## Result assertions

<xref:YAF.Testing.ResultAssert> adds extension methods to <xref:YAF.Core.Results.Result> and `Result<T>`:

- `ShouldSucceed()` passes on a success and otherwise fails listing the error codes. On a `Result<T>` it returns the value, for further assertions.
- `ShouldFailWith(descriptor)` passes when the result is a failure and one of its errors has the code of the descriptor, usually a field of the error catalogue under test. Otherwise it fails listing the codes it found.

Both compare **codes**. An error message is text for people, which can change without breaking anyone; a code is the contract.

[!code-csharp[](../../tests/Testing.Tests/ResultAssertTests.cs#result-assert)]

## Approval files

<xref:YAF.Testing.Approvals>`.Verify(actualText, name)` compares a text with the committed file `<name>.approved.txt` next to the calling test, line by line. It is for contracts that change only on purpose: the codes of an error catalogue, the stable ids of protected fields, inventories and schemas. Line ends do not matter, and neither does a line end after the last line.

[!code-csharp[](../../tests/Testing.Tests/Approvals/ApprovalsTests.cs#approvals)]

When the texts differ, or the approved file is missing, the helper writes `<name>.received.txt` beside it and fails listing the added lines with `+` and the removed lines with `-`. When a difference is intended, read each listed line, replace the approved file with the received file and commit it with the change that caused it. Never commit a received file; the repository's `.gitignore` excludes `*.received.*`. When the texts are equal again, the helper deletes a stale received file.

### `DeterministicSourcePaths`

The helper finds the directory of the calling test through `[CallerFilePath]`, the path the compiler records for the source file. A build with `ContinuousIntegrationBuild` set to `true` is a deterministic build: it turns on `DeterministicSourcePaths`, and the compiler then maps the repository root to `/_/`. In this repository the root `Directory.Build.props` sets `ContinuousIntegrationBuild` on GitHub Actions. The recorded path becomes `/_/tests/…`, a directory that does not exist on the build machine, and the approved file cannot be found.

A test project that calls `Approvals.Verify` therefore sets the property to `false`, as `tests/Testing.Tests/Testing.Tests.csproj` does. It affects only the test assembly, which is never published, so released packages keep their deterministic paths. When the property is missing, the helper fails with a message that names `DeterministicSourcePaths` instead of reporting a missing approved file.

## Memento round trips

Every entity writes its state into a memento in `Snapshot` and reads it back in `Restore`, both by hand. <xref:YAF.Testing.MementoAssert>`.RoundTrips(entity, mementoFactory)` proves that nothing is lost on the way: it snapshots the entity into a memento from the factory, restores a new entity from it with the static `Restore` of `IOriginator`, snapshots that into a second memento and compares the two.

[!code-csharp[](../../tests/Testing.Tests/MementoAssertTests.cs#memento-round-trip)]

- Every property of the memento interface and of the interfaces it inherits is compared with `Equals`.
- A property of type `IList<TChild>` whose items are child mementos is compared item by item, matched by id, with the same rule.
- A failure names the path of the first member that differs, such as `Lines[<id>].Quantity`, and no value.
- Give the entity a value in every member, so that a member the restore forgets differs from its default. Run the test again with the nullable members `null`.

The factory is usually the data class that infrastructure declares for the memento interface.

### From the generated data class

`MementoAssert.RoundTrips<TData>()` starts from the data class instead of from an entity, usually the one `[MementoData]` generates: `MementoAssert.RoundTrips<SessionData>()`. It creates a `TData`, fills every member the domain owns with a distinct value that is not the default, restores the entity that declares the memento interface with its static `Restore`, snapshots that entity into a second `TData` and compares the two as the overload with an entity does.

- The entity is the type in which the memento interface of `TData` is nested. A data class without such an interface fails naming the data class.
- The filled member types are the primitives, typed ids, enums, smart enumerations, the value objects of `YAF.Domain.ValueObjects` and their nullable forms. Each child collection gets one child from the memento's factory method, filled the same way.
- The members that persistence fills, the tenant, the stamps and the deletion, keep their default and are not round-tripped.
- A member of another type fails naming the member. Round-trip that memento with the overload that takes an entity and a memento factory.

## Events and invariants

<xref:YAF.Testing.DomainEventAssert>`.Raised<TEvent>(aggregate)` returns the first queued event of that type, for assertions on its members, or fails listing the event types that were raised. It does not dequeue, so the aggregate's queue stays as it was:

[!code-csharp[](../../tests/Testing.Tests/DomainEventAssertTests.cs#domain-event-assert)]

<xref:YAF.Testing.AggregateAssert>`.InvariantsHold(aggregate)` calls `CheckInvariants` and fails listing the codes of the broken invariants. Call it after each behaviour and after a restore:

[!code-csharp[](../../tests/Testing.Tests/AggregateAssertTests.cs#aggregate-assert)]

## State machines

<xref:YAF.Testing.StateMachineAssert>`.IsWellFormed(machine, initial, finals)` checks a definition as a whole: every state is reachable from `initial`, and every state that is not in `finals` has a transition to another state. A transition from a state to itself is not an exit. When the state type is an enum, every value of the enum is checked, so a value the definition forgets is reported as unreachable; otherwise the states are those the definition names. A failure names the unreachable states and the states without an exit.

[!code-csharp[](../../tests/Testing.Tests/StateMachineAssertTests.cs#state-machine-assert)]

## The test clock

Domain code takes time as a value; code outside the domain reads it from a `TimeProvider`. <xref:YAF.Testing.TestClock> serves both: pass `Now` to a behaviour, and `TimeProvider` to code that reads the time. Both report the same instant. The parameterless constructor starts at `2026-01-01T00:00:00Z`; the other takes the start. Time moves only through `Advance` and `SetNow`, never by itself and never backwards.

[!code-csharp[](../../tests/Testing.Tests/TestClockTests.cs#test-clock)]

## Application fakes

An application test runs a handler or a middleware with fakes of the ports it depends on, without a host:

- <xref:YAF.Testing.FakeExecutionContext> is an execution context and its own accessor. `ForUser(user, tenant)` acts as a user, `ForSystem(reason, tenant, initiator)` as the system, and `WithCorrelation(id)` returns a copy with another correlation id. `WithActor(actor)`, `WithoutTenant()` and `WithAdditionalTenants(tenants)` return copies with another actor, with no tenant, or with tenants it may also read. Its origin is `test`.
- <xref:YAF.Testing.FakeUnitOfWork> runs the work and counts what a real unit of work would do: `Commits` for a success, `Rollbacks` for a failed result of the work or of a domain event handler. It has no transaction, so a rollback undoes nothing. An exception propagates and counts neither.
- Given an `IAggregateTracker` and an `IDomainEventPublisher`, `FakeUnitOfWork` also runs the rounds of domain events before it counts the commit, and `Rounds` lists how many events each round published. Events still raised after the tenth round fail the work with `ApplicationErrors.DomainEventDepthExceeded`. The parameterless constructor publishes nothing.
- <xref:YAF.Testing.InMemoryRepository%602> keeps aggregates in memory by id. Derive one per aggregate that also implements the application's repository interface. It tracks every aggregate it adds, finds, updates or removes, so a `FakeUnitOfWork` given the same tracker publishes their events. It keeps the instances themselves and checks no version; `Stored` lists them.
- <xref:YAF.Testing.RecordingIntegrationEventPublisher> is an `IIntegrationEventPublisher` that records each event with its `PublishOptions`, in order, and sends nothing; there is no outbox behind it. `Published()` lists the events with their options, `Published<T>()` the events of a type. Created with a host environment of Production, it throws.
- <xref:YAF.Testing.FakeKeyProvider> is an `IKeyProvider` that gives every key purpose one random 256-bit key with the id `fake-1`, generated on first use and kept for the life of the instance. No key is fixed in code, so what one instance protected another cannot read.
- <xref:YAF.Testing.FakeFieldProtector> is an `IFieldProtector` that records the rows it protects and unprotects, in `Protected` and `Unprotected`, and stores each value as `fake:` and its base64url text, so the stored text does not show the clear value as is, though nothing is encrypted. `DestroySubjectKey(subject)` erases a data subject's values as destroying its key does. Created with a host environment of Production, it and `FakeKeyProvider` throw.
- <xref:YAF.Testing.TestIds> gives version 7 UUIDs that are the same on every run: `NextGuid()`, or `Next<TId>()` for a typed id. Two instances with the same seed give the same sequence.
- <xref:YAF.Testing.SyntheticData> gives personal data that is obviously fake: `Email(1)` is `attendee-0001@example.test` and `Name(2, "Speaker")` is `Speaker 0002`.

None of the fakes but `FakeKeyProvider` is thread-safe.

## The error catalogue

Clients match on error codes, so a changed code is a breaking change. <xref:YAF.Testing.ErrorCatalogAssert>`.MatchesApproved(assemblies)` compares the errors the given assemblies declare with the approved file `errors.approved.txt` next to the calling test. Each error is one line `<code> | <Kind> | <template>`, ordered by code, and the comparison is the one of [approval files](#approval-files), received file included.

- Pass every assembly whose errors a client of the service can receive: the service's own and YAF's, whose codes start with `core.`.
- An assembly's errors are read from the error registry that its `[YafService]` attribute names; the generator emits both in a project that sets `YafServiceCode`. An assembly without the attribute adds nothing.
- Two errors with one code fail before any file is compared, naming the code and the type and field of each declaration.
- The optional `name` replaces `errors` in the file name.
- The test project sets `DeterministicSourcePaths` to `false`, as for every approval test.

## Integration event contracts

A consumer in another service reads the JSON of an integration event, so a changed member breaks it. <xref:YAF.Testing.ContractAssert>`.MatchesApproved(assemblies)` compares the contracts the given assemblies declare, the types marked `[IntegrationEvent]`, with the approved file `contracts.approved.txt` next to the calling test. Each public property is one line `<wire name> | <json name> | <json type> | required or optional | classification`, ordered by wire name and then by JSON name, and the comparison is the one of [approval files](#approval-files), received file included.

- The JSON name is the one of `[JsonPropertyName]`, or the camelCase name; a property marked `[JsonIgnore]` is left out.
- The JSON type is `string`, `integer`, `number`, `boolean`, `array<…>` or `object`, with a format where one is known: `string(uuid)` for a `Guid` or a typed id, `string(date-time)`, `integer(int32)`, `string(enum)`.
- A member of a nullable type is optional, every other one required.
- The classification is the member's YAF classification, such as `Public` or `Personal(<category>)`, or `unclassified`.
- An added line is an additive change to approve. A changed or removed line breaks consumers: add a new version of the contract (`…V2`) beside the old one instead.
- The optional `name` replaces `contracts` in the file name. The test project sets `DeterministicSourcePaths` to `false`.

The sample's Catalog approves the contracts it publishes:

[!code-csharp[](../../samples/conference/tests/Catalog/Application.Tests/ContractApprovalTests.cs)]

## Architecture rules

<xref:YAF.Testing.YafArchitectureRules>`.For(assemblies)` returns a <xref:YAF.Testing.YafArchitectureRuleSet> over an app's assemblies: its layers and its test assemblies. `Check()` fails listing every violation, one per line; `Violations()` returns the same lines without failing. `SharedTables()` lists the classes marked `[SharedAcrossTenants]`, whose tables have no tenant, one line per class as `{full name}: {reason}`, ordered by name; it fails nothing, and an app approves the list so that a new shared table is reviewed (see [Tables without a tenant](tenancy.md#tables-without-a-tenant)). `For` with no assembly throws, so a check cannot pass without checking anything. The rules are built on ArchUnitNET.

- A layer is the last part of an assembly's name: `.Domain`, `.Application`, `.Infrastructure` or `.Api`, from the inside out. A layer references only inner layers, and nothing references an Api assembly.
- A domain assembly references only `YAF.Core`, `YAF.Domain` and `System.*`.
- Only test assemblies, whose names end in `Tests`, reference a `YAF.Testing` package.
- Aggregate roots have no public constructor and no public setter.
- Domain events are records named with a past-tense verb that carry no aggregate type.
- Handlers, validators, repositories and middleware are `internal sealed`. Middleware in one of YAF's own packages may be public, so that an app can name it when it orders its pipeline; an app assembly such as `YAF.Contoso` is checked like any other.
- Every request type carries exactly one authorization marker: `[RequiresPermission]`, `[UserScoped]`, `[SystemOnly]` or `[AllowAnonymousRequest]` (see [Markers](authorization.md#markers)).
- No field or property of an integration event contract, inherited ones included, nor of a type nested in one, carries a typed id, alone, nullable or as a type argument: a contract carries plain ids (ADR-0048). A typed id of an assembly not passed to `For`, such as `UserId` of `YAF.Core`, counts too. A contract that cannot be loaded is a violation, not skipped.
- No type is both a job and an integration event contract: when a job carries the data of a contract, they are two types.

Only the references that the compiled assembly records count: those whose types it uses. A class is recognised by the YAF contract it implements, a repository by a name ending in `Repository`; abstract classes are not checked, except as integration event contracts.

## Log assertions

<xref:YAF.Testing.LogAssert>`.ContainsNo(logs, value)` fails when a record collected by a `FakeLogCollector` (`Microsoft.Extensions.Logging.Testing`) contains the value, compared ordinally. It searches each record's formatted message, its state properties, its scopes and the messages of its exception and the inner exceptions. The failure names each offending record by its category, its event id and where the value was found, never the value itself. It reads the records and clears nothing.

Use it with a value the test sent, such as `SyntheticData.Email(1)` or a generated secret: logs carry names, ids and error codes, never values. A unit test passes a `FakeLogger<T>` over its own collector to the class under test; an integration test passes the factory's `Logs`.

## Integration tests

<xref:YAF.Testing.Integration.YafPostgreSqlFixture> starts one PostgreSQL container, image `postgres:19`, for the tests that share it, usually an xUnit collection. `CreateDatabaseAsync(name)` creates a database of the caller's own and returns its connection string; `CreateDatabaseWithRolesAsync(name)` creates one with a migrator, a runtime and a maintenance login, as in production. The superuser's password is generated for each fixture. Docker must be running.

The container serves TLS. Each fixture generates a CA and a server certificate signed by it, whose alternative names are `localhost`, `127.0.0.1` and `::1`, and writes them to a temporary directory of its own that disposing the fixture deletes; the CA's key is never written. Every connection string the fixture returns, also those of `CreateDatabaseAsync` and `CreateDatabaseWithRolesAsync`, sets `SSL Mode=VerifyFull` and names that CA as its `Root Certificate`, as an app requires outside Development. So every test that connects through the fixture, or through `YafWebApplicationFactory`, is encrypted and verifies the server. That removes one obstacle to starting a host in an environment other than Development; the app may need other settings there, such as `Redaction:Hmac:Key`. If the container is reached at a host the certificate does not name, the fixture's start fails, naming the host; it never falls back to a weaker SSL mode. A test of the refusal of an unverified connection lowers the mode itself, for example with `new NpgsqlConnectionStringBuilder(connectionString) { SslMode = SslMode.Prefer }`.

<xref:YAF.Testing.Integration.YafWebApplicationFactory%602> starts the app in memory. `TEntryPoint` is a type in the app's assembly, usually its `Program`; `TDbContext` is the app's context, registered with `AddYafPostgres`. The constructor takes the name of the app's connection string: `new YafWebApplicationFactory<Program, CatalogDbContext>("catalog")`, or a derived class that passes it, used as an xUnit class fixture.

- Before the first test, `InitializeAsync` starts a container, creates a database with its three logins (migrator, runtime and maintenance), gives the app the runtime login as `ConnectionStrings:<connectionName>`, the migrator login as `ConnectionStrings:<connectionName>-migrator`, the maintenance login as `ConnectionStrings:<connectionName>-maintenance` and the two roles' names under `Postgres:Roles:<connectionName>`, and starts the app. The app's migrator runs once as the app starts, before any of the app's hosted services, such as the audit sealer: it migrates, grants the runtime role and checks row-level security (see [Testing it](tenancy.md#testing-it) in the tenancy article). A missing policy, or any other failure of the migrator, fails the start.
- The app runs in the Development environment, with the directory of `TEntryPoint`'s assembly as its content root. Starting it in the Production environment throws.
- The app reads the factory's `Clock`, a <xref:YAF.Testing.TestClock>, instead of its own `TimeProvider`.
- `NewTenant()` returns a tenant no other call returned. Tests isolate their data by a tenant of their own, not by cleaning the database.
- `Auth`, a <xref:YAF.Testing.Integration.Auth.TestAuth>, is the test issuer and the app's privilege source: `Auth.User(user).InTenant(tenant).With(...)` grants permissions, and `client.As(user, tenant)` makes every later request of the client carry a token of that user and name the tenant. A request without `As` has no token. There is no test scheme that skips token validation (see [Testing it](authentication.md#testing-it) in the authentication article).
- `SeedAsync(tenant, actor, seed)` runs a test's own work in a scope of the app with that tenant and actor, as the runtime role.
- `SecurityEvents` lists the security events the app recorded, in order.
- `Audit`, an <xref:YAF.Testing.Integration.AuditOperations>, runs the app's audit sealer and chain verifier once, so that a test need not wait for the sealer's interval: `await factory.Audit.SealAsync()` seals the rows committed so far, then `await factory.Audit.VerifyAsync()` returns whether every tenant's chain verified. Both run as the system principal inside a cross-tenant elevation, and throw when the app's context does not implement `IAuditDbContext`.
- `Logs`, `Spans` and `Metrics` hold the app's telemetry (see [The app's telemetry](#the-apps-telemetry)).
- `Messaging`, a <xref:YAF.Testing.Integration.MessagingOperations>, reads and drives the app's messages (see [Messages](#messages)).
- `Jobs`, a <xref:YAF.Testing.Integration.JobsOperations>, runs the app's due jobs and lists its pending and parked ones, and `Cron`, a <xref:YAF.Testing.Integration.CronOperations>, runs a cron job by its name (see [Jobs and cron](#jobs-and-cron)).
- A derived factory that overrides `ConfigureWebHost` calls the base method.

### The app's telemetry

The factory collects what the app writes, from its start until it stops. Reading any of the three starts the app.

- `Logs` is a `FakeLogCollector` with every record of every category from `Debug` up, whatever the app's own log levels. Assert on it with `LogAssert.ContainsNo`.
- `Spans` lists the finished spans of the `YAF.*` activity sources that ended in one of the app's requests or in `SeedAsync`, in the order they ended; a copy, taken at each read. Activity sources are shared by the whole process, so a span the app starts outside a request or `SeedAsync` is not listed, and neither is a span of another source, such as ASP.NET Core's or Npgsql's. Two factories in one process do not share spans.
- `Metrics`, a <xref:YAF.Testing.Integration.Telemetry.MetricsCollector>, holds the measurements of the `YAF.*` meters that the app created through its `IMeterFactory`. `GetMeasurements<T>(instrumentName)` returns a copy of those recorded so far, with their tags: `Metrics.GetMeasurements<double>("yaf.request.duration")`. A meter created with `new Meter(…)` belongs to no host and is not collected; observable instruments are not polled.

### Messages

The factory runs the app on the [in-memory transport](transport-in-memory.md): it sets `Messaging:Transport` to `InMemory` and `Messaging:Topology` to `Provision`, unless a derived factory names another transport (see [A broker in a container](#a-broker-in-a-container)). The app calls `AddYafMessaging` with `UseTransportFromConfiguration()`. `factory.Messaging` gives the operations on that transport; reading it starts the app, and it throws when the app has no transport or its own configuration names another one.

- `WaitForIdleAsync(ct)` waits until the app is idle: its outbox relay has published every row that is due and not parked, and no message is queued or in a handler, including what a handler published in turn. The relay is woken instead of awaited for its poll interval, so the test clock need not move. The wait does not end while a row waits for its backoff after a failed publish, or while a message waits for its not-before time, both on the app's clock, or while a row is held behind a parked row of its tenant and partition key; pass a `ct` with a timeout where a test may leave one.
- `Published<T>()` returns the events of type `T` the app published, in order. Call `WaitForIdleAsync` first, so that the relay has published what the app committed.
- `DeliverAsync(event, tenant, initiator, partitionKey, ct)` hands an event to the app's consumers that take its type, as a broker would deliver it from another service, in an envelope with a new message id. The handlers run under `tenant`; `initiator` is whom their changes are stamped with and grants them no permission. The app registers the event type with `PublishEventsFrom`.
- `RedeliverAsync(messageId, ct)` delivers a message again with its id: a dead letter to its consumer, which takes it out of `DeadLetters`, or a message delivered before to the consumers that took it, as a broker's duplicate. The inbox then skips it. A dead letter's id is its `MessageId` in `DeadLetters`. `DeliverAsync` does not return the id it gives a message, so a test reads it from the consumer's inbox row, the column `message_id` of `yaf_inbox`. An unknown id throws.
- `DeadLetters` lists the messages the app's consumers dead-lettered and that were not delivered again, as <xref:YAF.Infrastructure.Messaging.Consuming.DeadLetteredMessage>: consumer, reason, delivery count, message id, type and tenant.

The transport is per host, so a test proves each side of an exchange on its own host: the producer's test reads `Published<T>()`, the consumer's test hands the same contract to its host with `DeliverAsync`. A host a test builds without the factory gets the same operations from `MessagingOperations.For(host.Services)`; it throws unless the host's `Messaging:Transport` is `InMemory`.

### Jobs and cron

`factory.Jobs` and `factory.Cron` run the app's background work from a test, so that a test need not wait for the runners' poll interval. Reading either starts the app, and either throws when the app does not call `AddYafJobs`. They drive the app's own job runner and cron trigger, so a job is claimed, run and settled as in production.

- `RunDueAsync(ct)` runs every due job of every queue, also the due jobs those jobs schedule, and waits until they have ended. It returns how many runs ended during the call, failed ones included. The app's own runners work at the same time and may take a job before the call, so assert what a job did, not the count. A job is due on the app's clock: move the factory's `Clock` to run a delayed job. A failed job is due again only after its backoff, so the call does not try it again. Do not call it from a job's handler: it would wait for that job.
- `Scheduled<T>()` returns the pending jobs of type `T`, oldest first and without their payloads: those that are due, those scheduled for later and those that wait for their next attempt. It throws when the app has no handler of `T`. The app's runners take a due job by themselves, so a job is certain to be listed only while it is not due.
- `Parked` returns the parked jobs of every type, which are not tried again, oldest first and without their payloads.
- `factory.Cron.TriggerAsync(name, ct)` runs the cron job of that name now, whatever its schedule and also when it is disabled, then runs every due job as `RunDueAsync` does, so the jobs it fans out have run too when it returns. A cron job that fails does not throw here; it is tried again after its backoff, as any job. An unknown name throws.

Both lists are read from the database at each call and hold the jobs of every tenant and of none, so a test picks its own by `Tenant`. Each read runs as the system principal inside a cross-tenant elevation, so the app records `elevation.started` and `elevation.ended`.

Outside a test they refuse to run: `RunDueAsync` and `TriggerAsync` throw in the Production environment. They also throw in a host that is not started and in a migrator, which has no job runners.

A job that a command delayed by an hour runs once the clock has moved:

[!code-csharp[](../../tests/Testing.Integration.Tests/FactoryJobsTests.cs#factory-jobs)]

A cron job, triggered by its name, schedules a job in each tenant that has notes:

[!code-csharp[](../../tests/Testing.Integration.Tests/FactoryJobsTests.cs#factory-cron)]

### Waiting for background work

<xref:YAF.Testing.Integration.Eventually>`.Async(assert, timeout, ct)` runs an assertion about work that completes in the background, such as a projection, until it passes. For messages on the in-memory transport, `factory.Messaging.WaitForIdleAsync()` is the wait. The assertion runs at least once and then every 50 milliseconds; once the timeout has passed, the failure of the last attempt is thrown as it was. A zero timeout runs it once, and a negative one throws. The wait is real time, not the factory's `Clock`: moving the test clock does not shorten it. Cancelling `ct` stops the polling with an `OperationCanceledException`.

### A broker in a container

<xref:YAF.Testing.Integration.YafRabbitMqFixture> starts one RabbitMQ container, image `rabbitmq:4.4`, for the tests that share it, usually an xUnit class or collection fixture. `ConnectionString` is the broker's AMQP URI once the fixture has started. The broker user's password is generated for each fixture, and the container is removed when the fixture is disposed. Tests that share the broker keep apart by the names of their exchanges and queues. Docker must be running.

To run an app on another transport, derive the factory and override `MessagingConfiguration()`. It returns the messaging settings the factory gives the app, by default `Messaging:Transport` `InMemory` and `Messaging:Topology` `Provision`. An override returns the transport's key and every setting the transport reads, such as `ConnectionStrings:rabbit` from the fixture; a setting it leaves out is not given, so it returns `Messaging:Topology` too. The app registers the transport itself, as the sample's services do with `AddRabbitMq()`. On another transport `factory.Messaging` throws: the test reads what the app did through its endpoints, its database or the broker.

### The sample across services

The sample's `samples/conference/tests/Messaging.IntegrationTests` starts Catalog and Registrations, each in a factory of its own with its own database, and checks that a session published through Catalog's API reaches Registrations' summary, and that a second delivery changes it once. The environment variable `CONFERENCE_TEST_TRANSPORT` chooses the transport, `InMemory` by default or `RabbitMq`; the CI job runs the tests once per value. Only the settings differ:

[!code-csharp[](../../samples/conference/tests/Messaging.IntegrationTests/ConferenceBroker.cs)]

On `RabbitMq` the broker carries the event, and Registrations starts first, so that its queue exists before Catalog publishes. On `InMemory` two hosts cannot talk, so the test hands what Catalog published to Registrations with `factory.Messaging`, as a broker would.

The sample's end-to-end tests, `samples/conference/tests/EndToEnd`, start the whole sample under its Aspire AppHost: PostgreSQL, RabbitMQ, both migrators and both APIs on the RabbitMQ transport. The collection fixture starts the AppHost once through `DistributedApplicationTestingBuilder` of `Aspire.Hosting.Testing`, gives it a signing key generated for the run and the grants of its test users, and waits until both APIs are healthy. The tests drive the APIs over HTTP only: a session created and published through Catalog is read back from Registrations through `GET /api/v1/session-summaries/{id}`, polled with `Eventually.Async`. They carry `Category=E2E` and `Category=Docker`.

## The transport conformance suite

<xref:YAF.Testing.Integration.TransportConformance> is an abstract xUnit suite that every transport's test project derives from, and so can an app's own transport. Its cases are the publish and receive round trip, redelivery after a handler's failure, dead-lettering after the delivery limit, the poison message, order per partition key, delay, topology validation and provisioning, the health check, graceful shutdown, and that the transport has exactly the capabilities the class declares. The suite carries `[Control("C-RS-1")]`.

A further case checks that disposing of a subscription returns only after the last settlement is recorded.

The suite starts no container and references no broker package. The deriving class gives:

- `Capabilities`: the transport's own capabilities. A case that needs one that is not declared is reported as skipped, never as passed.
- `MaxDeliveries`: how often the transport delivers a message whose handler asks for it again before it dead-letters it.
- `CreateTransportAsync(app, service, ct)`: a new transport for each case, configured with that app and service name, its topology not provisioned, reaching its broker however the class decides. Each case uses names of its own, so cases that share a broker do not meet.
- `ReadDeadLetteredIdsAsync(transport, queue, ct)`: the ids the transport dead-lettered from a queue. The suite reads them from the in-memory transport itself; another transport with `DeadLetter` overrides it.
- `Timeout`, optionally: how long a case waits for a message, 10 seconds by default.

The in-memory transport derives it with a host of its own per case, built as an app builds one, and resolves the transport by its key:

[!code-csharp[](../../tests/Conformance.InMemory.Tests/InMemoryTransportConformance.cs)]

The RabbitMQ transport derives it in `tests/Conformance.RabbitMq.Tests` over the broker of `YafRabbitMqFixture`, and reads the dead letters from the queue `<queue>.dead` (see [Testing it](transport-rabbitmq.md#testing-it)).

The analyzer `YAF6001` reports a use of `IMessageTransport` outside `YAF.Infrastructure` and the transport packages. A use inside a class that derives from `TransportConformance` is not reported (its rule 3), so an app's own conformance class may resolve and call its transport; a helper class next to it may not (see [`YAF6001`](analyzers.md#yaf6001)).

## Control tags

<xref:YAF.Testing.ControlAttribute> tags a test, or a class of tests, with the id of the control or security tenet it proves, such as `[Control("S1")]` or `[Control("C-AC-1")]`. A test that proves several controls carries the attribute once per control. It is a plain attribute, not a trait of a test framework, so it works with any of them. The sample's `CatalogTokenAttacks` carries `[Control("S1")]`.

## The security test pack

`YAF.Testing.Integration.Security` holds suites that every service runs against its own app. A test class inherits each suite, names the app's factory and fills in what the suite needs to know about the app; the inherited tests do the rest. The sample's are in `samples/conference/tests/Catalog/Api.IntegrationTests/Security/`.

| Suite | Proves | Described in |
|---|---|---|
| <xref:YAF.Testing.Integration.Security.TokenAttacks%602> | Ten kinds of bad token are refused with `401` | [Authentication](authentication.md#testing-it) |
| <xref:YAF.Testing.Integration.Security.ApiKeyAttacks%602> | A malformed, unknown or expired API key is refused with `401`, a revoked one once the 60-second cache window has passed, and a valid one acts as its owner; with API keys disabled, a key grants nothing and the other cases are skipped | [Authentication](authentication.md#testing-it) |
| <xref:YAF.Testing.Integration.Security.AuthorizationInventory%602> | Every endpoint declares its access, as its request's marker says, and the list matches `authorization.approved.txt` | [Authorization](authorization.md#testing-it) |
| <xref:YAF.Testing.Integration.Security.PrivilegeRevocation%602> | A revoked permission is refused at once when privileged, and once the cache's lifetime has passed when not | [Authorization](authorization.md#testing-it) |
| <xref:YAF.Testing.Integration.Security.CrossTenantRequests%602> | A request that names the wrong tenant is refused and changes no row | [Tenancy](tenancy.md#testing-it) |
| <xref:YAF.Testing.Integration.Security.AsyncIdentity%602> | A message that carries a user as initiator is handled as the system principal and its changes are stamped with that user; the consumer's `[SystemOnly]` request runs, and a `[RequiresPermission]` or `[UserScoped]` request sent as a consumer is refused with `core.authorization.system_actor`, whatever the user may do. Without a `[UserScoped]` request that case is skipped. The job cases prove the same for a job a user scheduled: it runs as the system principal `job:<name>` with that user as initiator, and still runs when the user has lost the permission; its `[SystemOnly]` request runs, and a `[RequiresPermission]` or `[UserScoped]` request sent from the job is refused with `core.authorization.system_actor`. They report themselves skipped, never passed, until the deriving class overrides `CreateJob` to return a job of the app, whose handler succeeds at its first attempt in an empty tenant and dispatches a `[SystemOnly]` request | [Actor and initiator](authorization.md#actor-and-initiator) |
| <xref:YAF.Testing.Integration.Security.InputGuard%602> | A command with a control character or an unpaired surrogate is refused with `core.input.invalid_characters`, and `<`, `>` and `&` come back unchanged | [The pipeline](application-pipeline.md#the-pipeline) |
| <xref:YAF.Testing.Integration.Security.LogLeaks%602> | Personal data and a secret sent to the app appear in no log record, span or metric tag, and no bearer token in a log record | [Log leaks](#log-leaks) |
| <xref:YAF.Testing.Integration.Security.StartupGuards%602> | In Production the app refuses to start with an unsafe option on and not acknowledged, without a privilege source, or with `*` in `Cors:AllowedOrigins`, and names it. The CORS case is skipped in an app without `AddCors()`, and fails when the app's services were never read | [Startup guards](#startup-guards) |
| <xref:YAF.Testing.Integration.Security.TransportSecurity%602> | Every endpoint sends the security headers, answers a CORS preflight from an unlisted origin without a CORS header, trusts no forwarded header by default, and sends HSTS outside Development. No case is skipped | [Transport security](#transport-security) |
| <xref:YAF.Testing.Integration.Security.Limits%602> | An oversized body, deeply nested JSON and an unknown member are refused with `400` and `core.request.malformed`, and a huge page size is clamped or refused. The oversized body is skipped when its endpoint refuses `{}` itself; the page size is skipped in an app without a `[ListQuery]` endpoint, and until the deriving class overrides `SeedListAsync` | [Limits](#limits) |

<xref:YAF.Testing.Integration.Security.RowLevelSecurityAssert>`.AllTenantTablesProtectedAsync(db)` fails unless every tenant-owned table of the context's model is under row-level security (see [Testing it](tenancy.md#testing-it) in the tenancy article).

### Log leaks

`LogLeaks<TEntryPoint, TDbContext>` takes the app's factory. A service overrides `Probes(markers)`, which returns new requests that carry the markers wherever the app takes personal data or secrets: a body, a route, a query or a header. If the probes need permissions, it overrides `Permissions` too; there are none by default. <xref:YAF.Testing.Integration.Security.LeakMarkers> holds a synthetic e-mail address, a synthetic name and a random secret, each with a random part of its own that the suite looks for, so a marker that was escaped, encoded or cut short is found too.

Each test sends every probe as a new user in a new tenant who holds `Permissions`, with a token of the test issuer. The suite reads the records from `Logs` with `LogAssert.ContainsNo`, the spans from `Spans`, and the tags of every metric the app records while the probes run. Its four tests are `MarkersAreInNoLogRecord`, `MarkersAreInNoSpanAttribute`, `MarkersAreInNoMetricTag` and `BearerTokenIsInNoLogRecord`; the last also sends the first probe with a token signed by another key, which the app refuses. Every record counts, ASP.NET Core's too. A failure names the kind of marker and where it was found, never the value. The sample's Catalog API runs it on the request that creates a session, once accepted and once refused by the validator:

[!code-csharp[](../../samples/conference/tests/Catalog/Api.IntegrationTests/Security/CatalogLogLeaks.cs)]

### Startup guards

`StartupGuards<TEntryPoint, TDbContext>` needs nothing from the service: a test class derives from it with the app's entry point and context, overrides nothing and takes no factory. `YafWebApplicationFactory` refuses Production, so each test starts the app in a plain `WebApplicationFactory<TEntryPoint>` of its own, in Production, with the app's own services, no test double and no database. Each host gets a generated `Redaction:Hmac:Key`, and a privilege source that grants nothing when the app registers none, so that it gets as far as the startup checks.

- `EachUnsafeOptionOnFailsNamingIt` turns on each unsafe option the app registered, alone and not acknowledged, and expects an `OptionsValidationException`, or an `AggregateException` holding one, with a failure that names its key. The app must register at least one, as `AddYafDbContext` does with `Persistence:DisableRowLevelSecurity`.
- `EachRequiredExtensionPointMissingFailsNamingIt` removes the privilege source and expects the `InvalidOperationException` of `UseYafHttp` that names `IPrivilegeSource`.
- `AcknowledgedUnsafeOptionsFailNothingNamingThem` turns on every unsafe option and lists each in `Security:AcknowledgedUnsafe`, and expects no failure to name one.
- `CorsAnyOriginInProductionFailsNamingIt` sets `Cors:AllowedOrigins` to `*` and expects a failure that names the key. In an app that does not call `AddCors()` it is skipped, since there is no CORS to configure. When the start fails before the app's services were read, nothing tells whether the app has CORS, so the test fails with the outcome of the start instead of being skipped.

Other failures of an unconfigured Production host, such as a missing connection string, do not count.

### Transport security

`TransportSecurity<TEntryPoint, TDbContext>` takes the app's factory and needs nothing else from the service. It finds the app's endpoints from its routes, and each test sends every endpoint a request for each of its HTTP methods. None of its tests is skipped.

- `EveryEndpointSendsTheSecurityHeaders` expects `X-Content-Type-Options: nosniff`, the configured `Content-Security-Policy`, `Referrer-Policy` and `Permissions-Policy`, and `Cache-Control: no-store`, or `private, no-cache` with an `ETag`, whatever the status.
- `APreflightFromAnUnlistedOriginIsRefused` sends a preflight from `https://unlisted.example` and expects no `Access-Control-*` header. An app without `AddCors()` passes too; one that lists that origin fails.
- `NoForwardedHeaderIsTrustedByDefault` sends `X-Forwarded-For` and `X-Forwarded-Proto` over HTTP from `127.0.0.1` and expects the request to keep its address and scheme. An app that trusts a proxy at `127.0.0.1` fails.
- `HstsOutsideDevelopment` starts a host of its own in the Staging environment, with a generated `Redaction:Hmac:Key`, and expects `Strict-Transport-Security: max-age=31536000; includeSubDomains` on every HTTPS response. The app's other startup checks must pass there with the factory's settings.

### Limits

`Limits<TEntryPoint, TDbContext>` takes the app's factory. The three body tests go to one endpoint that accepts `application/json`, a `POST` one where there is one; a controller action without `[Consumes]` counts when a parameter is bound from the body. An app without such an endpoint fails them.

- `AnOversizedBodyIsRefused` sends a body one byte above the endpoint's `[RequestSizeLimit]`, or above `Http:MaxRequestBodyBytes` without one. Before it, `{}` padded with spaces to exactly the limit goes to the same endpoint. If that is already refused with `core.request.malformed`, the limit cannot be seen and the test is skipped.
- `DeepJsonIsRefused` sends arrays nested 64 levels. It asserts the refusal only: an endpoint that expects an object may refuse the type, not the depth.
- `AnUnknownMemberIsRefused` sends an object with a member that no request has.
- `AHugePageSizeIsClampedOrRefused` asks the app's first `[ListQuery]` endpoint for the largest `limit` an `int` holds, in a host of its own with `Paging:MaxLimit` at 2. It expects a refusal with `core.request.malformed` or a page of at most two items. It is skipped in an app without such an endpoint, which has no list to page.

The page size test needs rows, or a missing clamp could not be seen. A service overrides `SeedListAsync(caller, path, count, ct)`, which creates `count` rows that the list at `path` returns to `caller`, for example with `POST` requests of `caller`, and returns `true`. The default creates none and returns `false`, and the test is skipped.

## Rules

1. Assert on error **codes** with `ResultAssert`, never on error messages.
2. Approved files change only on purpose: read every listed line before replacing one, and commit it with the change that caused it. Never commit a received file.
3. A test project that calls `Approvals.Verify` sets `DeterministicSourcePaths` to `false`.
4. Every aggregate has a memento round-trip test with a value in every member, and one with the nullable members `null`.
5. Call `AggregateAssert.InvariantsHold` after each behaviour under test.
6. Every state machine has an `IsWellFormed` test that names its initial and final states.
7. Time in a test comes from a `TestClock` or a fixed value, never from the system clock.
8. Test data that looks like personal data is obviously fake (`attendee-0001@example.test`).
9. A domain test project references `YAF.Testing` and nothing from ASP.NET Core, EF Core or a container library. Only integration test projects reference `YAF.Testing.Integration`.
10. Every service has an `ErrorCatalogAssert` test over its own assemblies and YAF's, and an architecture test with `YafArchitectureRules`.
11. Every data class that `[MementoData]` generates has a `RoundTrips<TData>()` test.
12. An integration test uses a tenant of its own from `NewTenant()`, and sends its requests as a user with `client.As`.
13. Every service runs the security test pack and `RowLevelSecurityAssert` against its app. A test that proves a control carries `[Control]`.
14. A test that sends personal data or a secret asserts with `LogAssert.ContainsNo` that no log record holds it.
15. A test of background work waits with `Eventually.Async`, never with a fixed delay; a test of messages waits with `factory.Messaging.WaitForIdleAsync()`.
16. Every contracts project has a `ContractAssert` test. A changed or removed line of `contracts.approved.txt` is a new version of the contract, not an edit.
17. A consumer is tested on its own host with `factory.Messaging.DeliverAsync`, and once more with `RedeliverAsync` to show the second delivery changes nothing.
18. Every transport, an app's own too, has a test class that derives from `TransportConformance` and declares the transport's real capabilities.

## Configuration

`YAF.Testing` and `YAF.Testing.Integration` have no options and no configuration keys; the factory sets the app's connection strings, the runtime role and the authority and audience of its test issuer itself. The one setting is the MSBuild property `<DeterministicSourcePaths>false</DeterministicSourcePaths>` in a `PropertyGroup` of a test project that uses approval files, explained in [`DeterministicSourcePaths`](#deterministicsourcepaths).

## Testing it

Each helper has tests of its own in `tests/Testing.Tests`, with a passing case and a failing one. The failing cases of the result, memento and event assertions also check that the message carries no error message and no value. One approval test compares with the committed `sample.approved.txt`, so the CI run of every pull request proves that the calling file is found under a CI build. The fakes, the generated round trip, the error catalogue approval, `RecordingIntegrationEventPublisher`, `ContractAssert` and the architecture rules are tested there too. `LogAssert` is tested there with a failing case for each place a value can hide and a passing one. The container fixture, the web application factory with its telemetry and `factory.Messaging` (`FactoryMessagingTests`), `Eventually` and the log leak and startup guard suites are tested in `tests/Testing.Integration.Tests` against a small app in `tests/Fixtures/IntegrationTestApp`; those tests carry the trait `Category=Docker`. `YafRabbitMqFixture` is tested in `tests/Testing.Integration.Tests/YafRabbitMqFixtureTests.cs`, and a derived factory's `MessagingConfiguration()` in `FactoryMessagingTests`. The conformance suite runs over the in-memory transport in `tests/Conformance.InMemory.Tests` and over RabbitMQ in `tests/Conformance.RabbitMq.Tests`. The domain package uses the helpers in `tests/Domain.Tests`, whose round-trip test covers a memento member of every allowed type:

[!code-csharp[](../../tests/Domain.Tests/Mementos/OrderMementoTests.cs#round-trip-test)]
