# Testing

`YAF.Testing` holds the helpers of tests that need no host: assertions on results, approval files, memento round trips, raised events, aggregate invariants and state machines, a clock the test moves by hand, fakes of the application ports, deterministic ids, synthetic personal data, the approval of an error catalogue and the architecture rules. A domain or application test project references `YAF.Testing` and, through it, `YAF.Application`, `YAF.Domain` and `YAF.Core`. It needs no host, no container and no database.

`YAF.Testing.Integration` holds the helpers of tests that start the app: a PostgreSQL container, a web application factory that runs the app in memory over a database of its own, a test issuer whose tokens the app validates, and the security test pack. It brings ASP.NET Core's test host, EF Core and Testcontainers, so only an integration test project references it.

The helpers depend on no test framework and no assertion library. When an assertion fails they throw <xref:YAF.Testing.YafAssertionException>, which any test framework reports as a failed test. Its message names what was expected and what was found by error codes, type names, ids and member paths, never by error messages or values, which may contain personal data. The approval helper is the one that shows text: it lists the lines that differ, which is why an approved file holds codes and names, never personal data.

The fakes of the other ports (publishers, key and field protection) come with the milestone of the port they fake.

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
- <xref:YAF.Testing.TestIds> gives version 7 UUIDs that are the same on every run: `NextGuid()`, or `Next<TId>()` for a typed id. Two instances with the same seed give the same sequence.
- <xref:YAF.Testing.SyntheticData> gives personal data that is obviously fake: `Email(1)` is `attendee-0001@example.test` and `Name(2, "Speaker")` is `Speaker 0002`.

None of the fakes is thread-safe.

## The error catalogue

Clients match on error codes, so a changed code is a breaking change. <xref:YAF.Testing.ErrorCatalogAssert>`.MatchesApproved(assemblies)` compares the errors the given assemblies declare with the approved file `errors.approved.txt` next to the calling test. Each error is one line `<code> | <Kind> | <template>`, ordered by code, and the comparison is the one of [approval files](#approval-files), received file included.

- Pass every assembly whose errors a client of the service can receive: the service's own and YAF's, whose codes start with `core.`.
- An assembly's errors are read from the error registry that its `[YafService]` attribute names; the generator emits both in a project that sets `YafServiceCode`. An assembly without the attribute adds nothing.
- Two errors with one code fail before any file is compared, naming the code and the type and field of each declaration.
- The optional `name` replaces `errors` in the file name.
- The test project sets `DeterministicSourcePaths` to `false`, as for every approval test.

## Architecture rules

<xref:YAF.Testing.YafArchitectureRules>`.For(assemblies)` returns a <xref:YAF.Testing.YafArchitectureRuleSet> over an app's assemblies: its layers and its test assemblies. `Check()` fails listing every violation, one per line; `Violations()` returns the same lines without failing. `SharedTables()` lists the classes marked `[SharedAcrossTenants]`, whose tables have no tenant, one line per class as `{full name}: {reason}`, ordered by name; it fails nothing, and an app approves the list so that a new shared table is reviewed (see [Tables without a tenant](tenancy.md#tables-without-a-tenant)). `For` with no assembly throws, so a check cannot pass without checking anything. The rules are built on ArchUnitNET.

- A layer is the last part of an assembly's name: `.Domain`, `.Application`, `.Infrastructure` or `.Api`, from the inside out. A layer references only inner layers, and nothing references an Api assembly.
- A domain assembly references only `YAF.Core`, `YAF.Domain` and `System.*`.
- Only test assemblies, whose names end in `Tests`, reference a `YAF.Testing` package.
- Aggregate roots have no public constructor and no public setter.
- Domain events are records named with a past-tense verb that carry no aggregate type.
- Handlers, validators, repositories and middleware are `internal sealed`. Middleware in one of YAF's own packages may be public, so that an app can name it when it orders its pipeline; an app assembly such as `YAF.Contoso` is checked like any other.
- Every request type carries exactly one authorization marker: `[RequiresPermission]`, `[UserScoped]`, `[SystemOnly]` or `[AllowAnonymousRequest]` (see [Markers](authorization.md#markers)).

Only the references that the compiled assembly records count: those whose types it uses. A class is recognised by the YAF contract it implements, a repository by a name ending in `Repository`; abstract classes are not checked.

## Log assertions

<xref:YAF.Testing.LogAssert>`.ContainsNo(logs, value)` fails when a record collected by a `FakeLogCollector` (`Microsoft.Extensions.Logging.Testing`) contains the value, compared ordinally. It searches each record's formatted message, its state properties, its scopes and the messages of its exception and the inner exceptions. The failure names each offending record by its category, its event id and where the value was found, never the value itself. It reads the records and clears nothing.

Use it with a value the test sent, such as `SyntheticData.Email(1)` or a generated secret: logs carry names, ids and error codes, never values. A unit test passes a `FakeLogger<T>` over its own collector to the class under test; an integration test passes the factory's `Logs`.

## Integration tests

<xref:YAF.Testing.Integration.YafPostgreSqlFixture> starts one PostgreSQL container, image `postgres:19`, for the tests that share it, usually an xUnit collection. `CreateDatabaseAsync(name)` creates a database of the caller's own and returns its connection string; `CreateDatabaseWithRolesAsync(name)` creates one with a migrator, a runtime and a maintenance login, as in production. The superuser's password is generated for each fixture. Docker must be running.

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
- A derived factory that overrides `ConfigureWebHost` calls the base method.

### The app's telemetry

The factory collects what the app writes, from its start until it stops. Reading any of the three starts the app.

- `Logs` is a `FakeLogCollector` with every record of every category from `Debug` up, whatever the app's own log levels. Assert on it with `LogAssert.ContainsNo`.
- `Spans` lists the finished spans of the `YAF.*` activity sources that ended in one of the app's requests or in `SeedAsync`, in the order they ended; a copy, taken at each read. Activity sources are shared by the whole process, so a span the app starts outside a request or `SeedAsync` is not listed, and neither is a span of another source, such as ASP.NET Core's or Npgsql's. Two factories in one process do not share spans.
- `Metrics`, a <xref:YAF.Testing.Integration.Telemetry.MetricsCollector>, holds the measurements of the `YAF.*` meters that the app created through its `IMeterFactory`. `GetMeasurements<T>(instrumentName)` returns a copy of those recorded so far, with their tags: `Metrics.GetMeasurements<double>("yaf.request.duration")`. A meter created with `new Meter(…)` belongs to no host and is not collected; observable instruments are not polled.

### Waiting for background work

<xref:YAF.Testing.Integration.Eventually>`.Async(assert, timeout, ct)` runs an assertion about work that completes in the background, such as a relayed message or a projection, until it passes. The assertion runs at least once and then every 50 milliseconds; once the timeout has passed, the failure of the last attempt is thrown as it was. A zero timeout runs it once, and a negative one throws. The wait is real time, not the factory's `Clock`: moving the test clock does not shorten it. Cancelling `ct` stops the polling with an `OperationCanceledException`.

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
| <xref:YAF.Testing.Integration.Security.InputGuard%602> | A command with a control character or an unpaired surrogate is refused with `core.input.invalid_characters`, and `<`, `>` and `&` come back unchanged | [The pipeline](application-pipeline.md#the-pipeline) |
| <xref:YAF.Testing.Integration.Security.LogLeaks%602> | Personal data and a secret sent to the app appear in no log record, span or metric tag, and no bearer token in a log record | [Log leaks](#log-leaks) |
| <xref:YAF.Testing.Integration.Security.StartupGuards%602> | In Production the app refuses to start with an unsafe option on and not acknowledged, or without a privilege source, and names it | [Startup guards](#startup-guards) |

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

Other failures of an unconfigured Production host, such as a missing connection string, do not count.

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
15. A test of background work waits with `Eventually.Async`, never with a fixed delay.

## Configuration

`YAF.Testing` and `YAF.Testing.Integration` have no options and no configuration keys; the factory sets the app's connection strings, the runtime role and the authority and audience of its test issuer itself. The one setting is the MSBuild property `<DeterministicSourcePaths>false</DeterministicSourcePaths>` in a `PropertyGroup` of a test project that uses approval files, explained in [`DeterministicSourcePaths`](#deterministicsourcepaths).

## Testing it

Each helper has tests of its own in `tests/Testing.Tests`, with a passing case and a failing one. The failing cases of the result, memento and event assertions also check that the message carries no error message and no value. One approval test compares with the committed `sample.approved.txt`, so the CI run of every pull request proves that the calling file is found under a CI build. The fakes, the generated round trip, the error catalogue approval and the architecture rules are tested there too. `LogAssert` is tested there with a failing case for each place a value can hide and a passing one. The container fixture, the web application factory with its telemetry, `Eventually` and the log leak and startup guard suites are tested in `tests/Testing.Integration.Tests` against a small app in `tests/Fixtures/IntegrationTestApp`; those tests carry the trait `Category=Docker`. The domain package uses the helpers in `tests/Domain.Tests`, whose round-trip test covers a memento member of every allowed type:

[!code-csharp[](../../tests/Domain.Tests/Mementos/OrderMementoTests.cs#round-trip-test)]
