# Conference — the YAF reference sample

A conference organiser publishes sessions, and people register for them. The sample is built only on YAF packages and shows each pattern once, with a test. The documentation includes its code, so it shows the recommended way and takes no shortcuts. All data is synthetic.

So far the sample has one bounded context, **Catalog**, with one aggregate, `Session`, which can be created and read over minimal APIs. The Registrations service, the cross-context flows and the Aspire AppHost come in later milestones. The words the code uses are defined in [the Catalog's ubiquitous language](docs/catalog/ubiquitous-language.md).

## Layout

```
samples/conference/
├── Conference.slnx
├── docs/catalog/ubiquitous-language.md
├── src/Services/Catalog/
│   ├── Domain/            # Session, its rules, errors, events and memento
│   ├── Application/       # CreateSession and GetSession: commands, queries, validators, handlers
│   ├── Infrastructure/    # EF Core on PostgreSQL: data class, repository, read model, migrations
│   └── Api/               # minimal API endpoints and the host
└── tests/Catalog/
    ├── Domain.Tests/          # YAF.Testing only
    ├── Application.Tests/     # YAF.Testing only; error and pipeline approval files
    └── Api.IntegrationTests/  # YAF.Testing.Integration; PostgreSQL in a container
```

References point inwards: `Api` → `Infrastructure` → `Application` → `Domain`. The sample references YAF by project references and builds in the main solution, `YAF.slnx`, too.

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

The API itself reads its database from the connection string `ConnectionStrings:catalog`. Until the AppHost exists, the integration tests are the way to run it.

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
| Generated data class from the memento interface | `src/Services/Catalog/Infrastructure/Persistence/DataModel/SessionData.cs` | `tests/Catalog/Api.IntegrationTests/Persistence/SessionDataTests.cs` |
| Repository and unit of work on PostgreSQL | `src/Services/Catalog/Infrastructure/Persistence/Repositories/SessionRepository.cs` | `tests/Catalog/Api.IntegrationTests/Persistence/SessionRepositoryTests.cs` |
| Read model with projections that track nothing | `src/Services/Catalog/Infrastructure/Persistence/ReadModels/SessionReadModel.cs` | `tests/Catalog/Api.IntegrationTests/Sessions/SessionEndpointsTests.cs` |
| Model built by the design-time factory; migrations | `src/Services/Catalog/Infrastructure/Persistence/CatalogDbContextFactory.cs` | `tests/Catalog/Api.IntegrationTests/Persistence/CatalogModelTests.cs` |
| Minimal API endpoints, results as responses or problem documents | `src/Services/Catalog/Api/Sessions/CreateSessionEndpoint.cs` | `tests/Catalog/Api.IntegrationTests/Sessions/SessionEndpointsTests.cs` |

## Read more

The articles explain these patterns with the sample's code:

- [Domain](../../docs/articles/domain.md)
- [Results and errors](../../docs/articles/results-and-errors.md)
- [Application pipeline](../../docs/articles/application-pipeline.md)
- [Persistence](../../docs/articles/persistence.md)
- [Minimal APIs](../../docs/articles/http-minimal-apis.md)
- [Testing](../../docs/articles/testing.md)

## Rules for changing the sample

The instructions for this tree are the `samples/AGENTS.md` section of [`docs/spec/agents/AGENTS.nested.md`](../../docs/spec/agents/AGENTS.nested.md). In short: public YAF APIs only; every pattern in the concept map has a file and a test; a new domain term goes into the ubiquitous language; moving a file can break a documentation include.
