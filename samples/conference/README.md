# Conference — the YAF reference sample

A conference organiser publishes sessions, and people register for them. The sample is built only on YAF packages and shows each pattern once, with a test. The documentation includes its code, so it shows the recommended way and takes no shortcuts. All data is synthetic.

The sample has two bounded contexts. **Catalog** has one aggregate, `Session`, which can be created, read, published and cancelled over minimal APIs. Every request needs a validated bearer token except the public programme, and the store keeps each tenant's sessions apart. A session holds its speakers and its seats. Catalog reserves a seat, or refuses one, when Registrations asks, and releases it when Registrations asks again. Publishing a scheduled session schedules its reminder for a day before it starts, moved out of the quiet hours; until the sample has a channel, the reminder is a log line ([ADR-0001](docs/adr/0001-session-reminders-write-a-log-line.md)). A cron job closes the sessions that have ended, every 15 minutes by default.

**Registrations** keeps its attendees, a summary of each session Catalog publishes, which it learns from the integration event `SessionPublishedV1`, and the registrations of attendees for sessions. A submitted registration is `Pending`. Its process manager, `registrations.registration-process`, asks Catalog for a seat and waits 10 minutes: a reserved seat confirms the registration, a refusal rejects it with Catalog's error code, and no answer cancels it and asks Catalog to release the seat. When Catalog cancels a session, Registrations cancels the session's pending and confirmed registrations, one job each. Cancelling a registration does not free its seat; only the release does.

`Registration` moves through a state machine, `Registration.Lifecycle` ([its diagram](docs/registrations/lifecycle.md)). `Session` still keeps a plain status property: the specification names a state machine for both ([`16` §3](../../docs/spec/spec/16-reference-sample.md)), and moving `Session` to one is open. The contracts between the two services carry their ids as plain `Guid`s. The Aspire AppHost runs both services together on RabbitMQ. The words the code uses are defined in the ubiquitous language of [Catalog](docs/catalog/ubiquitous-language.md) and of [Registrations](docs/registrations/ubiquitous-language.md).

## Layout

```
samples/conference/
├── Conference.slnx
├── docs/                  # each context's ubiquitous language, the registration's lifecycle, the sample's ADRs
├── src/AppHost/           # Aspire: PostgreSQL, RabbitMQ, both services
├── src/Contracts/         # the integration events of each context
├── src/Services/Catalog/
│   ├── Domain/            # Session, its rules, errors, events and memento
│   ├── Application/       # the session's commands and queries with their validators and handlers; domain event handlers, consumers, jobs, the cron job and the capability catalogue
│   ├── Infrastructure/    # EF Core on PostgreSQL: data class, repository, read model, migrations; the Development privilege source
│   ├── Migrator/          # migrates the database and grants the runtime role; the API never migrates
│   └── Api/               # minimal API endpoints and the host
├── src/Services/Registrations/   # the same layers: attendees, session summaries, registrations and their process
├── tests/Catalog/
│   ├── Domain.Tests/          # YAF.Testing only
│   ├── Application.Tests/     # YAF.Testing only; error, pipeline and contract approval files
│   └── Api.IntegrationTests/  # YAF.Testing.Integration; PostgreSQL in a container
├── tests/Registrations/       # the same three projects
├── tests/Messaging.IntegrationTests/  # both services in one test, on the in-memory transport or RabbitMQ
└── tests/EndToEnd/            # the AppHost, over HTTP
```

References point inwards: `Api` and `Migrator` → `Infrastructure` → `Application` → `Domain`. The sample references YAF by project references and builds in the main solution, `YAF.slnx`, too.

## Run it

From the repository root:

```bash
dotnet build samples/conference/Conference.slnx
dotnet test --solution samples/conference/Conference.slnx                                       # needs Docker
dotnet test --solution samples/conference/Conference.slnx --filter-not-trait "Category=Docker"  # without Docker
```

The tests in category `Docker` start PostgreSQL in a container and run the API in memory against it: `SessionEndpointsTests` creates a session over HTTP and reads it back. The registration flow runs across both services in `RegistrationFlowAcrossServicesTests` (confirmed, and rejected when the session is full) and `RegistrationTimeoutAcrossServicesTests` (no answer in 10 minutes: cancelled, and the seat freed), and under the AppHost, over RabbitMQ, in `RegistrationFlowEndToEndTests`. The timeout is proved across services only: a test cannot move the AppHost's clock.

To check that the model and the migrations agree after a change to the model:

```bash
dotnet tool restore
dotnet ef migrations has-pending-model-changes --project samples/conference/src/Services/Catalog/Infrastructure
```

To run the catalog API on its own, in Development only:

```bash
cd samples/conference/src/Services/Catalog/Api
dotnet user-jwts create --audience catalog                 # prints a token; the signing key goes to user secrets
dotnet user-secrets set "ConnectionStrings:catalog" "<connection string>"
dotnet user-secrets set "DevelopmentPrivileges:<user id>:<tenant id>:0" "sessions.view"
dotnet run -e ASPNETCORE_ENVIRONMENT=Development
```

`dotnet user-jwts` adds a `UserSecretsId` to the project file and writes `appsettings.Development.json`; do not commit either. The API needs no `Auth:Jwt` section: in Development the key of `dotnet user-jwts` is enough, and the API then accepts only that tool's tokens. In any other environment that key stops the host at startup. The API reads its database from `ConnectionStrings:catalog` and never migrates it; the Migrator does. The grants under `DevelopmentPrivileges` are written as `feature.permission`, for example `sessions.view`, `sessions.manage` or `sessions.publish`.

**The API starts only in Development until an app supplies an `IPrivilegeSource`.** `UseYafHttp` refuses to start a host that has no privilege source, and the sample registers its stand-in, `DevelopmentPrivilegeSource`, which reads grants from configuration, only under `IsDevelopment()`. A real deployment registers its own `IPrivilegeSource`. The integration tests run in Development. [Authorization](../../docs/articles/authorization.md) explains the extension point.

## Run it under Aspire

`src/AppHost` starts the whole sample with Docker: PostgreSQL with a database per service, RabbitMQ, each service's migrator, and each API after its migrator has completed, on the RabbitMQ transport (`Messaging:Transport=RabbitMq`). The first build downloads the Aspire CLI with `dnx`, unless an `aspire` command is on `PATH`. Until the development issuer comes, the AppHost passes the `dotnet user-jwts` key and the grants under `DevelopmentPrivileges` from its own user secrets to both APIs, which run in Development. From the repository root:

```bash
dotnet user-jwts create --project samples/conference/src/AppHost --audience catalog --audience registrations --name organiser   # prints a token
dotnet user-secrets set --project samples/conference/src/AppHost "DevelopmentPrivileges:<user id>:<tenant id>:0" "sessions.manage"
dotnet user-secrets set --project samples/conference/src/AppHost "DevelopmentPrivileges:<user id>:<tenant id>:1" "sessions.publish"
dotnet user-secrets set --project samples/conference/src/AppHost "DevelopmentPrivileges:<user id>:<tenant id>:2" "sessions.view"
dotnet run --project samples/conference/src/AppHost                                                    # prints the dashboard's URL
```

The `<user id>` is the id YAF derives from the issuer `dotnet-user-jwts` and the subject `organiser` ([Authentication](../../docs/articles/authentication.md), "The user id"); the `<tenant id>` is any UUID you choose. Git ignores the `appsettings.Development.json` that `dotnet user-jwts` writes into `src/AppHost`, and the `aspire.config.json` there. The dashboard shows `pg`, `rabbit`, both migrators finished with exit code 0 and both APIs healthy, with the URL of each API. The token carries both audiences, so both APIs accept it. Then, with the token in `TOKEN`, the tenant in `TENANT`, Catalog's URL in `CATALOG` and Registrations' in `REGISTRATIONS`:

```bash
curl -X POST "$CATALOG/api/v1/sessions" -H "Authorization: Bearer $TOKEN" -H "X-Tenant-Id: $TENANT" \
  -H "Content-Type: application/json" -d '{"title":"Domain modelling","capacity":30,"format":"talk","price":0,"currency":"EUR"}'   # returns its id
curl -X POST "$CATALOG/api/v1/sessions/<id>/publish" -H "Authorization: Bearer $TOKEN" -H "X-Tenant-Id: $TENANT"            # 204
```

Registrations keeps a summary of the published session once it has consumed `SessionPublishedV1`. Read it with the permission `sessions.view` (`404` until the event has arrived):

```bash
curl "$REGISTRATIONS/api/v1/session-summaries/<id>" -H "Authorization: Bearer $TOKEN" -H "X-Tenant-Id: $TENANT"   # its id, title, start and capacity
```

To try the registration flow, also grant `attendees.manage`, `registrations.submit` and `registrations.view`. Register an attendee with `POST /api/v1/attendees`, then submit a registration with `POST /api/v1/registrations` and a body of the attendee's and the session's ids, `{"attendeeId":"<id>","sessionId":"<id>"}`. Read it with `GET /api/v1/registrations/<id>`: `Pending` until Catalog's answer has arrived, then `Confirmed`, or `Rejected` with the reason `catalog.session.seat_limit_exceeded` when the session is full. `RegistrationFlowEndToEndTests` takes these steps.

Each migrator connects as the server's administrator, migrates its database and grants the role `<service>_runtime`; each API connects as that role, which is no superuser and has no `BYPASSRLS`, so row-level security binds it. The AppHost creates both roles when the container initialises its data, with passwords that, like the administrator's, are Aspire's generated parameters: no secret is in a committed file.

## Concept map

Every row names the file that shows the concept and the test that proves it. Paths are relative to `samples/conference/`.

| Concept | File | Test |
|---|---|---|
| Aggregate with a factory returning `Result`, and invariants | `src/Services/Catalog/Domain/Sessions/Session.cs` | `tests/Catalog/Domain.Tests/Sessions/SessionTests.cs` |
| Typed id assigned by the domain | `src/Services/Catalog/Domain/Sessions/SessionId.cs` | `tests/Catalog/Domain.Tests/Sessions/SessionTests.cs` |
| Business rules checked as invariants | `src/Services/Catalog/Domain/Sessions/Rules/TitleRequired.cs` | `tests/Catalog/Domain.Tests/Sessions/SessionTests.cs` |
| Memento with typed members (enum, smart enumeration, value objects) | `src/Services/Catalog/Domain/Sessions/Session.Memento.cs` | `tests/Catalog/Domain.Tests/Sessions/SessionTests.cs` |
| Shipped value objects: `Money` (ticket price), `Period` (schedule) | `src/Services/Catalog/Domain/Sessions/Session.State.cs` | `tests/Catalog/Domain.Tests/Sessions/SessionTests.cs` |
| Smart enumeration | `src/Services/Catalog/Domain/Sessions/SessionFormat.cs` | `tests/Catalog/Domain.Tests/Sessions/SessionTests.cs` |
| Error catalogue with generated codes, approved file | `src/Services/Catalog/Domain/Sessions/Session.Errors.cs` | `tests/Catalog/Application.Tests/ErrorCatalogueApprovalTests.cs` |
| Command with a validator and a handler | `src/Services/Catalog/Application/Sessions/CreateSession/CreateSessionHandler.cs` | `tests/Catalog/Application.Tests/Sessions/CreateSession/CreateSessionHandlerTests.cs` |
| Validator with its own error catalogue | `src/Services/Catalog/Application/Sessions/CreateSession/CreateSessionValidator.cs` | `tests/Catalog/Application.Tests/Sessions/CreateSession/CreateSessionValidatorTests.cs` |
| Query with a read model | `src/Services/Catalog/Application/Sessions/GetSession/GetSessionHandler.cs` | `tests/Catalog/Application.Tests/GetSession/GetSessionHandlerTests.cs` |
| Generated handler registry and pipeline, approved file | `src/Services/Catalog/Application/ApplicationModule.cs` | `tests/Catalog/Application.Tests/PipelineApprovalTests.cs` |
| Domain event handler in the transaction, reading what the command changed, publishing `SessionPublishedV1` through the outbox | `src/Services/Catalog/Application/Sessions/EventHandlers/PublishSessionPublished.cs` | `tests/Catalog/Application.Tests/Sessions/EventHandlers/PublishSessionPublishedTests.cs`, `tests/Catalog/Api.IntegrationTests/Sessions/SessionPublishedTests.cs` |
| Idempotent consumer through the inbox; projection of another context's data | `src/Services/Registrations/Application/Sessions/IntegrationEvents/KeepSessionSummary.cs` | `tests/Registrations/Api.IntegrationTests/Sessions/SessionSummaryTests.cs` |
| Transport switch: in-memory or RabbitMQ by `Messaging:Transport` alone; in-memory in Development | `src/Services/Catalog/Infrastructure/InfrastructureModule.cs`, `src/Services/Registrations/Infrastructure/Messaging/MessagingModule.cs` | `tests/Catalog/Api.IntegrationTests/Configuration/TransportSwitchTests.cs`, `tests/Registrations/Api.IntegrationTests/Persistence/InfrastructureModuleTests.cs` |
| `[SystemOnly]` command sent from a consumer | `src/Services/Registrations/Application/Sessions/RefreshSessionSummary/RefreshSessionSummaryCommand.cs` | `tests/Registrations/Application.Tests/Sessions/KeepSessionSummaryTests.cs` |
| Generated data class from the memento interface | `src/Services/Catalog/Infrastructure/Persistence/DataModel/SessionData.cs` | `tests/Catalog/Api.IntegrationTests/Persistence/SessionDataTests.cs` |
| Repository and unit of work on PostgreSQL | `src/Services/Catalog/Infrastructure/Persistence/Repositories/SessionRepository.cs` | `tests/Catalog/Api.IntegrationTests/Persistence/SessionRepositoryTests.cs` |
| Read model with projections that track nothing | `src/Services/Catalog/Infrastructure/Persistence/ReadModels/SessionReadModel.cs` | `tests/Catalog/Api.IntegrationTests/Sessions/SessionEndpointsTests.cs` |
| Model built by the design-time factory; migrations | `src/Services/Catalog/Infrastructure/Persistence/CatalogDbContextFactory.cs` | `tests/Catalog/Api.IntegrationTests/Persistence/CatalogModelTests.cs` |
| Minimal API endpoints, results as responses or problem documents | `src/Services/Catalog/Api/Sessions/CreateSessionEndpoint.cs` | `tests/Catalog/Api.IntegrationTests/Sessions/SessionEndpointsTests.cs` |
| Capability catalogue with a privileged permission (`sessions.publish`) | `src/Services/Catalog/Application/Authorization/Capabilities.cs` | `tests/Catalog/Application.Tests/Authorization/CapabilitiesTests.cs` |
| Authorization markers: `[RequiresPermission]` on each request | `src/Services/Catalog/Application/Sessions/CreateSession/CreateSessionCommand.cs` | `tests/Catalog/Application.Tests/Authorization/RequestMarkerTests.cs` |
| Privileged permission, its use recorded | `src/Services/Catalog/Application/Sessions/PublishSession/PublishSessionCommand.cs` | `tests/Catalog/Api.IntegrationTests/TenantIsolationTests.cs` |
| Anonymous request (`[AllowAnonymousRequest]`): the public programme | `src/Services/Catalog/Application/Sessions/GetPublicProgramme/GetPublicProgrammeQuery.cs` | `tests/Catalog/Api.IntegrationTests/Sessions/PublicProgrammeTests.cs` |
| Bearer authentication; endpoints mapped with `MapYaf*`, their edge check derived from the request's marker | `src/Services/Catalog/Api/Program.cs`, `src/Services/Catalog/Api/Sessions/GetSessionEndpoint.cs` | `tests/Catalog/Api.IntegrationTests/Security/CatalogTokenAttacks.cs` |
| Authorization inventory of every endpoint, approved file | `tests/Catalog/Api.IntegrationTests/Security/authorization.approved.txt` | `tests/Catalog/Api.IntegrationTests/Security/CatalogAuthorizationInventory.cs` |
| Development-only privilege source (`DevelopmentPrivilegeSource`, registered under `IsDevelopment()`) | `src/Services/Catalog/Infrastructure/Authorization/DevelopmentPrivilegeSource.cs` | `tests/Catalog/Api.IntegrationTests/Authorization/DevelopmentPrivilegeSourceTests.cs` |
| Revoked privileges take effect: the privileged one at once, an ordinary one once its cache entry expires | `src/Services/Catalog/Application/Authorization/Capabilities.cs` | `tests/Catalog/Api.IntegrationTests/Security/CatalogPrivilegeRevocation.cs` |
| Input guard: control characters refused, markup returned unchanged | `src/Services/Catalog/Application/Sessions/CreateSession/CreateSessionCommand.cs` | `tests/Catalog/Api.IntegrationTests/Security/CatalogInputGuard.cs` |
| Cross-tenant elevation (operator report), `[RequiresPermission("yaf", "cross-tenant")]` | `src/Services/Catalog/Application/Sessions/CountSessionsAcrossTenants/CountSessionsAcrossTenantsHandler.cs` | `tests/Catalog/Api.IntegrationTests/Elevation/ElevationTests.cs` |
| Tenant isolation incl. row-level security on `sessions` | `src/Services/Catalog/Infrastructure/Persistence/Migrations/20261203215331_SessionsRowLevelSecurity.cs` | `tests/Catalog/Api.IntegrationTests/TenantIsolationTests.cs`, `tests/Catalog/Api.IntegrationTests/Security/CatalogCrossTenantRequests.cs` |
| Security events on denial, elevation, privileged use | `src/Services/Catalog/Application/Sessions/CountSessionsAcrossTenants/CountSessionsAcrossTenantsHandler.cs` | `tests/Catalog/Api.IntegrationTests/TenantIsolationTests.cs` |
| Migrator: migrates, grants the runtime role, checks isolation | `src/Services/Catalog/Migrator/Program.cs` | `tests/Catalog/Application.Tests/MigratorProjectTests.cs` |
| Child entity with an id the aggregate assigns: a `Seat` of its session | `src/Services/Catalog/Domain/Sessions/Seat.cs` | `tests/Catalog/Domain.Tests/Sessions/SessionSeatTests.cs`, `tests/Catalog/Domain.Tests/Sessions/SeatTests.cs` |
| Aggregate version raised when only a child changes: the handler stores the session with `UpdateAsync`, which marks its row for a new version, and YAF writes the version when the unit of work saves; concurrent seat reservations never exceed the capacity | `src/Services/Catalog/Application/Sessions/ReserveSeat/ReserveSeatHandler.cs`, `src/Services/Catalog/Domain/Sessions/Rules/SeatLimitNotExceeded.cs` | `tests/Catalog/Api.IntegrationTests/Persistence/SeatReloadTests.cs`, `tests/Catalog/Api.IntegrationTests/SeatLimitConcurrencyTests.cs` |
| State machine with Mermaid export (`Registration.Lifecycle`; `Session` keeps a status property) | `src/Services/Registrations/Domain/Registrations/Registration.cs` | `tests/Registrations/Domain.Tests/Registrations/RegistrationTests.cs` |
| Integration events V1 and V2 side by side (`SessionCancelledV1`, `SessionCancelledV2`), contract approval | `src/Services/Catalog/Application/Sessions/EventHandlers/PublishSessionCancelled.cs` | `tests/Catalog/Api.IntegrationTests/Sessions/SessionCancelledTests.cs`, `tests/Catalog/Application.Tests/ContractApprovalTests.cs` |
| Consumer and job running as the system actor with the user as initiator; `[SystemOnly]` command sent from a consumer | `src/Services/Catalog/Application/Sessions/IntegrationEvents/ReserveSeatOnRequest.cs`, `src/Services/Catalog/Application/Sessions/ReserveSeat/ReserveSeatCommand.cs` | `tests/Catalog/Api.IntegrationTests/Sessions/SeatReservationTests.cs`, `tests/Catalog/Api.IntegrationTests/Jobs/SessionReminderTests.cs`, `tests/Registrations/Api.IntegrationTests/Security/RegistrationsAsyncIdentity.cs` |
| Process manager with timeout and compensation (`registrations.registration-process`) | `src/Services/Registrations/Application/Registrations/RegistrationProcess.cs` | `tests/Registrations/Api.IntegrationTests/Registrations/RegistrationProcessTests.cs`, `tests/Messaging.IntegrationTests/RegistrationTimeoutAcrossServicesTests.cs` |
| The registration flow across both services and under the AppHost | `src/Services/Registrations/Application/Registrations/RegistrationProcess.cs`, `src/Services/Catalog/Application/Sessions/ReserveSeat/ReserveSeatHandler.cs` | `tests/Messaging.IntegrationTests/RegistrationFlowAcrossServicesTests.cs`, `tests/EndToEnd/RegistrationFlowEndToEndTests.cs` |
| Job with delay and quiet hours (`catalog.send-session-reminder`) | `src/Services/Catalog/Application/Sessions/PublishSession/PublishSessionHandler.cs`, `src/Services/Catalog/Application/Sessions/SendSessionReminder/SendSessionReminderHandler.cs` | `tests/Catalog/Api.IntegrationTests/Jobs/SessionReminderTests.cs` |
| Job with a typed id in its payload | `src/Services/Catalog/Application/Sessions/SendSessionReminder/SessionReminder.cs` | `tests/Catalog/Api.IntegrationTests/Jobs/SessionReminderTests.cs` |
| Job fan-out (`registrations.cancel-registrations-for-session`) | `src/Services/Registrations/Application/Registrations/CancelForSession/CancelRegistrationsForSessionHandler.cs` | `tests/Registrations/Api.IntegrationTests/Registrations/SessionCancellationTests.cs`, `tests/Registrations/Application.Tests/Registrations/CancelForSession/CancelForSessionTests.cs` |
| Cron job with tenant fan-out (`catalog.close-finished-sessions`) | `src/Services/Catalog/Application/Sessions/CloseFinishedSessions/CloseFinishedSessions.cs` | `tests/Catalog/Api.IntegrationTests/Jobs/CloseFinishedSessionsTests.cs`, `tests/Catalog/Application.Tests/Sessions/CloseFinishedSessions/CloseFinishedSessionsTests.cs` |
| Business event `registration.confirmed`, recorded with the confirmation | `src/Services/Registrations/Application/Registrations/Settle/ConfirmRegistrationHandler.cs` | `tests/Registrations/Api.IntegrationTests/Registrations/SettleRegistrationTests.cs` |

## Read more

The articles explain these patterns with the sample's code:

- [Domain](../../docs/articles/domain.md)
- [Results and errors](../../docs/articles/results-and-errors.md)
- [Application pipeline](../../docs/articles/application-pipeline.md)
- [Persistence](../../docs/articles/persistence.md)
- [Messaging](../../docs/articles/messaging.md)
- [Jobs](../../docs/articles/jobs.md)
- [Cron jobs](../../docs/articles/cron-jobs.md)
- [Process managers](../../docs/articles/process-managers.md)
- [Minimal APIs](../../docs/articles/http-minimal-apis.md)
- [Authentication](../../docs/articles/authentication.md)
- [Authorization](../../docs/articles/authorization.md)
- [Tenancy](../../docs/articles/tenancy.md)
- [Testing](../../docs/articles/testing.md)

## Rules for changing the sample

The instructions for this tree are the `samples/AGENTS.md` section of [`docs/spec/agents/AGENTS.nested.md`](../../docs/spec/agents/AGENTS.nested.md). In short: public YAF APIs only; every pattern in the concept map has a file and a test; a new domain term goes into the ubiquitous language; moving a file can break a documentation include.
