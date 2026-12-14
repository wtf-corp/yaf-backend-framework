# 0031 — Cleanup before M8: research

Third-party behaviour the tickets rely on, checked on 2026-12-14.

## §1 `SemaphoreSlim`: disposal drops the queued waiters (T4)

Source: `src/libraries/System.Private.CoreLib/src/System/Threading/SemaphoreSlim.cs` in dotnet/runtime, branches `release/11.0` and `release/10.0` (the same in both).

- `Dispose(bool)` disposes the wait handle if one was created, sets the disposed flag, and sets `m_asyncHead` and `m_asyncTail` to `null`. It completes none of the queued asynchronous waiters: each stays pending until its own cancellation token cancels.
- `WaitAsync` starts (in `WaitAsyncCore`) with `CheckDispose()`, so a call after the disposal throws `ObjectDisposedException` at once.
- `Release(int)` starts with `CheckDispose()`, so a release after the disposal throws `ObjectDisposedException`.
- `Release` completes `m_asyncHead`, and new waiters are appended at the tail: asynchronous waiters are woken in the order they queued.

What follows for `RabbitMqConnection` (`src/Messaging.RabbitMq/RabbitMqConnection.cs` on `main` at 028535a): `DisposeAsync` releases the gate once and then disposes it. The release wakes the first queued waiter; every waiter queued behind it is dropped by the disposal and waits until its token cancels. The wait handle is created only when `AvailableWaitHandle` is read, which the class never does, so not disposing the gate leaves nothing to free.

CA2213 ("Disposable fields should be disposed", <https://learn.microsoft.com/en-us/dotnet/fundamentals/code-analysis/quality-rules/ca2213>, read 2026-12-14) describes its cause as a type that implements `IDisposable`. `RabbitMqConnection` implements `IAsyncDisposable` only. Whether the analyzer of the repository's SDK reports the undisposed gate is left to the build of T4 (its plan row says what to do if it does).

## §2 `dotnet user-jwts create --audience` (T6)

Sources: dotnet/aspnetcore, branch `release/11.0`, `src/Tools/dotnet-user-jwts/src/`; and "Generate tokens with dotnet user-jwts" (<https://learn.microsoft.com/en-us/aspnet/core/security/authentication/jwt-authn?view=aspnetcore-11.0>, updated 2026-12-04). The repository's SDK is 11.0.100 (`global.json`); #1675 observed the behaviour below with SDK 11.0.101.

- `Commands/CreateCommand.cs` declares `--audience` with `CommandOptionType.MultipleValue`, as `--scope` and `--role`; the values are `audienceOption.Values`, and without the option the URLs of `launchSettings.json`. The documentation's table says "The audiences to create the JWT for".
- `Helpers/JwtAuthenticationSchemeSettings.cs`, `Save`, writes `ValidAudiences` as a new array of the given audiences and replaces the scheme's existing entry; it never reads the audiences already in the file. So a second `create` with another audience replaces the first, which is what #1675 saw.
- `Helpers/JwtIssuer.cs`, `Create`, adds one `aud` claim per audience: a token created with `--audience catalog --audience registrations` carries both.

What follows for the sample: the AppHost passes its whole `Authentication:Schemes:Bearer` section, `ValidAudiences` included, to both APIs (`samples/conference/src/AppHost/Program.cs` lines 62–73), and `DevelopmentIssuer` validates the audience against that list (`src/Http/Authentication/DevelopmentIssuer.cs` lines 36 and 98–99). One `create` with both audiences writes both into the list, and its one token is accepted by both APIs.

## §3 Exclusive queues on RabbitMQ (T4)

Source: "Queues", section on exclusive queues (<https://www.rabbitmq.com/docs/queues>, read 2026-12-14). The fixture runs `rabbitmq:4.4` (`src/Testing.Integration/YafRabbitMqFixture.cs`).

- An exclusive queue is deleted when its declaring connection is closed or gone.
- Using it from another connection gives the channel-level exception `RESOURCE_LOCKED` (405), "cannot obtain exclusive access to locked queue". A queue that does not exist gives `NOT_FOUND` (404) to a passive declare.

So a passive declare from a second connection tells, on the broker, whether the connection that declared the queue is still open (405) or closed (404). The channel closes on either reply, so each attempt uses a channel of its own.

## §4 xUnit v3: parallel test collections (T5)

Source: "Running Tests in Parallel" (<https://xunit.net/docs/running-tests-in-parallel>, read 2026-12-14); the project uses `xunit.v3` 4.0.3 (`Directory.Packages.props`).

- By default every test class is a collection of its own (`CollectionPerClass`), and collections run in parallel; tests within one collection run one after another.
- A collection whose definition sets `DisableParallelization = true` never runs alongside any other test.

`tests/Messaging.RabbitMq.Tests` changes neither default: no `CollectionBehavior` attribute, no `xunit.runner.json`, no parallelization property in its project file or in a `Directory.Build.props` (checked with `git grep` at 028535a). Its nine test classes therefore run in parallel, and `RabbitMqSubscriptionTests.SettlementOnABrokenChannel_IsLoggedByType` watches the process-wide `TaskScheduler.UnobservedTaskException` while they do. The precedent for a class that defines its own non-parallel collection is `tests/Application.Tests/Errors/ErrorCatalogStartupTests.cs`, which needs no CA1515 exemption.
