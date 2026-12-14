# Conference — the YAF reference sample

A conference organiser publishes sessions, and people register for them. The sample is built only on YAF packages and shows each pattern once, with a test. The documentation includes its code, so it shows the recommended way and takes no shortcuts. All data is synthetic.

The sample has two bounded contexts. **Catalog** has one aggregate, `Session`, which can be created, read and published over minimal APIs. Every request needs a validated bearer token except the public programme, and the store keeps each tenant's sessions apart. **Registrations** keeps its attendees and a summary of each session Catalog publishes, which it learns from the integration event `SessionPublishedV1`. The Aspire AppHost runs both services together on RabbitMQ; the other cross-context flows come in later milestones. The words the code uses are defined in [the Catalog's ubiquitous language](docs/catalog/ubiquitous-language.md).

## Layout

```
samples/conference/
├── Conference.slnx
├── docs/catalog/ubiquitous-language.md
├── src/Services/Catalog/
│   ├── Domain/            # Session, its rules, errors, events and memento
│   ├── Application/       # CreateSession and GetSession: commands, queries, validators, handlers
│   ├── Infrastructure/    # EF Core on PostgreSQL: data class, repository, read model, migrations; the Development privilege source
│   ├── Migrator/          # migrates the database and grants the runtime role; the API never migrates
│   └── Api/               # minimal API endpoints and the host
└── tests/Catalog/
    ├── Domain.Tests/          # YAF.Testing only
    ├── Application.Tests/     # YAF.Testing only; error and pipeline approval files
    └── Api.IntegrationTests/  # YAF.Testing.Integration; PostgreSQL in a container
```

References point inwards: `Api` and `Migrator` → `Infrastructure` → `Application` → `Domain`. The sample references YAF by project references and builds in the main solution, `YAF.slnx`, too.

## Run it

From the repository root:

```bash
dotnet build samples/conference/Conference.slnx
dotnet test --solution samples/conference/Conference.slnx                                       # needs Docker
dotnet test --solution samples/conference/Conference.slnx --filter-not-trait "Category=Docker"  # without Docker
```

The tests in category `Docker` start PostgreSQL in a container and run the API in memory against it: `SessionEndpointsTests` creates a session over HTTP and reads it back.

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
dotnet user-jwts create --project samples/conference/src/AppHost --audience catalog --name organiser   # prints a token
dotnet user-jwts create --project samples/conference/src/AppHost --audience registrations --name organiser   # prints a second token
dotnet user-secrets set --project samples/conference/src/AppHost "DevelopmentPrivileges:<user id>:<tenant id>:0" "sessions.manage"
dotnet user-secrets set --project samples/conference/src/AppHost "DevelopmentPrivileges:<user id>:<tenant id>:1" "sessions.publish"
dotnet user-secrets set --project samples/conference/src/AppHost "DevelopmentPrivileges:<user id>:<tenant id>:2" "sessions.view"
dotnet run --project samples/conference/src/AppHost                                                    # prints the dashboard's URL
```

The `<user id>` is the id YAF derives from the issuer `dotnet-user-jwts` and the subject `organiser` ([Authentication](../../docs/articles/authentication.md), "The user id"); the `<tenant id>` is any UUID you choose. Git ignores the `appsettings.Development.json` that `dotnet user-jwts` writes into `src/AppHost`, and the `aspire.config.json` there. The dashboard shows `pg`, `rabbit`, both migrators finished with exit code 0 and both APIs healthy, with the URL of each API. Then, with the first token in `TOKEN`, the second in `REGISTRATIONS_TOKEN`, the tenant in `TENANT`, Catalog's URL in `CATALOG` and Registrations' in `REGISTRATIONS`:

```bash
curl -X POST "$CATALOG/api/v1/sessions" -H "Authorization: Bearer $TOKEN" -H "X-Tenant-Id: $TENANT" \
  -H "Content-Type: application/json" -d '{"title":"Domain modelling","capacity":30,"format":"talk","price":0,"currency":"EUR"}'   # returns its id
curl -X POST "$CATALOG/api/v1/sessions/<id>/publish" -H "Authorization: Bearer $TOKEN" -H "X-Tenant-Id: $TENANT"            # 204
```

Registrations keeps a summary of the published session once it has consumed `SessionPublishedV1`. Read it with the permission `sessions.view` (`404` until the event has arrived):

```bash
curl "$REGISTRATIONS/api/v1/session-summaries/<id>" -H "Authorization: Bearer $REGISTRATIONS_TOKEN" -H "X-Tenant-Id: $TENANT"   # its id, title, start and capacity
```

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

## Read more

The articles explain these patterns with the sample's code:

- [Domain](../../docs/articles/domain.md)
- [Results and errors](../../docs/articles/results-and-errors.md)
- [Application pipeline](../../docs/articles/application-pipeline.md)
- [Persistence](../../docs/articles/persistence.md)
- [Minimal APIs](../../docs/articles/http-minimal-apis.md)
- [Authentication](../../docs/articles/authentication.md)
- [Authorization](../../docs/articles/authorization.md)
- [Tenancy](../../docs/articles/tenancy.md)
- [Testing](../../docs/articles/testing.md)

## Rules for changing the sample

The instructions for this tree are the `samples/AGENTS.md` section of [`docs/spec/agents/AGENTS.nested.md`](../../docs/spec/agents/AGENTS.nested.md). In short: public YAF APIs only; every pattern in the concept map has a file and a test; a new domain term goes into the ubiquitous language; moving a file can break a documentation include.
