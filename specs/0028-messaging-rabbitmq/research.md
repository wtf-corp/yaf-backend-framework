# 0028 — RabbitMQ, the outbox wake-up and Aspire-hosted brokers: research

What plan 0028 relies on outside this repository, with the source and the version checked on 2026-12-12. Each implementer checks again what the ticket uses and records any difference as a comment on the ticket (hard rule 10).

## 1. Package versions and licences (nuget.org, 2026-12-12)

| Package | Version | Released | Licence | Targets | Notes |
|---|---|---|---|---|---|
| `RabbitMQ.Client` | 7.3.0 | 2026-11-23 | Apache-2.0 OR MPL-2.0 | `netstandard2.0`, `net8.0` | On `net8.0` it depends on `System.Diagnostics.DiagnosticSource` (≥ 9.0.4), `System.IO.Pipelines` (≥ 8.0.0) and `System.Threading.RateLimiting` (≥ 8.0.0), all MIT. 7.2.2 was the version before |
| `Aspire.Hosting` | 17.0.1 | 2026-12-03 | MIT | `net10.0` | Brings Grpc.AspNetCore, KubernetesClient, MessagePack, ModelContextProtocol, Newtonsoft.Json, StreamJsonRpc, YamlDotNet, Semver, Polly, OpenTelemetry exporters, `Hex1b` (MIT, checked on its page) and others. The csproj at tag `v17.0.1` lists them |
| `Aspire.Hosting.RabbitMQ` | 17.0.1 | 2026-12-03 | MIT | `net10.0` | Depends on `Aspire.Hosting` 17.0.1, `RabbitMQ.Client` (≥ 7.2.2), `AspNetCore.HealthChecks.Rabbitmq` (≥ 9.0.0) |
| `Aspire.Hosting.Testing` | 17.0.1 | 2026-12-03 | MIT | `net10.0`, `net11.0` | Depends on `Aspire.Hosting` and `Aspire.Hosting.AppHost` 17.0.1 and on 28 more packages for `net11.0` |
| `Aspire.Hosting.AppHost` | 17.0.1 | 2026-12-03 | MIT | `net10.0`, `net11.0` | Its build props make the referencing project an AppHost (§3) |
| `aspire.cli` (a .NET tool, fetched at build, §3) | 17.0.1 | — | MIT (Aspire's repository) | — | Not a package reference: the AppHost targets run it through `dnx` when no `aspire` command is on `PATH` |

Aspire went from 13.6.5 (2026-11-10) to 17.0.0 (2026-11-18), the major jump ADR-0019 decision 8 mentions. Every Aspire package of this plan is pinned at 17.0.1 and moves together (ADR-0019, "Guidance for agents").

`Directory.Packages.props` sets `CentralPackageTransitivePinningEnabled`; the pins of `Microsoft.Extensions.*` at 11.0.x satisfy what the Aspire packages ask for on `net11.0` (≥ 11.0.0). `Aspire.Hosting.RabbitMQ` asks for `RabbitMQ.Client` ≥ 7.2.2, so the 7.3.0 pin serves both.

## 2. RabbitMQ.Client 7.3.0 (source at tag `v7.3.0`, `projects/RabbitMQ.Client/`)

- `ConnectionFactory`: `Uri` (assigning an `amqps` URI enables TLS, `Ssl.ServerName` from the host), `Ssl` (`SslOption`), `AutomaticRecoveryEnabled` (default true), `TopologyRecoveryEnabled` (default true), `MaxInboundMessageBodySize` (default 64 MiB), `CreateConnectionAsync(string? clientProvidedName, CancellationToken)`.
- `IConnection.CreateChannelAsync(CreateChannelOptions?)`; `CreateChannelOptions(bool publisherConfirmationsEnabled, bool publisherConfirmationTrackingEnabled, RateLimiter? outstandingPublisherConfirmationsRateLimiter = null, ushort? consumerDispatchConcurrency = …)`.
- `IChannel.BasicPublishAsync<TProperties>(string exchange, string routingKey, bool mandatory, TProperties basicProperties, ReadOnlyMemory<byte> body, CancellationToken)`. With confirmations and tracking on, the returned task completes when the broker confirms; it "Throws `PublishException` if a nack or basic.return is returned for the message" (`PublishException.IsReturn`). A routing key must be shorter than 255 bytes.
- `BasicAckAsync(ulong deliveryTag, bool multiple, …)`, `BasicNackAsync(ulong deliveryTag, bool multiple, bool requeue, …)`, `BasicQosAsync(uint prefetchSize, ushort prefetchCount, bool global, …)`, `BasicConsumeAsync(…)`, `BasicCancelAsync(…)`, `BasicGetAsync(queue, autoAck, …)`.
- `ExchangeDeclareAsync`, `ExchangeDeclarePassiveAsync`, `QueueDeclareAsync(queue, durable, exclusive, autoDelete, arguments, …)`, `QueueDeclarePassiveAsync`, `QueueBindAsync`, `MessageCountAsync`, `ConsumerCountAsync`.
- `AsyncEventingBasicConsumer(IChannel)` with the events `ReceivedAsync`, `RegisteredAsync`, `UnregisteredAsync`, `ShutdownAsync`.

Used by T13–T19.

## 3. Aspire 17.0.1 (source at tag `v17.0.1` of `microsoft/aspire`, formerly `dotnet/aspire`)

- **A builder without an AppHost project.** `DistributedApplicationTestingBuilder.Create(params string[] args)` (also `Create(string[] args, Action<DistributedApplicationOptions, HostApplicationBuilderSettings>)` and `Create(DistributedApplicationTestingBuilderOptions, string[])`) returns an `IDistributedApplicationTestingBuilder`, an `IDistributedApplicationBuilder` with `BuildAsync(CancellationToken)`. `src/Aspire.Hosting.Testing/DistributedApplicationTestingBuilder.cs`.
- **Where it finds the orchestrator.** Without an entry point, the builder walks the call stack "to find the first assembly that has the 'dcpclipath' metadata attribute", and otherwise throws "No application host assembly was found. Ensure that you have a project that references the 'Aspire.Hosting.AppHost' package and imports the 'Aspire.AppHost.Sdk' SDK." (`FindApplicationAssembly`, same file). That metadata is written only into a project with `IsAspireHost=true` (`Aspire.Hosting.AppHost.in.targets`, target `SetOrchestrationDiscoveryAttributes`). Aspire's own `tests/Aspire.Hosting.TestUtilities/Directory.Build.props` sets `IsAspireHost=true` for that reason. **Consequence:** the frame that calls `Create` must belong to an assembly built as an AppHost. A fixture shipped in a package cannot be that frame (its metadata would name the build machine's path), so the shipped fixture leaves the call to an abstract method that the test project overrides (T12).
- **The Aspire CLI bundle is required.** `Aspire.Hosting.AppHost.props` sets `IsAspireHost=true` by default for a project that references the package, and `AspireUseCliBundle=true` for a `.csproj`. A C# AppHost without the bundle fails the build with `ASPIRE013` ("requires the Aspire CLI bundle … cannot be suppressed"). `ResolveAspireCliInvocation` uses an `aspire` command on `PATH` and otherwise **`dnx`** of the .NET SDK (10 and later), which runs the `aspire.cli` tool of the matching version from the package feed (`src/Aspire.Hosting.Tasks/ResolveAspireCliInvocation.cs`). With the SDK of `global.json` (11.0.100) no global install is needed, but the first build of such a project downloads the tool.
- `Aspire.Hosting.AppHost.in.targets`, `_ValidateAspireHostProjectResources`: a project reference of an AppHost that is not an executable gives warning `ASPIRE004`, which the repository's warnings-as-errors would fail, unless the reference sets `IsAspireProjectResource="false"`.
- **RabbitMQ resource.** `RabbitMQBuilderExtensions.AddRabbitMQ(this IDistributedApplicationBuilder builder, string name, IResourceBuilder<ParameterResource>? userName = null, IResourceBuilder<ParameterResource>? password = null, int? port = null)`, `WithDataVolume`, `WithDataBindMount`, `WithManagementPlugin()`; `RabbitMQServerResource` is an `IResourceWithConnectionString` (`ConnectionStringExpression`, `UriExpression`). Image `docker.io/library/rabbitmq`, tag `4.4` (`4.4-management` with the plugin), `RabbitMQContainerImageTags.cs`. The README gives the connection string form `amqp://{Username}:{Password}@{Host}:{Port}`.
- **Running it.** `DistributedApplication.ResourceNotifications` → `ResourceNotificationService.WaitForResourceHealthyAsync(string resourceName, CancellationToken)`; `DistributedApplicationHostingTestingExtensions.GetConnectionStringAsync(this DistributedApplication app, string resourceName, CancellationToken)`.

Not verified here, for the implementers: (1) whether `Aspire.Hosting.AppHost`'s build props reach a project that gets the package only transitively (T12 references it directly in each project that calls `Create`, as Aspire's own test utilities do); (2) whether a resource model can be built and inspected without the orchestrator in a project that is not an AppHost (T11's tests; if not, the test project becomes an AppHost too); (3) how long the first `dnx` run of `aspire.cli` takes on the CI runner (T12 records it on the ticket).

## 4. RabbitMQ server 4.4 (rabbitmq.com/docs, pages showing version 4.4)

- **Quorum queues** (`/docs/quorum-queues`): the delivery limit defaults to 20 since 4.0; redelivered messages carry `x-delivery-count`; dead-lettering is `at-most-once` by default, `at-least-once` needs `dead-letter-strategy=at-least-once`, `overflow=reject-publish` and a dead-letter exchange; single active consumer and message TTL are supported; returned messages are "requeued in the exact order they were returned".
- **Consumers** (`/docs/consumers`): single active consumer is the queue argument `x-single-active-consumer` set at declaration and "cannot be enabled with a policy"; `consumer_timeout` defaults to 30 minutes and returns the messages of a delivery not acknowledged in time; "To re-queue in-flight deliveries, the application must close the channel".
- **Limits** (`/docs/limits`, 4.3 and later pages): `max_message_size` defaults to 16 MiB (lowered from 128 MiB in 4.0); larger messages are rejected.
- **Partition keys.** The key a transport receives is `<tenant id>:<key>`, at most 237 characters (`06` §3.1, amendment of 2026-12-11). Under the plan's ordering (single active consumer, Q5) the key travels as a header, which has no length limit of its own; a routing key would have to stay below 255 bytes, and 237 ASCII characters do.

Used by T13–T17 and by `18` §2 item (iii) (T1).

## 5. Npgsql 11.0.0 (source at tag `v11.0.0`, `src/Npgsql/NpgsqlConnection.cs`)

The version `Npgsql.EntityFrameworkCore.PostgreSQL` 11.0.0 brings. `NpgsqlConnection.Notification` (event, `NotificationEventHandler`), `WaitAsync(TimeSpan timeout, CancellationToken)` returning whether a notification arrived, and `WaitAsync(CancellationToken)`. `LISTEN` and `NOTIFY` are sent as commands. A `LISTEN` needs a session that stays on one server connection, which a transaction-mode pooler does not give (`05` §10). Used by T8 and T9.

## 6. This repository at 8e7d4e9

- No Aspire project, no package of Aspire and no `RabbitMQ.Client` in `Directory.Packages.props`; no `src/Messaging.RabbitMq`, `src/Aspire.Hosting` or `src/Testing.Aspire`.
- `IMessageTransport` has no topic on `OutgoingMessage`: the in-memory transport publishes to `<Messaging:App>.<Messaging:Service>.events` (`InMemoryTransport.Topic`), and the consumer binds to the first two segments of each wire name plus `.events` (`MessageConsumer.StartAsync`). The test hosts of `tests/` publish events such as `tests.room-booked` while their `Messaging:Service` is something else, so a start check that refused such a host would break them (T5 warns instead).
- `MessageConsumer` asks for an ordered subscription whenever the transport has `Ordering`.
- `InMemorySubscription.DisposeAsync` can return before the last settlement is recorded (review of #1427, quoted on the ticket): `_drained` is completed inside the lock, the dead letter and the settled count are recorded after it.
- `YafWebApplicationFactory` always sets `Messaging:Transport=InMemory` (`…Messaging.cs`, `MessagingConfiguration`, private static).
- `tests/Architecture.Tests/InternalsVisibleToTests.EveryPackageUnderSrc_IsRead` fails when a package under `src/` is not referenced by `Architecture.Tests.csproj`.
- `IOutboxSignal` is registered with `TryAddSingleton` and resolved by `EfUnitOfWork` after a commit that wrote an outbox row; the relay waits on the concrete `OutboxSignal`.
- The audit sealer takes `pg_try_advisory_xact_lock`, a transaction-scoped lock that works through a transaction-mode pooler; the migrator's session lock is on its own unpooled connection. No loop of M7 needs a session advisory lock (Q7).
