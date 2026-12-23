# 05 — Persistence (`YAF.Persistence.EfCore`, `.PostgreSql`)

## 1. Model

The domain never sees EF Core. The service's infrastructure implements each memento interface as a plain class (the **data model**); EF Core maps those classes. Repositories translate between aggregates and data model objects with `Snapshot` and `Restore`.

```
Services/Catalog/
├── Infrastructure/                      # project Catalog.Infrastructure
│   ├── Persistence/
│   │   ├── DataModel/SessionData.cs     # [MementoData] partial class : Session.IMemento
│   │   ├── Configuration/SessionDataConfiguration.cs
│   │   ├── Repositories/SessionRepository.cs
│   │   ├── ReadModels/SessionReadModel.cs
│   │   ├── CatalogDbContext.cs          # : YafDbContext
│   │   ├── fields.approved.txt          # logical ids of protected fields (§6)
│   │   └── Migrations/
│   └── InfrastructureModule.cs          # AddCatalogInfrastructure()
└── Migrator/                            # project Catalog.Migrator, a worker that migrates and exits
```

**Data classes are generated.** The developer declares the class and the generator (in `Analyzers`, shipped inside `YAF.Core`) emits its properties from the memento interface, child collections included:

```csharp
[MementoData]
internal sealed partial class SessionData : Session.IMemento;
```

- Base data-model classes: `AggregateData` (id, tenant, version, stamps), `OwnedEntityData` (id, stamps). The generator picks the base from the memento interface. Data classes are named `<Entity>Data`, not "memento", in infrastructure.
- Members that only EF needs (a shadow navigation, a computed column) go in the developer's partial part.
- For a protected member the generator emits the storage shape described in §6.
- `Snapshot` and `Restore` stay hand-written in the aggregate; `MementoAssert.RoundTrips<T>()` checks them against the generated class.

**Typed members.** Memento members may be typed ids, enums, `Enumeration<T>` smart enumerations, value objects, their nullable forms and collections of child mementos, besides primitives. Their mapping lives only in `YAF.Persistence.EfCore`, applied by convention in `ConfigureConventions`; nothing EF-related is generated into a domain project:

| Member type | Mapping |
|---|---|
| Typed id | Generic `TypedIdConverter<TId>` over the static abstract members of `ITypedId<TSelf>` → `uuid` |
| Enum, `Enumeration<T>` | String column; `EnumerationConverter<T>` for smart enumerations |
| Single-value value object shipped in `YAF.Domain` (`Currency`, `EmailAddress`, `Percentage`) | Value converter to its primitive |
| Multi-value value object shipped in `YAF.Domain` (`Money`, `Period`, `DateRange`) | EF complex type, one column per component, each component named |

The convention maps only the value objects `YAF.Domain` ships. An app maps its own value objects in its entity configuration.

> **Amended 2026-11-27**, by the owner's decisions of 2026-11-26 (`specs/0013-thin-slice/plan.md`, decision log; deviation 10, confirmed by the owner on 2026-11-26): the value-object rows name the value objects the convention maps. Recognising an app's own value objects would need a marker interface, a contract `02` does not have. `Money`'s properties are get-only, so EF maps its components only when each is named.

## 2. `YafDbContext`

```csharp
public abstract class YafDbContext(DbContextOptions options, IYafDbContextServices services) : DbContext(options)
```

`IYafDbContextServices` bundles what the context needs (execution context accessor, `TimeProvider`, audit writer, tenant scope) so derived contexts have a two-parameter constructor.

Behaviour is implemented as **interceptors and conventions registered by `AddYafDbContext<T>()`**, not as overrides, so each is testable alone:

| Component | What it does |
|---|---|
| `StampingInterceptor` | On save: `CreatedAt/By`, `ModifiedAt/By` from `TimeProvider` and the execution context (the initiator when there is one, otherwise the actor; `04-application.md` §7); refuses a save without an execution context |
| `TenantInterceptor` | Sets `TenantId` on insert from the context; **refuses** an insert or update whose `TenantId` differs from the context (unless inside a cross-tenant elevation) |
| `VersioningInterceptor` | New `Version` (UUIDv7) for every added or updated aggregate root; original value kept, so the statement is `… WHERE id = @id AND version = @original`; a mismatch becomes `ConcurrencyConflictException`. An aggregate gets its new version on the first flush of a transaction and keeps it for later flushes (§5) |
| `SoftDeleteInterceptor` | Turns `Remove` of an `ISoftDeletableMemento` into an update of `DeletedAt/By` |
| `AuditInterceptor` | §7 |
| `ModelConventions` | Tenant and soft-delete query filters (named filters), `timestamptz` for `DateTimeOffset`, the typed-member mappings of §1, max length required on every string (model validation fails otherwise), `jsonb` for members marked `[JsonColumn]` |
| `TransactionScopeInterceptor` | §4: every command runs in a transaction that carries the tenant settings |

Snake_case names for tables and columns are a convention of `YAF.Persistence.EfCore.PostgreSql`, registered by `AddYafPostgres<TContext>()` (`01-repository-and-packages.md` §2.1).

> **Amended 2026-11-27**, by the owner's decision of 2026-11-27 (`specs/0013-thin-slice/plan.md`, deviation 8; recorded on issue #455): snake_case naming moves from `ModelConventions`, registered by `AddYafDbContext<T>()`, to `YAF.Persistence.EfCore.PostgreSql`, registered by `AddYafPostgres<TContext>()`. This resolves a contradiction between this section and ADR-0010 on one side and the package table of `01` §2.1 on the other, in favour of the package table; ADR-0010 is amended to match.

Field protection (§6) is **not** an interceptor; it runs in the repository base and the read-model helpers.

`OnModelCreating` of a derived context calls `modelBuilder.ApplyYafModel(this)` **last**; a model-validation check fails startup if it was not called.

Framework tables are added by opt-in interfaces on the context, each with a `Configure…` helper and its own migration snippet in the template:

`IOutboxDbContext` (`yaf_outbox`), `IInboxDbContext` (`yaf_inbox`), `IJobsDbContext` (`yaf_jobs`, `yaf_cron_occurrences`), `IIdempotencyDbContext` (`yaf_idempotency`), `IAuditDbContext` (`yaf_audit`, `yaf_audit_seals`, `yaf_audit_checkpoints`, `yaf_audit_anchor`), `IBusinessEventsDbContext` (`yaf_business_events`), `ISecurityEventsDbContext` (`yaf_security_events`), `IProcessDbContext` (`yaf_process_state`), `ISubjectKeysDbContext` (`yaf_subject_keys`), `ILeasesDbContext` (`yaf_leases`, §10).

> **Amended 2026-12-15**, by the owner's answers of 2026-12-15 to Q2 and Q3 (`specs/0032-jobs-cron-processes/plan.md`, "Schema and migration plan"; deviation 2). The four tables of M8, each added by an app's own migration when its context implements the interface:
>
> - `yaf_jobs` as `07-jobs-and-scheduling.md` §1 lists it, with `tenant_id` nullable, `payload` as `jsonb`, `timeout` and `claim_no`, and the two claim indexes and the deduplication index of `07` §1. `IJobsDbContext` shows no `DbSet`; the job stores are the only readers of the table.
> - `yaf_cron_occurrences`: `job_name`, `scheduled_for` (together the key), `status` (`triggered` or `skipped`), `job_id`, `created_at`. No tenant.
> - `yaf_process_state`: `id`, `tenant_id`, `process_type` (the process manager's consumer name, in a column of 200), `correlation_key`, `data` (`jsonb`), `status` (`active` or `completed`), `version`, `created_at`, `updated_at`; unique over `(tenant_id, process_type, correlation_key)`.
> - `yaf_leases`: `name` (the key), `holder`, `expires_at`, `renewed_at`. No tenant.

> **Amended 2026-12-23**, by the owner's answers of 2026-12-23 (`specs/0038-m9-http-breadth/plan.md`, "Schema and migration plan" and decision log):
>
> - `yaf_idempotency` is added by an app's own migration when its context implements `IIdempotencyDbContext` (`YAF.Persistence.EfCore.Idempotency`, registered with `AddYafIdempotency<TContext>()`): `tenant_id` (uuid), `key` (varchar 128), `request_name` (varchar 200), `payload_hash` (bytea; what the hash covers is `04-application.md` §6), `result` (bytea, the success value's JSON, or its ciphertext under the ring `idempotency`; null for a `Result` without a value), `classification` (varchar 40, the highest classification of the result type's members), `protected_key_id` (varchar 100, null when not protected), `created_at`, `expires_at`. Primary key `(tenant_id, key)`; an index on `expires_at` for the purge. No existing table changes.
> - `[JsonColumn]` is `JsonColumnAttribute` of `YAF.Persistence.EfCore`, on a member of a data class; the domain knows nothing of storage.

## 3. Repositories

```csharp
public abstract class AggregateRepository<TAggregate, TId, TData, TMemento>(YafDbContext db, IAggregateTracker tracker)
{
    protected abstract IQueryable<TData> WithChildren(IQueryable<TData> set);   // the Includes
    public ValueTask<TAggregate?> FindAsync(TId id, CancellationToken ct);
    public ValueTask AddAsync(TAggregate aggregate, CancellationToken ct);
    public ValueTask UpdateAsync(TAggregate aggregate, CancellationToken ct);
    public ValueTask RemoveAsync(TAggregate aggregate, CancellationToken ct);
    protected ValueTask<IReadOnlyList<TAggregate>> ListAsync(Specification<TMemento> spec, Page page, CancellationToken ct);
    protected ValueTask<bool> AnyAsync(Specification<TMemento> spec, CancellationToken ct);
}
```

Rules:

- A repository is `internal sealed`, one per aggregate, implementing an interface the application owns. It exposes intention-revealing methods; it never returns `IQueryable` or data classes.
- **Reads for change** load tracked data with children, unprotect it (§6), `Restore` the aggregate, remember the data object for the scope, and register the aggregate with `IAggregateTracker`. A second `FindAsync` for the same id in the scope returns the same aggregate instance.
- **Updates** `Snapshot` onto the remembered data object (or reload it when absent) and protect it (§6). The version in the snapshot must equal the tracked original; otherwise `ConcurrencyConflictException` is thrown before reaching the database.
- **`UpdateAsync` always writes a new version on the root row**, also when only a child changed, so two commands that each add a child to the same aggregate cannot both commit. Child rows have no version column.
- Repositories **do not call `SaveChanges`**. The unit of work flushes (§5). After each flush it copies the version and stamps back into tracked aggregates through `IAggregateStateSync`, a public interface of `YAF.Domain` that `AggregateRoot<…>` implements explicitly. The optimistic check compares with the original version EF tracks, never with the aggregate's own `Version`, so a version forged through the interface fails the save with `core.concurrency.conflict`; analyzer `YAF2011` (warning) reports a call to `SyncVersion` outside the `YAF.Persistence.*` assemblies.
- `AddAsync` and `UpdateAsync` register the aggregate with the tracker, which is how its domain events reach the unit of work.
- **Query handlers** do not use repositories. They use a read-side interface (`ISessionReadModel`) implemented in infrastructure with `AsNoTracking()` projections to response DTOs or read-model rows, paged and bounded in the store. Query filters (tenant, soft delete) apply automatically. A projection that includes a protected column goes through the helpers of §6.
- Specification translation: `SpecificationTranslator.Translate<TMemento, TData>(specification)` rewrites `Expression<Func<TMemento, bool>>` to `Expression<Func<TData, bool>>` by replacing the parameter and mapping interface members to the implementing properties. Typed members translate through their converters, so a specification compares a status with the enumeration value, not a string. A member that is not a mapped column, or is protected (other than an equality test on a `[Searchable]` member, which is rewritten to the hash column), fails with an exception naming the member.
- A client-supplied expected version (`If-Match` or a body field) is compared by the handler: `aggregate.Version.Matches(expected)` else `PreconditionFailed`.

Paging: `Page(int Offset, int Limit)` clamped to `[1, PagingOptions.MaxLimit]` (default 200), or `Cursor(string? After, int Limit)` with opaque, sort-bound cursors. Results are `PagedList<T>(Items, HasMore, NextCursor?, TotalCount?)`; total counts are opt-in. Every list query has a deterministic total ordering (ties broken by id).

> **Amended 2026-11-27**, by the owner's decisions of 2026-11-26 (`specs/0013-thin-slice/plan.md`, decision log Q1; deviations 11 and 12, confirmed by the owner on 2026-11-26, 11 with three conditions). The constructor takes no `IFieldProtector` until M6, which adds field protection to the repository base (`18-build-plan.md` §2). `IAggregateStateSync` is public in `YAF.Domain`, because `InternalsVisibleTo` names only a package's own test project (`01-repository-and-packages.md` §2); the owner's conditions are the check against the tracked original, the forgery test and `YAF2011`. The translator's entry is the static method `Translate`, which needs no translator object.

> **Amended 2026-12-07**, by the plan approved by the owner on 2026-12-07 (`specs/0023-data-protection-audit/plan.md`, deviation 11): the rewrite of an equality on a `[Searchable]` member is done by the overload `SpecificationTranslator.Translate<TMemento, TData>(specification, ILookupHasher lookupHasher)`. It rewrites `x.Email == value` to `x.EmailHash IN (candidates)`, one hash per key of the `lookup` ring (§6). The one-parameter overload cannot reach that ring, so it refuses such an equality with an exception naming the member and the overload with the hasher. The repository base calls the overload with the hasher, so `ListAsync` and `AnyAsync` behave as this section says.

> **Amended 2026-12-23**, by the owner's answers of 2026-12-23 (`specs/0038-m9-http-breadth/plan.md`, decision log): `Cursor` and `SortMap<TRow>` live in `YAF.Persistence.EfCore.Paging`, beside `Page`. `SortMap<TRow>` is a whitelist of sortable members and adds the id as the last key, so the order is total; a read model passes the `Cursor` and the sort to `CursorQueryableExtensions.ToCursorListAsync`. The opaque token holds the last row's sort values and a hash of the sort, so a cursor of another sort or a forged one throws `InvalidCursorException` (`YAF.Application`), which the exception boundary turns into `core.paging.invalid_cursor` (`Validation`, `400`; `04-application.md` §3 row 2). A query handler cannot reference persistence, which is why the exception and the code are `YAF.Application`'s.

## 4. Tenant isolation: two layers

1. **Query filters.** Every `ITenantOwnedMemento` entity gets `WHERE tenant_id = @current OR tenant_id = ANY(@additional)`. With no tenant in the context the filter matches nothing (fail closed). `IgnoreQueryFilters` is banned outside the framework.

   > **Amended 2026-12-04**, by the owner's decisions of 2026-12-01 (`specs/0018-identity-tenancy/plan.md`, decision log Q4; deviation 7): a child entity (`IOwnedEntityMemento`) carries `tenant_id` too, as a shadow property that the tenant interceptor fills on insert, with the same filter and the same policy as its aggregate. The domain and its mementos do not change.
2. **PostgreSQL row-level security.** `AddYafPostgres(o => o.RowLevelSecurity = true)` (default `true`):
   - Migrations generated through `migrationBuilder.EnableYafRowLevelSecurity("table")` add `ALTER TABLE … ENABLE ROW LEVEL SECURITY; FORCE ROW LEVEL SECURITY;` and a policy `USING (tenant_id = ANY ((SELECT string_to_array(current_setting('yaf.tenant_ids', true), ',')::uuid[])) OR (SELECT current_setting('yaf.bypass_rls', true)) = 'on')` with the same `WITH CHECK`. The settings are read through scalar sub-selects so the planner evaluates them once per statement, not per row.

     > **Amended 2026-12-04**, by the owner's decisions of 2026-12-01 (`specs/0018-identity-tenancy/plan.md`, decision log; deviation 2, confirmed by the owner on 2026-12-01): PostgreSQL reads `= ANY ((SELECT …))` as a comparison with the rows of a sub-query and refuses the policy as written. A cast around the sub-select makes it an array: `USING (tenant_id = ANY ((SELECT string_to_array(current_setting('yaf.tenant_ids', true), ',')::uuid[])::uuid[]) OR (SELECT current_setting('yaf.bypass_rls', true)) = 'on')`. Same meaning, same sub-selects.
   - **`YafDbContext` never executes a command outside a transaction.** Commands run in the unit of work's transaction (§5); each query request runs in one `READ ONLY` transaction opened by `QueryTransactionMiddleware` (`04-application.md` §3), which enforces "queries do not write" in every environment; where neither is active (an asynchronous validation rule before the unit of work) `TransactionScopeInterceptor` opens a short `READ ONLY` transaction for that command.
   - `TransactionScopeInterceptor` sends `SELECT set_config('yaf.tenant_ids', @ids, true), set_config('yaf.bypass_rls', @bypass, true)` **in the same batch as the first command of every transaction**: the settings are transaction-local, so pooled connections cannot leak a tenant, and there is no extra round trip.

     > **Amended 2026-12-04**, by the owner's decisions of 2026-12-01 (`specs/0018-identity-tenancy/plan.md`, decision log; deviation 3, confirmed by the owner on 2026-12-01; ADR-0036): when the first command of a transaction is a `SaveChanges` batch, the settings are sent as a command of their own in that transaction before it, since the provider reads the rows affected by position and a statement in front breaks every save. Every other transaction, and every command outside one, has them in the first command's batch.
   - `yaf.bypass_rls` is set only inside a cross-tenant elevation (`04-application.md` §7).
   - A test helper (`RowLevelSecurityAssert.AllTenantTablesProtected(db)`) queries `pg_class`/`pg_policies` and fails for a tenant-owned table without the policy; the service template includes it.

   > **Amended 2026-12-04**, by the owner's decisions of 2026-12-01 (`specs/0018-identity-tenancy/plan.md`, decision log Q6): M4 builds no option `RowLevelSecurity`, so row-level security is always on. The switch `RowLevelSecurity = false` comes with M5, since a switch that weakens a control needs the unsafe-options registry of `09-security.md` §9.

   > **Amended 2026-12-05**, by the owner's decisions of 2026-12-05 (`specs/0020-configuration-observability/plan.md`, decision log Q5): the switch is `Persistence:DisableRowLevelSecurity` (`PersistenceOptions.DisableRowLevelSecurity`), `false` by default, an unsafe option (`09-security.md` §9), in place of `RowLevelSecurity = true`. When `true`, the migrator's isolation check reports tenant tables without a policy as warnings instead of refusing to finish. Nothing else changes: the tenant settings are still sent, `yaf.bypass_rls` stays limited to cross-tenant elevation, so existing policies keep filtering, and the query filters of item 1 stay.
3. **Database roles**, created and granted by the template's migrator:

   | Role | Used by | Rights |
   |---|---|---|
   | **migrator** | The migrator worker | Owns the schema (DDL) |
   | **runtime** | The service | DML only; not the table owner; no `BYPASSRLS`; `INSERT` and `SELECT` only on the append-only tables (`yaf_audit`, `yaf_audit_seals`, `yaf_audit_checkpoints`, `yaf_security_events`, `yaf_business_events`) |
   | **maintenance** | The retention job only (§7, `11-privacy-and-compliance.md` §4) | Creates future partitions of the append-only tables and drops expired ones; no DML on business tables |

   > **Amended 2026-12-04**, by the owner's decisions of 2026-12-01 (`specs/0018-identity-tenancy/plan.md`, decision log Q3; deviation 6): the migrator creates no role, since creating a login needs a password. It grants to the runtime role named by `Postgres:Roles:<name>:Runtime` and refuses to finish when that role is missing, is a superuser, has `BYPASSRLS` or owns a table. The platform creates the logins: the test host now, the AppHost in M13. M4 builds the migrator and runtime roles; the maintenance role comes with M6.

   > **Amended 2026-12-07**, by the owner's decisions of 2026-12-07 (`specs/0023-data-protection-audit/plan.md`, decision log Q6; deviation 5): creating or dropping a partition needs ownership of its parent table, so the maintenance role gets its rights through two functions and nothing else. The migrator installs `yaf_create_month(regclass, date)` and `yaf_drop_month(regclass, date)`, both `SECURITY DEFINER`, owned by the migrator role, with a fixed `search_path` and `EXECUTE` revoked from `PUBLIC`. The first creates a month of an append-only table. The second drops an expired month only after its checkpoints (§7). The migrator grants the maintenance role named by `Postgres:Roles:<name>:Maintenance` `CONNECT`, `USAGE` on the schema and `EXECUTE` on the two functions. It refuses to finish when that role is a superuser, has `BYPASSRLS`, owns a table or has any privilege on a business table.

**Framework tables.** `yaf_outbox`, `yaf_inbox`, `yaf_jobs` and `yaf_idempotency` carry `tenant_id` and are under row-level security like any tenant table. The outbox relay and the job runner read them across tenants under the system principal with a standing elevation, recorded once when the worker starts (`elevation.started`, reason `outbox-relay` / `job-runner`), not per row. Outbox and job payloads that contain classified members are encrypted at rest with the key ring of purpose `messaging` and removed after their retention (`11` §4).

> **Amended 2026-12-15**, by the owner's answers of 2026-12-15 to Q2 and the owner's decision of 2026-12-15 on the policy of `yaf_jobs` (`specs/0032-jobs-cron-processes/plan.md`, decision log; deviation 2; ADR-0047). `yaf_jobs` has a nullable `tenant_id` (`07-jobs-and-scheduling.md` §1) and cannot carry the tenant filter of item 1. Its row is marked `[SharedAcrossTenants]`, and the job stores, its only readers, name the context's tenants (`tenant_id = ANY(...)`) in every statement outside an elevation; with `Persistence:DisableRowLevelSecurity` that predicate is the one layer left. The policy `yaf_tenant` is unchanged: the app applies it to `yaf_jobs` with `EnableYafRowLevelSecurity("yaf_jobs")` in its own migration. The migrator does not verify this table's policy, since its isolation check and `RowLevelSecurityAssert` read tenant-owned tables only. `yaf_cron_occurrences` and `yaf_leases` carry no tenant and are marked `[SharedAcrossTenants]`; `yaf_process_state` is tenant-owned, with filter, stamping and policy.

> **Amended 2026-12-23**, by the owner's answers of 2026-12-23 (`specs/0038-m9-http-breadth/plan.md`, "Schema and migration plan"; decision log): `IdempotencyRow` (`yaf_idempotency`) is tenant-owned, with filter, stamping and the policy `yaf_tenant`; the app's migration calls `EnableYafRowLevelSecurity("yaf_idempotency")`. The purge `yaf.idempotency.purge` deletes rows whose `expires_at` has passed, across tenants, inside an elevation of reason `idempotency-purge`, as `yaf.jobs.purge` does (`18-build-plan.md` §2).

**What row-level security protects against.** A bug in application code: a missing filter, a raw query, a wrong context. It does **not** protect against arbitrary SQL executed as the runtime role, because that SQL could set `yaf.tenant_ids` or `yaf.bypass_rls` itself. SQL injection is prevented by other controls (parameterised access only, `09-security.md` §7); the docs state this boundary.

Tenant-less entities (reference data) implement no tenant interface and must be marked `[SharedAcrossTenants("reason")]`; an architecture test lists them for review.

> **Amended 2026-12-08**, by the owner's decisions of 2026-12-08 (`specs/0024-m6-maintenance/plan.md`, decision log Q7 (a); deviation 2): the review list shows "protected data" next to the reason of a class marked `[SharedAcrossTenants("reason", ProtectedData = true)]` (§6).

## 5. Unit of work

`EfUnitOfWork<TDbContext>` implements `IUnitOfWork` as specified in `04-application.md` §6, inside `Database.CreateExecutionStrategy()`. Within one transaction:

1. run the handler;
2. `SaveChanges` (flush);
3. dispatch the domain events collected from tracked aggregates;
4. repeat 2–3 until no events remain (depth limit 10, then failure);
5. commit.

Because every round is flushed before its events are dispatched, an event handler's queries see the pending changes, and a constraint violation surfaces next to the code that caused it. Nothing becomes visible to other transactions before the commit. The idempotency record (`yaf_idempotency`) is claimed and its result stored inside this transaction (`04` §3).

On a transient retry it clears the change tracker and the aggregate tracker before re-running. One `DbContext` per scope; a service with two contexts designates one as the unit-of-work context and the framework tables live there.

Isolation level: read committed. Aggregates are protected by the optimistic version of their root (§3); framework queues by row locks.

## 6. Field protection (encryption at rest)

Driven by classification on the **memento interface** members:

| Classification | Default treatment at rest |
|---|---|
| `[SecretData]` | Encrypted with the service key ring |
| `[SensitivePersonalData]` | Encrypted with the **data subject's key** when the type is `IDataSubjectOwnedMemento`, else the key ring |
| `[PersonalData]` | Encrypted: with the data subject's key on an `IDataSubjectOwnedMemento`, with the key ring on a type marked `[NoDataSubject]`. Opt-out per member with `[StoredInClear("reason")]` (below) |
| `[InternalData]`, `[PublicData]` | Clear |

**Where it happens: the YAF mapping layer.** Protection uses no EF interceptor and no value converter, because encryption needs the row's context and an asynchronous key lookup.

- For a protected member `Email` the generated data class (§1) has:
  - `EmailProtected` — mapped column `email_protected`, the ciphertext;
  - `EmailHash` — mapped column `email_hash`, only when the member is `[Searchable]`;
  - `Email` — **unmapped** clear property that implements the memento member.
- The repository base calls `IFieldProtector.ProtectAsync(dataObjects)` before the data reaches the change tracker's save and `IFieldProtector.UnprotectAsync(dataObjects)` after a load. Both work on the whole loaded graph in one batch: the reader is closed first, then the needed subject keys are resolved asynchronously in one lookup.
- **Read models.** A read-model row type marks a protected column `[Protected]` and is materialised through the YAF query helpers `ToUnprotectedListAsync()` / `FirstOrDefaultUnprotectedAsync()`, which run the query and then unprotect the rows in one batch. Analyzer `YAF5001` (error) flags a query that projects a protected column and materialises it without a helper.
- Sorting, range filters and substring search on a protected member are not possible in the store (§3, specification translation).

**Format.** `yaf1:<key-id>:<base64url(nonce ‖ ciphertext ‖ tag)>`, AES-256-GCM, 12-byte random nonce, 16-byte tag, associated data = `logical field id ‖ row id ‖ tenant id` (a ciphertext copied to another row, field or tenant fails to decrypt).

**Logical field ids.** The field id defaults to `<memento type>.<member>` at the member's first declaration and is recorded in `fields.approved.txt` (an approval test, like the error catalogue). Table and column names are not part of the associated data, so a rename migration does not affect stored values. When the memento type or the member is renamed, the recorded id is kept by pinning it with `[FieldId("…")]`; the approval test fails on an id that disappeared without a pin.

> **Amended 2026-12-07**, by the plan approved by the owner on 2026-12-07 (`specs/0023-data-protection-audit/plan.md`, deviation 7): `fields.approved.txt` sits next to its approval test, as `errors.approved.txt` does (`15-testing.md` §3.1), not in the infrastructure project's `Persistence/` folder shown in §1.

> **Amended 2026-12-08**, by the owner's decisions of 2026-12-08 (`specs/0025-m6-followups/plan.md`, decision log Q1 (a); deviations 1 and 2):
>
> - A logical field id is unique within a service, also when it is pinned with `[FieldId("…")]`: no two protected members of the service share an id, since the field id tells fields apart in the associated data. The approval test fails on a repeated id, naming the id and the classes that use it. The note of 2026-12-08 on protected rows shared across tenants (below) reads "unique per class" in this sense.
> - Every class with protected fields in an aggregate's graph (its owned and child data classes, transitively) declares `[SharedAcrossTenants("reason", ProtectedData = true)]` exactly when the aggregate's data class does. Otherwise the host refuses to start, naming the aggregate's data class and each class that disagrees. A declaring child of a tenant-owned aggregate drops its declaration; a shared aggregate over a declaring child declares it too. A tenant-owned class with protected fields (an `ITenantOwnedMemento`) under a declaring aggregate has its protected fields moved out of that graph, or the aggregate's declaration is dropped; it is never declared shared.

**Searchable members.** `[Searchable]` adds the companion column `<name>_hash` holding HMAC-SHA-256 of the normalised value under a dedicated lookup key, so equality lookups work without storing clear text. The member itself is still encrypted. Hash columns are cleared on erasure (`11` §5).

**Stored in clear by decision.** `[StoredInClear("reason")]` on a `[PersonalData]` member keeps it as an ordinary column, for the cases that need sorting or prefix search (a participant list ordered by surname). The reason appears in the generated data inventory (`11` §6). Analyzer `YAF2008` (error) refuses it on `[SensitivePersonalData]` and `[SecretData]`. Such members are erased by overwrite through the generated eraser, not by crypto-shredding, and they are not protected in backups.

**Keys.**

- Key ring (`IKeyRing`, in `YAF.Infrastructure`): keys by id from `IKeyProvider` (configuration/secret store; AWS KMS and Azure Key Vault in a later release); one current key; any key in the ring decrypts; unknown key id or bad tag throws and raises a security event. Startup fails without a current 256-bit key outside Development; in Development a random per-run key is used only when `Encryption:AllowEphemeralKey` is true.

  > **Amended 2026-12-09**, by the owner's answer of 2026-12-09 to Q8 (`specs/0027-messaging-core/plan.md`, decision log; deviation 2; ADR-0043): `YAF.Cryptography.AwsKms` comes after 1.0 (`18-build-plan.md` §6).

- **Rotation**: add key (deploy 1) → make current (deploy 2) → `ReEncryptionJob` rewrites values whose prefix is not the current key id, in batches with guarded updates, and reports the remaining count as a metric and log line → remove old key when zero (deploy 3).
- **Per-subject keys** (`yaf_subject_keys`: subject id, tenant id, wrapped data key, created, destroyed-at): a data key per data subject, wrapped by the key ring (envelope encryption). Destroying it is the crypto-shredding step of erasure (`11-privacy-and-compliance.md` §5). Reading a value whose subject key was destroyed yields the member's default and a flag on the restored aggregate (`IsErased`).
- Unwrapped subject keys are cached in memory for a short time (`Encryption:SubjectKeyCacheSeconds`, default 60) and the entry is evicted when the key is destroyed (in the destroying instance at once, in the others through the `privacy.subject-erased.v1` event and at the latest when the entry expires).
- A column that held clear text before being classified is read as stored and encrypted on its next save; `ReEncryptionJob` also sweeps those.

> **Amended 2026-12-07**, by the owner's decisions of 2026-12-07 (`specs/0023-data-protection-audit/plan.md`, decision log Q7 and Q8; deviations 1 and 3):
>
> - `IKeyRing` and `IKeyProvider` are declared in `YAF.Application`, with the other ports of `04-application.md` §10, so that `YAF.Http` can use the `api-key-pepper` ring without a reference to `YAF.Infrastructure`. The implementation stays in `YAF.Infrastructure` (`09-security.md` §6).
> - `yaf_subject_keys` also has an `id`. A value encrypted with a subject key carries the key id `s.` followed by that key's `id` as 32 lower-case hexadecimal digits, which no key id of a ring can be. A value under a destroyed subject key therefore reads as erased, not as a decryption failure, also after the subject returns with a new key.
> - A lookup hash is stored as `<key id>:<base64url(HMAC-SHA-256)>`. An equality lookup compares with the hashes under every key of the `lookup` ring, so that ring can rotate without an outage.

> **Amended 2026-12-08**, by the owner's decisions of 2026-12-08 (`specs/0024-m6-maintenance/plan.md`, decision log Q3 and Q7 (a); deviation 2): protected rows shared across tenants. A data class marked `[SharedAcrossTenants]` that holds protected data fails the start, naming the class, unless the class declares it: `[SharedAcrossTenants("reason", ProtectedData = true)]`. The declaration is a design choice of the model, for data every tenant shares (exchange rates cached from another service), not an unsafe option (`09-security.md` §9).
>
> - Such a class may hold key-ring fields only: `[SecretData]` and the personal data of a `[NoDataSubject]` memento. A field that needs a data subject's key is refused even with the declaration.
> - Its values are sealed under the `encryption` ring with the empty tenant id (16 zero bytes) in place of the tenant id of the associated data: `logical field id ‖ row id ‖ 16 zero bytes`. The format of the associated data and the `yaf1` suite are unchanged (ADR-0011); only the tenant part holds the empty id, as a fixed filler. No tenant id is reserved. The logical field id is unique per class (see "Logical field ids" above), so it keeps shared values and tenant-owned values apart in both directions: a value sealed in a shared class never opens as a field of a tenant-owned class, and the reverse. The values rotate with the ring through `ReEncryptionJob`.
> - Its rows belong to no data subject and have no subject key, so no subject erasure applies (`11-privacy-and-compliance.md` §5) and nothing is crypto-shredded. No eraser exists for them. Their personal data leaves only through the class's `[Retention]` purge (`11-privacy-and-compliance.md` §4). That purge may use `RetentionAction.Delete` or `RetentionAction.Anonymise` only; `RetentionAction.Shred` is refused at start, since the class has no subject key.
> - The `[SharedAcrossTenants]` review list of §4 shows the declaration next to the class's reason.

## 7. Audit trail

- Aggregate data classes (`AggregateData`) and their owned children are audited by default (opt out with `[NotAudited("reason")]`); any other entity opts in with `[Audited]`. An audited entity gets one row per insert, update and delete in `yaf_audit`, written **in the same transaction** as the change, so no change is ever unaudited. Writing the row takes no lock.
- Row: `id` (UUIDv7), `tenant_id`, `occurred_at`, `actor`, `initiator`, `origin`, `correlation_id`, `trace_id`, `entity`, `entity_id`, `operation`, `changes` (`jsonb`: member → `{old, new}`). It has no chain fields.
- Values in `changes` follow classification: `[SecretData]` never recorded (member name only); personal and sensitive members recorded **encrypted with the subject key** (so shredding erases them from the audit trail too); other values in clear.
- **Hash chain per tenant, sealed asynchronously.** A singleton `AuditChainSealer` links committed rows per tenant in commit-safe order: it takes only rows that lie below the snapshot of the oldest running transaction, so a row committed late cannot land before an already sealed one. For each row it appends to `yaf_audit_seals` (`audit_id`, `tenant_id`, `sequence`, `prev_hash`, `hash`), with `hash = SHA-256(prev_hash ‖ canonical JSON of the audit row)`. Nothing is updated in place. The chain covers ciphertext, so shredding does not break verification.
- **Unsealed window.** Between commit and sealing (normally seconds) a row is stored but not yet chained. `Audit:SealLagThreshold` (default 1 minute) bounds what is acceptable: the verifier reports unsealed rows older than it, the gauge `yaf.audit.unsealed` shows the backlog, and readiness is degraded while it is exceeded.
- `AuditChainVerificationJob` (cron) re-computes chains incrementally from the latest checkpoint, emits `audit.chain_broken` as a critical security event on a mismatch or on a sealed row missing from `yaf_audit`, and writes the latest head per tenant to `IAuditAnchor` (default: `yaf_audit_anchor` table plus a structured log line; adapters may write to object storage with object lock). The trail is tamper-**evident**, and only as strong as the anchor is out of reach of whoever can alter the tables.
- **Retention by partition.** `yaf_audit`, `yaf_audit_seals`, `yaf_security_events` and `yaf_business_events` are range-partitioned by month. The retention job, connecting as the **maintenance** role, creates future partitions and drops expired ones; there is no row-level delete on these tables for any role. Before a partition of the audit tables is dropped, the sealer writes a signed **checkpoint** per tenant to `yaf_audit_checkpoints` (tenant, last sequence, last hash, row count, signature under the key ring of purpose `audit`), which is anchored externally and becomes the start of the chain for verification. A legal hold on a tenant or subject blocks the drop of the partitions that contain its rows.
- The runtime role has `INSERT` and `SELECT` only on these tables (§4).
- **Read audit** is opt-in per query: `[AuditRead]` on a query request records who read which subject's data (needed to answer "whose data did identity X access"). It is written by the query middleware in a transaction of its own after the read-only one.

> **Amended 2026-12-07**, by the owner's decisions of 2026-12-07 (`specs/0023-data-protection-audit/plan.md`, decision log Q7 and Q9; deviation 3):
>
> - The audit row also has `xact_id` (`bigint`), the id of the transaction that wrote it, filled by the column's default `pg_current_xact_id()::text::bigint`. The sealer takes, under an advisory transaction lock, only rows with `xact_id` below `pg_snapshot_xmin(pg_current_snapshot())::text::bigint`, ordered by `(xact_id, id)`. Both functions return `xid8`, which PostgreSQL gives no documented ordering and Npgsql does not map, so the default and the bound are both cast to `bigint`. That is the commit-safe order above, and the write path still takes no lock (`18-build-plan.md` §4).
> - `yaf_audit_seals` also has `occurred_at`, copied from the audited row, as its partition column, with the key `(audit_id, occurred_at)`. A seal so lands in the month of its audit row, and a month of `yaf_audit` is dropped together with the same month of `yaf_audit_seals`.
> - Auditing applies to a context that implements `IAuditDbContext` (§2). There every aggregate and its children are audited unless marked `[NotAudited("reason")]`; a context without it audits nothing. The template and the sample implement it.

> **Amended 2026-12-17**, by the owner's answer of 2026-12-17 to Q1, option (a) (`specs/0033-m8-sample-flow/plan.md`, decision log; deviation 3). The singleton sealer above is the singleton worker `yaf.audit-sealer` of `07-jobs-and-scheduling.md` §4: it seals on the one instance that holds the lock, in one run for as long as it holds it, with one scope and one standing elevation. That the backlog is measured on one instance only is new: only the holder measures the unsealed rows, so `yaf.audit.unsealed`, `yaf.audit.seal.lag` and the readiness check `yaf.audit.<context>` report the backlog on the holder and none elsewhere. The security event `audit.seal_lag` also comes from the holder.

## 8. Business events and security events

Two append-only stores written through the unit of work (or immediately, for security events raised outside one):

- `yaf_business_events`: `code` (`registration.confirmed`), subject id, data bag (classified values redacted), context. For analytics and timelines. A no-op recorder can be registered instead.
- `yaf_security_events`: taxonomy in `09-security.md` §8. Also emitted as structured logs and metrics, and to `ISecurityEventSink` implementations.

Both are partitioned and purged as described in §7.

> **Amended 2026-12-07**, by the owner's decisions of 2026-12-07 (`specs/0023-data-protection-audit/plan.md`, decision log Q4; deviation 4): security events are not written through the unit of work. Each goes through a bounded queue to a hosted writer that inserts it in a transaction of its own, within about a second, so the evidence of a refused or rolled-back save survives it. The log, the metric and the other sinks get every event at once, as before.

## 9. Migrations

- Ordinary EF Core migrations in the infrastructure project, created with `dotnet ef`. CI runs `dotnet ef migrations has-pending-model-changes` for every sample and template context.
- Applied by a **separate migrator worker** (`MigratorWorker<TDbContext>`): takes a PostgreSQL advisory lock, creates the database if missing (bounded retry with backoff), migrates, applies role grants and RLS checks, creates the current and next partitions of the partitioned tables, runs idempotent seeders, stops the host with exit code 0, or non-zero on failure. Services never migrate at startup and their readiness check fails while migrations are pending.
- Expand/contract: a release's migrations must be compatible with the previous release's code. Destructive steps go in a later release. `EnsureCreated` is banned.
- Renaming a table or a column that holds protected values needs no data step (§6, logical field ids).
- Under `AddYafPostgres`, EF Core's migration history table is `__ef_migrations_history`, with columns `migration_id` and `product_version`. Changing the name is a breaking change.

> **Amended 2026-12-01**, by the owner's decisions of 2026-12-01 (`specs/0016-m3-maintenance/plan.md`, decision log): the name of the migration history table.

## 10. Other store facilities

- `[JsonColumn]` members: camelCase JSON in `jsonb` with a value comparer that detects in-place changes.
- `IDistributedLock` for singleton work: a session advisory lock on a session-mode connection, otherwise a lease row in `yaf_leases` (holder, expires-at, renewed by heartbeat).
- **Connection pooling.** `LISTEN/NOTIFY` and session advisory locks need a session-mode connection. When the app's main connection string goes through a transaction-mode pooler (PgBouncer, RDS Proxy), the outbox relay, the job runner and the singleton workers use a separate direct connection string, `ConnectionStrings:<name>-direct`. Without it they fall back to polling instead of notifications and to `yaf_leases` instead of advisory locks; a startup log line says which mode is active. Everything else the framework does is transaction-scoped and works through such a pooler.
- Connection: `AddYafPostgres<TDbContext>("connection-name")` with retry-on-failure, command timeout, `Include Error Detail` off outside Development, TLS required outside Development (`SslMode=VerifyFull`; startup check).
- An in-memory provider is not supported for tests; integration tests use PostgreSQL in a container.

> **Amended 2026-12-12**, by the owner's answers of 2026-12-12 to Q7 and Q8 (`specs/0028-messaging-rabbitmq/plan.md`, decision log; ADR-0046; deviations 1 and 6):
>
> - The outbox relay listens only on `ConnectionStrings:<name>-direct`, whether or not the main connection goes through a pooler, which cannot be detected from a connection string. Without it the relay polls, and its startup log line says so. The notification after a commit is sent on a short-lived connection from the direct connection string. Outside Development the direct connection string needs `SslMode=VerifyFull`, as the main one does (`06-messaging.md` §3.1). ADR-0046 supersedes ADR-0012 decision 4 in part: the connection the relay listens on.
> - `IDistributedLock`, the lease rows of `yaf_leases` and the lease fallback come with `ISingletonWorker` in M8 (`07-jobs-and-scheduling.md` §4): no loop of M7 needs a session lock. M7 builds the relay's part of "Connection pooling".

> **Amended 2026-12-15**, by the owner's answers of 2026-12-15 to Q3 and Q6 (`specs/0032-jobs-cron-processes/plan.md`, decision log; deviations 3 and 7; ADR-0047, which supersedes ADR-0013 in part): as the relay does, the job runners listen for `NOTIFY yaf_jobs`, and a singleton worker takes its session advisory lock, only on `ConnectionStrings:<name>-direct`, whether or not a pooler is in front of the main connection. Without it the runners poll and the lock is a lease row in `yaf_leases`; a startup log line says which mode is active. The audit sealer moves under `ISingletonWorker` with plan 0033 (`07-jobs-and-scheduling.md` §4).

> **Amended 2026-12-17**, by the owner's answer of 2026-12-17 to Q1, option (a) (`specs/0033-m8-sample-flow/plan.md`, decision log; deviation 3). The audit sealer is the singleton worker `yaf.audit-sealer` and takes its lock as any singleton worker does. An audited host needs `ConnectionStrings:<name>-direct`, for the session advisory lock, or an audited context that implements `ILeasesDbContext`, for which the audit registration registers the lease lock itself; with neither it fails its start, naming the context and both remedies. A migrator host seals nothing and is not checked.

## 11. Acceptance criteria

Integration tests on PostgreSQL (Testcontainers), each named after the rule it proves:

- Data model: the generated data class implements every memento member; typed ids, enumerations and value objects round-trip; a specification over a typed member translates to SQL.
- Tenant: filter hides other tenants; with no tenant nothing is returned; a raw SQL query through the runtime role without the setting returns nothing (RLS); insert with a foreign tenant id is refused; elevation widens and is audited; two concurrent requests on one pooled connection never see each other's tenant; framework tables are under RLS; the settings travel in the first command's batch (one round trip).

  > **Amended 2026-12-04**, by the owner's decisions of 2026-12-01 (`specs/0018-identity-tenancy/plan.md`, decision log; deviation 3; ADR-0036): the round-trip item reads as T35 tests it. A query in a transaction sends one command, with the settings in front; a transaction that starts with a save sends two, the settings first (§4).
- Transactions: a write attempted in a query request fails in every environment; a database rule in a validator runs in a read-only transaction with the tenant set.
- Concurrency: stale aggregate version → conflict; two concurrent commands that each change only a child of the same aggregate → one conflict.
- Field protection: stored value is ciphertext with the key id, the clear property is not a column; associated-data mismatch fails; a table and column rename leaves values readable; a removed field id without a pin fails the approval test; rotation over three "deploys" keeps every value readable and ends at zero; `[Searchable]` lookup finds the row; a read model returns clear values through the helper; destroyed subject key yields erased values, also in an instance that had the key cached; a `[StoredInClear]` member is a plain column and is listed in the inventory.
- Audit: insert/update/delete rows; secrets absent; rows are sealed in commit order under concurrent writers; chain verifies; a manually altered or removed row is detected; unsealed rows past the threshold are reported; runtime role cannot update or delete audit rows; an expired partition is dropped by the maintenance role only after a checkpoint, and verification continues from it; a legal hold blocks the drop.
- Unit of work: an event handler's query sees the change that raised the event; failed result and failed domain event handler roll everything back; transient failure retry does not duplicate rows; an aggregate flushed twice in one transaction has one new version.
- Specification translation including `And`/`Or`/`Not`, an unmapped member and a protected member.
- Migrator: concurrent starts apply migrations once; pending migrations fail readiness.
- Pooling: with a transaction-mode pooler and no direct connection string, the relay and singleton workers run on polling and leases.

  > **Amended 2026-12-12**, by the owner's answers of 2026-12-12 to Q7 and Q8 (`specs/0028-messaging-rabbitmq/plan.md`, decision log; deviations 1 and 6): the relay's part of this item is M7's. The relay's mode depends only on whether `ConnectionStrings:<name>-direct` is set (ADR-0046, which supersedes ADR-0012 decision 4 in part), so it is proved without a pooler: without the direct connection the relay polls and says so; with it a notification wakes another instance. The singleton workers' part, with leases, comes with `ISingletonWorker` in M8.

  > **Amended 2026-12-15**, by the owner's answers of 2026-12-15 to Q3 and Q6 (`specs/0032-jobs-cron-processes/plan.md`, decision log; deviations 3 and 7): the singleton workers' part is proved as the relay's is, without a pooler: without `ConnectionStrings:<name>-direct` the lock is a lease row, with it a session advisory lock (`07-jobs-and-scheduling.md` §5). The audit sealer's part comes with plan 0033.
