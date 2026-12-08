# Persistence

`YAF.Persistence.EfCore` stores aggregates with EF Core, and `YAF.Persistence.EfCore.PostgreSql` connects it to PostgreSQL. The domain never sees EF Core. Its aggregates write their state into memento interfaces, as the [domain article](domain.md) describes, and a service's infrastructure implements each memento interface with a **data class** that EF Core maps. A repository moves state between an aggregate and its data class with `Snapshot` and `Restore`, and the unit of work saves.

Three ideas run through the packages:

- Data classes are generated from the memento interface. The developer declares a one-line class; the members, the column types and the names follow from conventions.
- A repository never saves. It tracks what it loads and adds, and the unit of work of the command flushes, dispatches the domain events and commits, all in one transaction.
- Commands and queries each run in a transaction: a command in the unit of work's, a query in a read-only one that is never committed.

The snippets come from the sample's Catalog service, which stores sessions in PostgreSQL. Its persistence code lives in the project `Catalog.Infrastructure`:

```
Services/Catalog/Infrastructure/
├── Persistence/
│   ├── DataModel/SessionData.cs
│   ├── Configuration/SessionDataConfiguration.cs
│   ├── Repositories/SessionRepository.cs
│   ├── ReadModels/SessionReadModel.cs
│   ├── CatalogDbContext.cs
│   ├── CatalogDbContextFactory.cs
│   └── Migrations/
└── InfrastructureModule.cs
```

How the tenants are kept apart, by a query filter and by PostgreSQL row-level security, is described in [Tenancy](tenancy.md). How classified members are encrypted at rest, with which keys, and how a key is rotated is described in [Data protection](data-protection.md).

## The data class

Declare the data class as a `partial` class marked <xref:YAF.Persistence.EfCore.MementoDataAttribute> that implements exactly one memento interface. Name it after the entity with the suffix `Data`:

[!code-csharp[](../../samples/conference/src/Services/Catalog/Infrastructure/Persistence/DataModel/SessionData.cs#data-class)]

The `MementoData` generator, which ships inside `YAF.Core` with the other analyzers, emits the rest:

- The base class: <xref:YAF.Persistence.EfCore.AggregateData> when the interface derives from `IAggregateMemento`, with the id, version, tenant and stamps; <xref:YAF.Persistence.EfCore.OwnedEntityData> when it derives from `IOwnedEntityMemento`, with the id and stamps.
- A settable property with the member's own type for every other member of the interface. A typed id stays a typed id and `Money` stays `Money`; the conventions decide how they are stored.
- For a child collection such as `IList<Seat.IMemento> Seats { get; }`, a mapped `List<SeatData> SeatRows` and an explicit implementation of `Seats` that is a view over those rows. A factory member such as `Seat.IMemento NewSeat()` returns a new `SeatData`. The child's data class is the `[MementoData]` class of the child interface in the same project.

For a member that is encrypted at rest, such as a `[PersonalData]` email address, the generator emits a mapped `…Protected` column with the ciphertext, a mapped `…Hash` column when the member is `[Searchable]`, and the clear member unmapped (see [The storage shape](data-protection.md#the-storage-shape)).

A member that only EF Core needs, such as a navigation, goes in the class's own partial part; the generator does not emit a member declared there. The analyzer `YAF2010` reports, as an error, a `[MementoData]` class that is not `partial`, that implements no memento interface or more than one, or whose child interface has no data class.

`Snapshot` and `Restore` stay hand-written in the aggregate. The memento round-trip test under [Testing it](#testing-it) checks them against the generated class.

## The context and its conventions

A service's context derives from <xref:YAF.Persistence.EfCore.YafDbContext>, which takes the context's options and an <xref:YAF.Persistence.EfCore.IYafDbContextServices>, the execution context accessor and the `TimeProvider` that YAF's interceptors read. `OnModelCreating` applies the service's configurations, then calls `ApplyYafModel(this)` **last**:

[!code-csharp[](../../samples/conference/src/Services/Catalog/Infrastructure/Persistence/CatalogDbContext.cs#context)]

The conventions map the typed members of the data classes, so a service writes no converter for them:

| Member type | Stored as | Applied by |
|---|---|---|
| Typed id | Its `Guid` (`uuid`), through `TypedIdConverter<TId>` | `ConfigureConventions` of `YafDbContext` |
| Smart enumeration | Its code, at most 64 characters, through `EnumerationConverter<T>` | `ConfigureConventions` |
| C# `enum` | Its name, at most 64 characters | `ConfigureConventions` |
| `Currency` | Its code | `ConfigureConventions` |
| `EmailAddress` | Its value, at most 254 characters | `ConfigureConventions` |
| `Percentage` | Its value | `ConfigureConventions` |
| `Money`, `Period`, `DateRange` | A complex property, one column per component (`Price_Amount`, `Price_Currency`) | `ApplyYafModel` |

Each also applies to the nullable form, which gets nullable columns. Only the value objects that `YAF.Domain` ships are mapped by convention; a service maps its own value objects in its entity configuration. A context that overrides `ConfigureConventions` calls the base implementation.

The entity configuration sets only what the conventions cannot know: the table name, that the domain assigns the id, and the length of each string:

[!code-csharp[](../../samples/conference/src/Services/Catalog/Infrastructure/Persistence/Configuration/SessionDataConfiguration.cs#entity-configuration)]

For a protected `string` or `byte[]` member, the length goes on its `…Protected` property and is the clear value's, as for the speaker's given name above; `ApplyYafModel` replaces it with the length of the longest ciphertext.

The model fails to build, with an `InvalidOperationException` that names the property at the context's first use, when `ApplyYafModel` was not called or a `string` property has no maximum length.

Four interceptors run on every save of a context registered by YAF:

- **Soft delete** turns the removal of a row whose data class implements `ISoftDeletableMemento` into an update of `DeletedAt` and `DeletedBy`, with the time and the principal that stamping records. The row stays in the store. The removal of any other row stays a delete.
- **Stamping** sets `CreatedAt` and `CreatedBy` on an added row and `ModifiedAt` and `ModifiedBy` on an added or modified row, from the `TimeProvider` and the execution context: the initiator when there is one, else the acting user, else `Guid.Empty`. A save without an execution context throws `MissingExecutionContextException`.
- **Tenant** gives an added tenant-owned row without a tenant the execution context's tenant. A save throws `InvalidOperationException`, naming the entity type, when an added, modified or deleted tenant-owned row belongs to another tenant or the context has no tenant (see [The first layer: the query filter](tenancy.md#the-first-layer-the-query-filter)).
- **Versioning** gives every added or modified aggregate root row a new version, a UUID version 7, and keeps the version the row was loaded with as the original. The update is conditional on that original, so a row that changed meanwhile fails the save. A root keeps its new version for the later saves of the same transaction.

`ApplyYafModel` also adds two named query filters, which every query of the context gets:

- `tenant`, to every tenant-owned entity type and every child of one: a query returns only the rows of the execution context's tenant, and none without a tenant. [Tenancy](tenancy.md#the-first-layer-the-query-filter) describes it.
- `softDelete`, to every entity type whose data class implements `ISoftDeletableMemento`: a query returns only the rows whose `DeletedAt` is not set. An aggregate is soft-deletable when its memento interface derives from `ISoftDeletableMemento` (see [Mementos](domain.md#mementos)); `RemoveAsync` then hides it from every later query instead of deleting it.

## Repositories

A repository is `internal sealed`, one per aggregate, and implements the repository interface the application layer declares. It derives from <xref:YAF.Persistence.EfCore.AggregateRepository%604>, with the aggregate, its id, its data class and its memento interface, and adds the aggregate's children to its queries in `WithChildren`:

[!code-csharp[](../../samples/conference/src/Services/Catalog/Infrastructure/Persistence/Repositories/SessionRepository.cs#repository)]

The base class supplies the reads and writes:

| Member | Does |
|---|---|
| `FindAsync(id, ct)` | Loads the aggregate with its children for change, restores it and tracks it; `null` when none is stored. A second call for the same id in the scope returns the same instance |
| `AddAsync(aggregate, ct)` | Attaches a new data object with the aggregate's snapshot and tracks the aggregate |
| `UpdateAsync(aggregate, ct)` | Writes the snapshot onto the data object the scope loaded, or loads it now, and marks the root row for a new version, also when only a child changed |
| `RemoveAsync(aggregate, ct)` | Marks the data object and its children for deletion |
| `ListAsync(specification, page, ct)` | `protected`. Loads one page of the aggregates that meet the specification, ordered by id, for change |
| `AnyAsync(specification, ct)` | `protected`. Returns whether any stored aggregate meets the specification, without loading or tracking one |

`ListAsync` and `AnyAsync` are for the repository's own methods, which the application's interface names in the ubiquitous language. A repository never returns an `IQueryable` or a data class.

A data class with protected members is encrypted in `AddAsync` and `UpdateAsync`, right after the snapshot, and decrypted in `FindAsync` and `ListAsync`, before the restore, each for the whole graph in one batch (see [Where values are encrypted and decrypted](data-protection.md#where-values-are-encrypted-and-decrypted)).

Nothing is written until the unit of work flushes: a repository never calls `SaveChanges`. Every aggregate it loads, adds, updates or removes is registered with the scope's `IAggregateTracker`, which is how the unit of work finds its domain events and gives it the version of its root row after each flush.

`UpdateAsync` and `RemoveAsync` compare the aggregate's version with the original version the change tracker holds for the root row, never with a version the aggregate carries alone. When they differ, or the root row is gone, they throw `ConcurrencyConflictException` before the database is reached. Child rows have no version, so two commands that each change a child of the same aggregate cannot both commit.

Query handlers do not use repositories. They read through a read-side interface of the application, implemented in infrastructure with `AsNoTracking()` projections to the response, as the sample's `SessionReadModel` does. A projection that reads a protected member is materialised with `ToUnprotectedListAsync` or `FirstOrDefaultUnprotectedAsync`, which return the clear value.

## Specifications and paging

A specification is written against the memento interface (see [Specifications](domain.md#specifications) in the domain article). <xref:YAF.Persistence.EfCore.Specifications.SpecificationTranslator>`.Translate<TMemento, TData>(specification)` rewrites its condition into one on the data class, member by member, so EF Core can run it in the store. Typed members keep their type, so a specification compares a status with the enumeration value and EF Core applies the member's converter. A member that is not a public property of the data class, such as a child collection, fails the translation with `NotSupportedException`. An equality on a `[Searchable]` protected member needs the overload with an <xref:YAF.Infrastructure.Cryptography.ILookupHasher>, which compares the member's hash column; any other use of a protected member fails the translation (see [Searching](data-protection.md#where-values-are-encrypted-and-decrypted)). `ListAsync` and `AnyAsync` translate their specification this way, with that overload for a data class with protected members.

A list query takes a <xref:YAF.Persistence.EfCore.Paging.Page>`(Offset, Limit)`. The limit is clamped to between 1 and `Paging:MaxLimit` (<xref:YAF.Persistence.EfCore.Paging.PagingOptions>, default 200) and a negative offset to zero, so no query returns an unbounded list. `ListAsync` orders by id, so every page is deterministic. <xref:YAF.Persistence.EfCore.Paging.PagedList%601> carries a page to a client: its items, whether more follow, the next cursor and an optional total count. Cursor paging is not there yet; `NextCursor` is `null` for offset paging.

## The unit of work and the query transaction

`AddYafDbContext` registers the scope's `IUnitOfWork` and `IQueryTransaction` over the context; the pipeline runs every command inside the first and every query inside the second, as the [application pipeline article](application-pipeline.md) describes. The first context registered is the unit-of-work context.

The unit of work runs a command in one read-committed transaction, inside EF Core's execution strategy:

1. run the handler;
2. save the changes;
3. give each tracked aggregate the new version of its root row;
4. dispatch the domain events the tracked aggregates queued;
5. repeat steps 2 to 4 until a round raises no event;
6. commit.

A failed result of the handler or of a domain event handler rolls back and is returned. Events still raised after 10 rounds roll back with `ApplicationErrors.DomainEventDepthExceeded`. A save that finds a row changed by someone else throws `ConcurrencyConflictException`, which the pipeline turns into `core.concurrency.conflict`. When the execution strategy retries after a transient failure, the unit of work first clears the change tracker and the aggregate tracker, so the handler loads every aggregate again. Each run is an activity `yaf.uow` of source `YAF.Persistence.EfCore`, and retries are counted in `yaf.uow.retries`.

The query transaction starts with `SET TRANSACTION READ ONLY`, so the store refuses any write and the query sees one snapshot. It is never committed: it is rolled back when the work ends. A provider whose interceptor implements <xref:YAF.Persistence.EfCore.UnitOfWork.IQueryTransactionInterceptor> sends the read-only mode with the first query, so it costs no round trip of its own; `AddYafPostgres` adds such an interceptor. A context without one, such as one registered with `AddYafDbContext` and `UseNpgsql` alone, gets the query transaction's own `SET TRANSACTION READ ONLY`. A query that runs while the context is already in a transaction, such as one in a domain event handler, runs in that transaction.

## Registering the context

<xref:YAF.Persistence.EfCore.PostgreSql.YafPostgresServiceCollectionExtensions>`.AddYafPostgres<TContext>(connectionName)` registers a context on PostgreSQL. The sample's infrastructure module calls it, then registers the repository and the read model:

[!code-csharp[](../../samples/conference/src/Services/Catalog/Infrastructure/InfrastructureModule.cs#registration)]

It reads the connection string `ConnectionStrings:<connectionName>` and configures the context with:

- retry on transient failures and a command timeout of 30 seconds;
- PostgreSQL's error detail only in the `Development` environment;
- snake_case names for tables and columns, also the columns of complex types (`price_amount`);
- the migration history table `__ef_migrations_history`, with no schema;
- an interceptor that sends the tenant settings of row-level security with the first command of every transaction (see [The settings of a transaction](tenancy.md#the-settings-of-a-transaction)).

It also registers the context's migrator (see [Migrations](#migrations)).

`AddYafPostgres` calls <xref:YAF.Persistence.EfCore.YafDbContextServiceCollectionExtensions>`.AddYafDbContext<TContext>(configure)`, which is independent of the database. It registers the context per scope with the conventions, the four interceptors and the model check, the unit of work, the query transaction and the paging options. Call `AddYafApplication` first: the context needs its execution context accessor, and the unit of work its aggregate tracker and domain event publisher. The unit of work and the security event recorder log and count, so the host must register logging and metrics, as every .NET host builder does. A `TimeProvider` is added when none is registered. Register a context with one of the two methods only: either throws `InvalidOperationException`, naming the context, when the context is already registered some other way, such as by a plain `AddDbContext`. Calling the same method again for the same context registers nothing.

## Health checks

`AddYafDbContext` registers two health checks for each context, so `AddYafPostgres` does too. Both run in a scope of their own through a connection of the context, so as the role the service runs as, and both have a timeout of 2 seconds. A failed check writes no description, exception or data, because the provider's message may name the host, the port or the user; a check cut off by its timeout fails the same way.

| Check | Tags | Unhealthy while |
|---|---|---|
| `yaf.database.<Context>` | `ready` | The database cannot be reached. It runs `SELECT 1`, bypasses EF Core's interceptors and reads no table |
| `yaf.migrations.<Context>` | `startup`, `ready` | A migration of the context's assembly is not in the migration history, or the history cannot be read. It creates and locks nothing |

The tags are the constants of <xref:YAF.Infrastructure.Health.YafHealthTags>. `AddYafInfrastructure`, which `AddYafDbContext` calls, adds the liveness check, the only one tagged `live`, and a `ready` check that fails once the host is stopping. No database check is tagged `live`: a database that is down makes the service not ready, not dead.

The pending-migrations check needs `SELECT` on the history table `__ef_migrations_history`. The PostgreSQL migrator grants the runtime role that right and no other on the table. The checks only report: the service maps the endpoints. The sample's Catalog API maps `/health/live`, `/health/ready` and `/health/startup`, each running the checks of its tag, without authentication, and with the default writer, which writes the status and no details:

[!code-csharp[](../../samples/conference/src/Services/Catalog/Api/Program.cs#host)]

## Migrations

The schema comes only from ordinary EF Core migrations, kept in the infrastructure project's `Persistence/Migrations/` and created with `dotnet ef migrations add <Name>`. `dotnet ef` builds the model through a design-time factory that registers the context exactly as the service does, so a migration sees the service's real model. Building the model opens no connection and reads no execution context, so the factory calls `AddYafDesignTimeContext()`, which registers an execution context accessor without a context: a query through such a context matches no tenant, and a save throws `MissingExecutionContextException`. Call it in a design-time factory only:

[!code-csharp[](../../samples/conference/src/Services/Catalog/Infrastructure/Persistence/CatalogDbContextFactory.cs#design-time-factory)]

`dotnet ef migrations has-pending-model-changes`, run in the infrastructure project, reports a model change that has no migration. Review the SQL of each migration before committing it. A migration that creates a tenant-owned table also puts it under row-level security (see [The second layer: row-level security](tenancy.md#the-second-layer-row-level-security)).

Migrations are applied by the service's migrator, a worker host of its own that runs <xref:YAF.Persistence.EfCore.Migrator.MigratorWorker%601>; the sample's is `Catalog.Migrator`. The worker runs once the <xref:YAF.Persistence.EfCore.Migrator.IDatabaseMigrator%601> that `AddYafPostgres` registers, then stops the host: the process exits with 0 when the database was migrated and with 1 when the migrator failed. The PostgreSQL migrator connects as the migrator role, migrates under an advisory lock, grants the runtime role its rights and checks the isolation of every tenant table; [Two roles](tenancy.md#two-roles) describes the roles and the checks. The service itself never migrates.

## Rules

1. The context derives from `YafDbContext`, is registered with `AddYafPostgres<T>` or `AddYafDbContext<T>` alone, and calls `ApplyYafModel(this)` last in `OnModelCreating`.
2. A data class is a one-line `[MementoData] partial` class named `<Entity>Data` that implements one memento interface. Members only EF Core needs go in its own partial part.
3. Typed members need no converter in the service. A service maps only its own value objects.
4. Every string property has a maximum length. Ids come from the domain: map them `ValueGeneratedNever()`.
5. A repository is `internal sealed`, one per aggregate, derives from `AggregateRepository`, and implements an interface the application owns. It never returns `IQueryable` or data classes.
6. A repository never calls `SaveChanges` and never opens a transaction or a connection of its own. The unit of work saves.
7. Do not catch `ConcurrencyConflictException`: the pipeline turns it into `core.concurrency.conflict`.
8. Query handlers read through read models with `AsNoTracking()` projections, never through repositories.
9. Every list query is paged with a clamped `Page` and has a deterministic order.
10. A specification used in a store query reads only mapped members of the data class, and a protected member only in an equality on a `[Searchable]` member.
11. The schema comes only from migrations. Services never migrate at startup, and `EnsureCreated` is not used.
12. SQL is LINQ or parameterised. `IgnoreQueryFilters` is a banned API outside YAF.

## Configuration

| Key | Default | What it does |
|---|---|---|
| `ConnectionStrings:<name>` | none | The connection string `AddYafPostgres` reads. Startup fails, naming the key, when it is missing or, outside `Development`, does not set `SSL Mode=VerifyFull` |
| `Paging:MaxLimit` | `200` | The largest page a list query returns. A value that is not a whole number of at least 1 fails startup, naming the key |

Both are validated when the host starts, so a broken setting stops the service before the first request. `AddYafDbContext` also binds the section `Persistence`, whose one key, the unsafe switch `Persistence:DisableRowLevelSecurity`, is described under [Turning row-level security off](tenancy.md#turning-row-level-security-off) in the tenancy article. The migrator reads two keys of its own, `ConnectionStrings:<name>-migrator` and `Postgres:Roles:<name>:Runtime`, listed under [Configuration](tenancy.md#configuration) in the tenancy article.

## Testing it

- Every data class has a memento round-trip test through the generated class. <xref:YAF.Testing.MementoAssert>`.RoundTrips` snapshots the aggregate into a new data object, restores it, snapshots again and compares. Build the aggregate with a value in every member:

[!code-csharp[](../../samples/conference/tests/Catalog/Api.IntegrationTests/Persistence/SessionDataTests.cs#data-class-test)]

- Test a repository against PostgreSQL, never against an in-memory provider, which is a banned API. The sample's test uses the app of its collection, whose database the app's migrator set up, and `SeedAsync(tenant, actor, seed)` of the factory, which runs the work in a scope of the app with that tenant, as the runtime role (see [Integration tests](testing.md#integration-tests)). It stores through one scope and reads back through a new one. The test saves the context itself, as the unit of work would. Mark the test with the trait `Category=Docker`:

[!code-csharp[](../../samples/conference/tests/Catalog/Api.IntegrationTests/Persistence/SessionRepositoryTests.cs#repository-test)]

- Test the model as `dotnet ef` builds it, through the design-time factory: that every memento member is mapped and that every string has a maximum length. The sample's `CatalogModelTests` does this without a database.
- Test that protected members are stored as ciphertext and round-trip through the repository, as the sample's `SpeakerProtectionTests` does (see [Testing it](data-protection.md#testing-it) in the data protection article).
- Test an update with a stale version: the save, or `UpdateAsync` itself, ends in `ConcurrencyConflictException`.
- Give each test a tenant of its own instead of cleaning data between tests.
- Test the health endpoints against the app's own database: `/health/ready` and `/health/startup` are healthy once the migrator has run. YAF's own tests stop the database and leave a migration pending to see each check fail.
