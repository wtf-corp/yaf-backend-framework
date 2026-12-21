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

A host has one outbox context: the unit-of-work context that implements `IOutboxDbContext` and that `UseOutbox` names. For it `AddYafPostgres` registers the outbox's claims, its listener and its notifier. A second call for another context that implements `IOutboxDbContext` throws `InvalidOperationException`, naming both contexts, and registers nothing for the second one. A context without an outbox can be registered beside it.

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

## The audit trail

A context that implements <xref:YAF.Persistence.EfCore.Audit.IAuditDbContext> keeps an audit trail of its changes: one row in `yaf_audit` for every insert, update and delete of an audited entity, written in the transaction of the change. A sealer links each tenant's rows into a hash chain afterwards, signed checkpoints and an anchor record the heads of the chains, and the tables are partitioned by month, so that an old month is dropped whole instead of row by row. A context without the interface audits nothing.

The trail is **tamper-evident**: a change to a sealed row, or a missing one, is found when the chains are verified; nothing prevents it. It is only as strong as the anchor is out of reach of whoever can alter the tables.

The sample's `CatalogDbContext`, shown under [The context and its conventions](#the-context-and-its-conventions), implements the interface with its four sets:

| Set | Table | Holds |
|---|---|---|
| `AuditRows` | `yaf_audit` | One row per change of an audited entity |
| `AuditSeals` | `yaf_audit_seals` | One link of its tenant's chain per sealed row |
| `AuditCheckpoints` | `yaf_audit_checkpoints` | The signed head of a tenant's chain in a month, written before the month is dropped |
| `AuditAnchors` | `yaf_audit_anchor` | The verified heads that the default anchor recorded |

`ApplyYafModel` maps the four row types, and the next `dotnet ef migrations add` creates the tables. The migration then partitions `yaf_audit` and `yaf_audit_seals` by month and puts all four tables under row-level security, in that order: the partitioned table replaces the one `CreateTable` made and would not keep a policy added before. The sample's migration `CatalogAuditTrail` calls `PartitionYafTableByMonth("yaf_audit", "occurred_at")` and `PartitionYafTableByMonth("yaf_audit_seals", "occurred_at")`, then `EnableYafRowLevelSecurity` for each of the four tables. <xref:YAF.Persistence.EfCore.PostgreSql.Audit.MonthlyPartitionMigrationExtensions>`.PartitionYafTableByMonth` replaces the table, still empty, with one of the same name partitioned by range of the column, with the same columns, keys, constraints and indexes. It creates no month and no default partition, so a row whose month does not exist is refused (see [Months](#months)).

### What is audited

In a context that implements the interface, every aggregate's data class and every child's is audited, unless it is marked <xref:YAF.Persistence.EfCore.Audit.NotAuditedAttribute> with a reason. Any other entity class is audited when it is marked <xref:YAF.Persistence.EfCore.Audit.AuditedAttribute>.

An interceptor runs on every save, after the stamping, tenant and versioning interceptors, and adds one row for each added, modified or deleted audited entity to the save's batch. The row is written in the same transaction as the change, so no change commits without its row, and writing it takes no lock. A save without an execution context throws `MissingExecutionContextException`.

| Column | Holds |
|---|---|
| `id` | A UUID version 7 |
| `tenant_id` | The tenant the save writes the entity under |
| `occurred_at` | The time of the save, from the `TimeProvider`; the partition column |
| `actor`, `initiator` | The execution context's actor and initiator, written `<kind>:<id>`: `user:<user id>`, `service:<name>`, `system:<reason>`, or `anonymous` |
| `origin`, `correlation_id`, `trace_id` | From the execution context, and the trace id of the current activity |
| `entity`, `entity_id` | The memento type as in field ids, such as `Session.IMemento`, and the entity's id |
| `operation` | `insert`, `update` or `delete` |
| `changes` | A `jsonb` object, member → `{old, new}` |
| `xact_id` | The id of the transaction that wrote the row, from the column's default `pg_current_xact_id()::text::bigint` |

`changes` lists every member with its new value for an insert, every member with its old value for a delete, and the modified members with both for an update; the key is not listed. A value is written as stored, after its converter, and by its classification:

- a `[SecretData]` member by name only, as an empty object;
- a protected member with its stored ciphertext, old and new, under the member's name; its hash column is not listed. Destroying the subject key erases the value from the trail too (see [Erasure by destroying the subject key](data-protection.md#erasure-by-destroying-the-subject-key));
- a `[StoredInClear]` member encrypted for the audit row: with the subject key in a memento that implements `IDataSubjectOwnedMemento`, else with the `encryption` ring. The key may have to be loaded, so a synchronous `SaveChanges` of such an entity throws `InvalidOperationException`: save it with `SaveChangesAsync`;
- any other value in clear.

`actor` and `initiator` hold a user's id, never a name: no directly identifying data, but a pseudonymous identifier that destroying a subject key does not remove.

The service never writes, updates or deletes these rows itself. The PostgreSQL migrator grants the runtime role only `INSERT` and `SELECT` on the four tables, and on `yaf_business_events` and `yaf_security_events`, so an `UPDATE` or `DELETE` as the runtime role fails with `42501`.

### The hash chain and the sealer

One instance seals at a time: the one that holds the lock `yaf.audit-sealer`. The sealer is the singleton worker of that name, which the audit registration adds to each host with such a context. Every instance asks for the lock every five seconds, so another one takes over within seconds once the holder stops or loses it. A migrator host asks for no lock and seals nothing. The holder's run lasts as long as it holds the lock: it opens one scope, as the system principal, and one standing cross-tenant elevation with reason `audit-sealer`, recorded once per run as `elevation.started`, and seals at once and then every `Audit:SealInterval` until the lock is lost or the host stops.

The lock is a session advisory lock on a connection of its own when `ConnectionStrings:<name>-direct` is set, and a lease row in `yaf_leases` otherwise (see [Configuration](#configuration)); log event `SingletonLockMode` says at start which. For a context that implements <xref:YAF.Persistence.EfCore.Workers.ILeasesDbContext>, as the sample's `CatalogDbContext` does, the audit registration registers the lease lock itself, and a lock the app registers stays. So the audited context implements `ILeasesDbContext`, or the direct connection is set, or the host fails its start: the start check `audit-sealer-lock` names the context and both remedies. The same check fails the start of a host without the execution context services of `AddYafApplication`, in which the sealer can neither take a lease lock nor open its scope, naming the context and that call; when the lock is missing too, it lists both failures. A migrator host is not checked.

Each batch of up to 500 rows runs in a transaction of its own. The PostgreSQL row source takes `pg_try_advisory_xact_lock`, so two instances never seal at once, and reads only the rows whose `xact_id` is below the `xmin` of its snapshot, ordered by `xact_id`, then `id`. Those rows belong to transactions that ended before every transaction still running, so a row committed later can never come before one already sealed, and the write path takes no lock.

For each row the sealer appends to `yaf_audit_seals`:

- `audit_id` and `occurred_at`, the audited row's, so that a seal lies in its row's month even when it is sealed in the next;
- `tenant_id` and `sequence`, the next number in the tenant's chain, starting at 1;
- `prev_hash`, the hash of the tenant's previous seal, or 64 zeros (the genesis hash) for the first;
- `hash`, `SHA-256(prev_hash ‖ canonical JSON of the row)`: the row's columns in a fixed order, as `Utf8JsonWriter` writes them without indentation, with `changes` as PostgreSQL's text of the `jsonb` value.

Nothing is updated in place. The chain covers what is stored, ciphertext included, so a destroyed subject key does not break it. Each batch is one span `yaf.audit.seal` with the tag `yaf.audit.sealed_rows`. The worker host beats the heartbeat `yaf.singleton.yaf.audit-sealer` while the instance waits for the lock, asks for it and runs the sealer, so a long backlog does not stall it. It stalls while a run blocks its thread before it first yields, and while a run goes on after its lock was lost. A pass that fails logs event 2007 with the exception's type, never its message, and its rows wait for the next pass, one interval later. <xref:YAF.Persistence.EfCore.Audit.IAuditSealer>`.SealAsync` seals at once; it throws `InvalidOperationException` outside a cross-tenant elevation.

### The unsealed window

Between its commit and its seal a row is stored but in no chain: this is the **unsealed window**. It lasts up to the seal interval, longer while a running transaction holds the snapshot back. A change made to a row inside the window is not detected by verification, which starts from what the sealer read.

After each pass the holder measures the window: the gauge `yaf.audit.unsealed` counts the unsealed rows, and `yaf.audit.seal.lag` gives the age of the oldest in seconds. While that age is past `Audit:SealLagThreshold`, the readiness check `yaf.audit.<Context>`, tagged `ready`, reports `Degraded`, and each time the oldest row passes the threshold the security event `audit.seal_lag` is recorded once. Only the holder reports a backlog: on the other instances, on the holder until its first measurement, and once its run has ended, the gauges report 0 and the check reports none. The gauges exist once the instance has started a run of the sealer or answered a readiness check; before that they are absent. Read the backlog from the instance that holds the lock, or take the highest value across instances.

### Checkpoints, verification and the anchor

A **checkpoint** is the signed head of a tenant's chain in one month. <xref:YAF.Persistence.EfCore.Audit.IAuditCheckpoints>`.WriteAsync(month)` seals what it can, then writes one row to `yaf_audit_checkpoints` for each tenant with rows in the month: the sequence and hash of the tenant's last seal in it, its number of rows, the key id and an HMAC-SHA-256 signature under the current key of the `audit` ring (see [Key rings](data-protection.md#key-rings)). A month with a row that cannot be sealed yet gets no checkpoint: the call throws, and the month must not be dropped. It runs only in the system principal's standing cross-tenant elevation and throws in any other context; [dropping a month](#dropping-a-month) calls it.

<xref:YAF.Persistence.EfCore.Audit.IAuditChainVerifier>`.VerifyAsync` checks the chain of every tenant, inside its caller's cross-tenant elevation:

1. Every checkpoint of the tenant must carry a valid signature; one under a key that is no longer in the ring fails.
2. Verification starts from the latest signed checkpoint, or from the genesis hash when the tenant has none. Nothing else is a starting point.
3. Every anchor after that start must still be the seal at its sequence, with the same hash. An anchor is not signed, so it is an extra check, never a start.
4. Each later seal must come next in sequence, link to the previous hash, have its row still in `yaf_audit` and carry the hash of that row.

A tenant whose chain holds counts `yaf.audit.chain.verified`, and its head goes to the <xref:YAF.Persistence.EfCore.Audit.IAuditAnchor>. One whose chain does not counts `yaf.audit.chain.broken` and records the critical security event `audit.chain_broken` for that tenant, and the call returns `false`. The default anchor appends the head to `yaf_audit_anchor` and logs it with event 2008, with the tenant, the sequence and the hash, nothing of the rows. That table is in the same database, so it is only as far out of reach as the tables: register another `IAuditAnchor` to write the heads elsewhere.

In a host with jobs (`AddYafJobs`), the cron job `yaf.audit.verify` runs the verifier every hour at minute 17, schedule `0 17 * * * *`, in the time zone `Cron:TimeZone` (UTC by default), inside a cross-tenant elevation of its own with the reason `audit-verification`. Its schedule is changed with `Cron:Jobs:yaf.audit.verify:Schedule`, and `Cron:Jobs:yaf.audit.verify:Enabled` set to `false` turns it off. A run may take 50 minutes: the limit is its own, so `Yaf:Pipeline:DefaultTimeout` does not cancel it, and no key changes it.

The verifier writes the anchors last, after every tenant is verified: a run cancelled or failed before then writes none. A broken chain does not fail the run, since the verifier has recorded `audit.chain_broken` for that tenant by then. A host without jobs, or its operator, calls `VerifyAsync` itself, and a test calls it through the factory (see [Testing it](#testing-it)).

### Months

`yaf_audit` and `yaf_audit_seals`, and the event tables `yaf_business_events` and `yaf_security_events`, are partitioned by month of `occurred_at`. A month is named `<table>_yYYYYmMM` and holds the rows from its first day, 00:00 UTC, to the next month's. The PostgreSQL migrator installs two functions after migrating and creates the current and the next month of each table partitioned by month, logging each month it creates with event 2011.

| Function | Does |
|---|---|
| `yaf_create_month(regclass, date)` | Creates a month of a table partitioned by month, or does nothing when it exists, and revokes every privilege on it from every role but its owner, `PUBLIC` included |
| `yaf_drop_month(regclass, date)` | Drops a past month of `yaf_audit` with the same month of `yaf_audit_seals`, only after its checkpoints (see [Dropping a month](#dropping-a-month)) |

Both are `SECURITY DEFINER`, owned by the migrator role, with a fixed `search_path` and `EXECUTE` revoked from `PUBLIC`. The runtime role has rights on the parent tables only and none on a month: a statement through the parent applies the parent's row-level security policy, while a month has no policy of its own, so a month read directly is refused instead of showing every tenant's rows.

A row whose month does not exist is refused, so the months must be created before they are needed. <xref:YAF.Persistence.EfCore.PostgreSql.Audit.IPartitionMaintenance>`.EnsureAheadAsync(months)` creates the current month and the next `months` months of each table partitioned by month, in UTC by the database's clock, through `yaf_create_month` on the maintenance connection, in one transaction. A month that exists is left as it is, and each month created is logged. It needs no execution context and no elevation and touches no table as the runtime role. It throws `ArgumentOutOfRangeException` for a negative count; the database refuses with `42P07` when a table of a month's name is not that month and with `42501` when the maintenance role may not execute the function.

### The maintenance role

Creating or dropping a month needs ownership of its table, so a third login role does it through the two functions and nothing else:

| Role | Used by | Rights |
|---|---|---|
| Maintenance | `IPartitionMaintenance`, through `ConnectionStrings:<name>-maintenance` | `CONNECT` on the database, `USAGE` on the schemas and `EXECUTE` on the two functions; not a superuser, no `BYPASSRLS`, owns no table, no privilege on a table of the model |

The platform creates the login, as it creates the runtime role. When `Postgres:Roles:<name>:Maintenance` names it, the migrator grants it those rights and refuses to finish, with an `InvalidOperationException` naming the key, when the role does not exist, is a superuser, has `BYPASSRLS`, owns a table or has a privilege on a table of the model. Without that key the migrator grants it nothing.

`AddYafPostgres` registers <xref:YAF.Persistence.EfCore.PostgreSql.Audit.IPartitionMaintenance> as a singleton for a context that implements `IAuditDbContext`; the host must also call `AddYafApplication`. It checks the maintenance connection string at its first call, not at startup, and throws `InvalidOperationException` naming the key when it is missing or, outside `Development`, does not set `SSL Mode=VerifyFull`.

### Dropping a month

The append-only tables have no row-level delete for any role; a month is dropped whole. <xref:YAF.Persistence.EfCore.PostgreSql.Audit.IPartitionMaintenance>`.DropExpiredAsync(month)` takes the month as its first day, and throws `ArgumentException` for any other date. It works in two steps, on two connections:

1. On the service's connection, `ConnectionStrings:<name>`, in a scope of its own as the system principal and in one cross-tenant elevation with reason `partition-maintenance`, recorded as `elevation.started` and `elevation.ended`, it writes the month's checkpoints with `IAuditCheckpoints.WriteAsync`.
2. On the maintenance connection it calls `yaf_drop_month` for `yaf_audit`.

The tables are under forced row-level security, which binds their owner too, so `yaf_drop_month` sets the row-level security bypass inside its body for its own checks, and sets the caller's value back before it returns; a refusal aborts the transaction, which restores it as well. It locks the month of `yaf_audit` and of `yaf_audit_seals`, so no row arrives after the check, and refuses:

- any table other than `yaf_audit`, with `22023`;
- a month that is not before the current one, in UTC by the database's clock, with `22023`;
- a month that does not exist, with `42P01`;
- a month with a row that is not sealed, or a tenant whose last sequence in the month has no checkpoint of that month at or beyond it, with `55000`.

Otherwise it drops the month of `yaf_audit_seals` and the month of `yaf_audit` in the same transaction. The drop is recorded as the security event `audit.partition_dropped` and logged with event 2012. Verification of the tenants of that month then starts from their checkpoints.

**Until M10.** There are no retention periods, no retention job and no legal hold yet. Until they come, in M10, "expired" means any month before the current one: any past month of the audit trail can be dropped once its checkpoints exist, and the checkpoints are the only guard. Months of the event tables cannot be dropped at all: `yaf_drop_month` refuses them. Nothing schedules either method; the app or its operator calls them.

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
13. A context with an audit trail implements `IAuditDbContext`. Its migration partitions `yaf_audit` and `yaf_audit_seals` by month, then puts the four audit tables under row-level security.
14. Take a data class out of the audit trail only with `[NotAudited("reason")]`.
15. Never write, update or delete audit rows, and never grant the runtime role more on the append-only tables, or anything on a month.
16. Create months ahead with `EnsureAheadAsync` before a row needs them, and drop a month only with `DropExpiredAsync`, as the maintenance role.

## Configuration

| Key | Default | What it does |
|---|---|---|
| `ConnectionStrings:<name>` | none | The connection string `AddYafPostgres` reads. Startup fails, naming the key, when it is missing or, outside `Development`, does not set `SSL Mode=VerifyFull` |
| `Paging:MaxLimit` | `200` | The largest page a list query returns. A value that is not a whole number of at least 1 fails startup, naming the key |
| `Audit:SealInterval` | `00:00:05` | How long the sealer waits between two passes. Registered for a context that implements `IAuditDbContext`; a value that is not a positive time span of at most `49.17:02:47` fails startup, naming the key |
| `Audit:SealLagThreshold` | `00:01:00` | How old the oldest unsealed audit row may be before readiness is degraded and `audit.seal_lag` is recorded. Validated as `Audit:SealInterval` |
| `ConnectionStrings:<name>-direct` | none | A connection that bypasses any transaction-mode pooler. For a context that implements `IOutboxDbContext`, the host listens on it for the outbox's wake-up, `NOTIFY yaf_outbox`, and sends it; without it the relay polls every `Outbox:PollInterval`. For the context that `UseJobs` names, the first that implements `IJobsDbContext`, it does the same for the job runners' wake-up, `NOTIFY yaf_jobs`; without it the runners poll every `Jobs:PollInterval`. It also chooses the lock of singleton workers (ADR-0047): with it, a session advisory lock on a connection of its own from this string; without it, a lease row in `yaf_leases`, which needs `AddYafLeaseLock`; an audited context that implements `ILeasesDbContext` registers it itself. A lock the app registers itself stays. Log events `JobsWakeUpMode` and `SingletonLockMode` say at start which mode is active. When it is set, startup fails, naming the key, if outside `Development` it does not set `SSL Mode=VerifyFull` |
| `ConnectionStrings:<name>-maintenance` | none | The maintenance role's connection string, which only `IPartitionMaintenance` reads. Checked at its first call: missing, or outside `Development` without `SSL Mode=VerifyFull`, it throws naming the key |
| `Postgres:Roles:<name>:Maintenance` | none | The name of the maintenance role the migrator grants and checks. Only the migrator reads it; without it the maintenance role gets nothing |

The first four keys are validated when the host starts, so a broken setting stops the service before the first request; the maintenance role's two keys are checked only when they are read, as their rows say. `AddYafDbContext` also binds the section `Persistence`, whose one key, the unsafe switch `Persistence:DisableRowLevelSecurity`, is described under [Turning row-level security off](tenancy.md#turning-row-level-security-off) in the tenancy article. The migrator reads two keys of its own, `ConnectionStrings:<name>-migrator` and `Postgres:Roles:<name>:Runtime`, listed under [Configuration](tenancy.md#configuration) in the tenancy article. The keys of the maintenance role, for the Catalog service, with placeholder values:

```json
{
  "ConnectionStrings": {
    "catalog-maintenance": "Host=db.example.com;Database=catalog;Username=catalog_maintenance;SSL Mode=VerifyFull"
  },
  "Postgres": {
    "Roles": {
      "catalog": { "Runtime": "catalog_runtime", "Maintenance": "catalog_maintenance" }
    }
  }
}
```

The service reads the connection string; the migrator reads the role's name.

## Testing it

- Every data class has a memento round-trip test through the generated class. <xref:YAF.Testing.MementoAssert>`.RoundTrips` snapshots the aggregate into a new data object, restores it, snapshots again and compares. Build the aggregate with a value in every member:

[!code-csharp[](../../samples/conference/tests/Catalog/Api.IntegrationTests/Persistence/SessionDataTests.cs#data-class-test)]

- Test a repository against PostgreSQL, never against an in-memory provider, which is a banned API. The sample's test uses the app of its collection, whose database the app's migrator set up, and `SeedAsync(tenant, actor, seed)` of the factory, which runs the work in a scope of the app with that tenant, as the runtime role (see [Integration tests](testing.md#integration-tests)). It stores through one scope and reads back through a new one. The test saves the context itself, as the unit of work would. Mark the test with the trait `Category=Docker`:

[!code-csharp[](../../samples/conference/tests/Catalog/Api.IntegrationTests/Persistence/SessionRepositoryTests.cs#repository-test)]

- Test the model as `dotnet ef` builds it, through the design-time factory: that every memento member is mapped and that every string has a maximum length. The sample's `CatalogModelTests` does this without a database.
- Test that protected members are stored as ciphertext and round-trip through the repository, as the sample's `SpeakerProtectionTests` does (see [Testing it](data-protection.md#testing-it) in the data protection article).
- Test an update with a stale version: the save, or `UpdateAsync` itself, ends in `ConcurrencyConflictException`.
- Give each test a tenant of its own instead of cleaning data between tests.
- Test the audit trail against PostgreSQL through the factory's `Audit`: `await factory.Audit.SealAsync()` seals the rows committed so far, without waiting for the sealer's interval, and `await factory.Audit.VerifyAsync()` returns whether every tenant's chain verified (see [Integration tests](testing.md#integration-tests)). The sample's `AuditTrailTests` checks that creating and publishing a session writes two rows that seal and verify, that the rows of a new speaker hold only ciphertext, that a row altered as the migrator login, which owns the tables, breaks the chain and records `audit.chain_broken`, and that the runtime role cannot update a row.
- Test the health endpoints against the app's own database: `/health/ready` and `/health/startup` are healthy once the migrator has run. YAF's own tests stop the database and leave a migration pending to see each check fail.
