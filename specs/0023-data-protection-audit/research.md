# 0023 — Data protection and audit (M6): research

What the plan relies on outside this repository, checked on 2026-12-07 against the versions this repository pins (`Directory.Packages.props` at 23b8b06: SDK 11.0.100, EF Core 11.0.0, `Npgsql.EntityFrameworkCore.PostgreSQL` 11.0.0, the PostgreSQL image `postgres:19` of `YafPostgreSqlFixture`). Where a fact could not be confirmed from a primary source, the section says so and names the first test that settles it (§6). AGENTS.md rule 10: no third-party API is planned from memory.

## 1. Cryptography in the .NET 11 base class library

Source: [AesGcm class, .NET 11 reference](https://learn.microsoft.com/en-us/dotnet/api/system.security.cryptography.aesgcm?view=net-11.0) (page updated 2026-09-02, default moniker `net-11.0`).

- `System.Security.Cryptography.AesGcm` is in the shared framework (`System.Security.Cryptography.dll`); no package. Constructors `AesGcm(byte[] key, int tagSizeInBytes)` and `AesGcm(ReadOnlySpan<byte> key, int tagSizeInBytes)`; the constructors without a tag size are **obsolete** from .NET 8 on, so the suite passes 16 explicitly.
- `Encrypt(ReadOnlySpan<byte> nonce, ReadOnlySpan<byte> plaintext, Span<byte> ciphertext, Span<byte> tag, ReadOnlySpan<byte> associatedData)` and the matching `Decrypt(nonce, ciphertext, tag, plaintext, associatedData)`; static `IsSupported`, `NonceByteSizes`, `TagByteSizes`. The class is `IDisposable` and unsupported on browser, iOS and tvOS, none of which YAF targets.
- A tag that does not verify throws `AuthenticationTagMismatchException`, a `CryptographicException` (from .NET 8). The suite catches `CryptographicException` so that either form fails closed; T9's test `Open_TamperedTag_Throws` proves the type it sees.
- `HMACSHA256.HashData(ReadOnlySpan<byte> key, ReadOnlySpan<byte> source)` (static, from .NET 6), `CryptographicOperations.FixedTimeEquals` and `CryptographicOperations.ZeroMemory`, `RandomNumberGenerator.Fill` and `RandomNumberGenerator.GetBytes`: all in the shared framework. `BannedSymbols.txt` already bans MD5, SHA-1, DES, 3DES, RC2 and ECB; nothing in M6 needs them.

Consequence: field encryption, key wrapping, lookup hashes, API key hashing and checkpoint signatures need **no new package** (ADR-0003). The plan declares no dependency.

## 2. PostgreSQL 19

Sources: [CREATE TABLE](https://www.postgresql.org/docs/current/sql-createtable.html), [Table partitioning](https://www.postgresql.org/docs/current/ddl-partitioning.html), [DROP TABLE](https://www.postgresql.org/docs/current/sql-droptable.html), [System information functions](https://www.postgresql.org/docs/current/functions-info.html), [Object identifier types](https://www.postgresql.org/docs/current/datatype-oid.html), all "PostgreSQL 19.0 Documentation" (`/docs/current/` points to 19 on 2026-12-07).

**Partitions.**

- "To create a unique or primary key constraint on a partitioned table, the partition keys must not include any expressions or function calls and the constraint's columns must include all of the partition key columns." So the primary key of each monthly-partitioned table is `(id, <partition column>)`, and the model says so.
- "Inserting data into the parent table that does not map to one of the existing partitions will cause an error; an appropriate partition must be added manually." Hence the migrator creates the current and the next month (`05` §9) and the maintenance service creates months ahead (T49). A `DEFAULT` partition is not used: attaching a month later would scan it under an `ACCESS EXCLUSIVE` lock.
- Removing old data: "The simplest option for removing old data is to drop the partition that is no longer necessary … requires taking an `ACCESS EXCLUSIVE` lock on the parent table." `DETACH PARTITION … CONCURRENTLY` takes a weaker lock, with restrictions. T49 drops a whole month; it runs rarely and briefly.
- Creating a partition with `PARTITION OF` takes an `ACCESS EXCLUSIVE` lock on the parent too.

**Who may create and drop a partition.** "Only the table owner, the schema owner, and superuser can drop a table" (DROP TABLE). The CREATE TABLE page states no ownership rule for `PARTITION OF`; the PostgreSQL mailing lists answer that creating a partition needs ownership of the parent table, or membership in the owning role ([pgsql-novice, 2020](https://www.postgresql.org/message-id/092337ddb6c1320edd7ab512bac807f5c0ea259b.camel%40cybertec.at); [pgsql-general, 2021](https://postgrespro.com/list/thread-id/2529064)). A role that is neither owner nor superuser therefore cannot create or drop months by plain DDL. The plan's answer (Q6): two `SECURITY DEFINER` functions owned by the migrator role, which owns the schema (`05` §4), and `EXECUTE` on them is the maintenance role's only right. The function runs with its owner's rights, checks its arguments (a month of a known append-only table; for a drop, a month that is past and covered by checkpoints) and sets `search_path`, as the PostgreSQL guidance for `SECURITY DEFINER` functions asks ([CREATE FUNCTION, "Writing SECURITY DEFINER Functions Safely"](https://www.postgresql.org/docs/current/sql-createfunction.html#SQL-CREATEFUNCTION-SECURITY)). T42's first test proves that the maintenance role cannot drop a month directly and can through the function.

**Privileges and row-level security on partitions.** The partitioning page is silent, but the inheritance page answers it ([Inheritance](https://www.postgresql.org/docs/current/ddl-inherit.html), corrected in fix round 1 of the plan review): "Inherited queries perform access permission checks on the parent table only. … But the `capitals` table could not be updated directly without an additional grant. In a similar way, the parent table's row security policies … are applied to rows coming from child tables during an inherited query. A child table's policies, if any, are applied only when it is the table explicitly named in the query; and in that case, any policies attached to its parent(s) are ignored." A month created with `PARTITION OF` has no policy of its own, so a role with `SELECT` on a month would read every tenant's rows there. `ALTER DEFAULT PRIVILEGES` (granted by `RoleGrants` since M4) gives every table the migrator role creates, months included, the runtime role's full DML. Hence: the runtime role keeps `INSERT` and `SELECT` on each append-only **parent** and gets no privilege on any month; T40 revokes all of them on existing months and the function that creates a month revokes them again. Statements through the parent still work and still apply the parent's `yaf_tenant` policy. T40's first test, `RuntimeRole_SelectsFromMonthDirectly_SeesNoOtherTenant`, reads a month directly and expects the read refused; others update, delete and insert through the month and expect the same, and insert and select through the parent and expect only the caller's tenant.

**The drop function under forced row-level security.** `EnableYafRowLevelSecurity` forces row-level security, which applies to the table's owner too, so `yaf_drop_month`, running as the migrator role, would see no row and could read "no tenant has rows" as permission to drop. The function sets `yaf.bypass_rls` for its own transaction before counting rows; T49's first test has rows of two tenants in the month.

**Commit-safe order for the sealer** (`18` §4, row "Commit-safe order for the audit sealer").

- `pg_current_xact_id() → xid8`: "Returns the current transaction's ID. It will assign a new one if the current transaction does not have one already."
- `pg_current_snapshot() → pg_snapshot` and `pg_snapshot_xmin(pg_snapshot) → xid8`: the oldest transaction id still in progress for that snapshot.
- `xid8` "values increase strictly monotonically and cannot be reused in the lifetime of a database cluster"; the 64-bit functions "use a 64-bit type `xid8` that does not wrap around during the life of an installation".
- Neither page documents ordering operators on `xid8`, and the Npgsql type table ([basic types](https://www.npgsql.org/doc/types/basic.html)) lists `xid` (`uint`) but not `xid8`. The plan therefore stores the id as `bigint`: column `xact_id bigint NOT NULL DEFAULT (pg_current_xact_id()::text::bigint)`, compared with `pg_snapshot_xmin(pg_current_snapshot())::text::bigint`. Text output of `xid8` is its decimal value and fits `bigint` until 2^63 transactions. T35's first test inserts a row and reads the column back; T43's first test proves the order.
- Scope of a snapshot: the functions page does not say whether a snapshot lists transactions of other databases. Transaction ids come from one counter for the whole server, and the plan assumes the in-progress list and `xmin` cover every database of it: a long transaction anywhere delays sealing. Production sees it as seal lag (`12` §6); in tests each test class of the sealer gets a container of its own through `IClassFixture<YafPostgreSqlFixture>`, so no other test holds back its `xmin`. Not confirmed from a primary source; the assumption only costs time, never order.
- The rule: a row is sealable when `xact_id < pg_snapshot_xmin(pg_current_snapshot())` of the sealer's own statement. Every transaction with a smaller id has then ended, so no row with a smaller `xact_id` can still appear, and sealing in `(xact_id, id)` order never has to insert a row before one already sealed. Writers take no lock: the default is evaluated by the inserting transaction (`05` §7 "Writing the row takes no lock").

**Transaction-level advisory locks.** `pg_try_advisory_xact_lock(bigint)` holds the lock until the end of the transaction and needs no session, so it works behind a transaction-mode pooler (`05` §10). The sealer takes one per batch, so two instances never seal at once. Already used in this repository with the session form (`pg_advisory_lock`) by the migrator.

**`jsonb` text.** `jsonb` "does not preserve white space, does not preserve the order of object keys, and does not keep duplicate object keys" ([JSON types](https://www.postgresql.org/docs/current/datatype-json.html)); its text output is a function of the stored value. The sealer hashes the `changes` column in its stored text form, read back from the database, so the writer's serialisation does not matter. T44's first test reseals a re-read row and compares hashes.

## 3. EF Core 11 and Npgsql 11

- **Interceptors.** `SaveChangesInterceptor.SavingChangesAsync(DbContextEventData, InterceptionResult<int>, CancellationToken)` runs before the save inside the save's transaction, with `eventData.Context.ChangeTracker` available; adding entities there includes them in the same save. The repository's four interceptors (`src/Persistence.EfCore/Interceptors/`, `Tenancy/TenantInterceptor.cs`) use this hook today; `AuditInterceptor` (T38) is a fifth.
- **Unmapped properties.** `System.ComponentModel.DataAnnotations.Schema.NotMappedAttribute` excludes a property from the model; the generated clear property of a protected member carries it (T14). The repository's conventions already read annotations (`[ConcurrencyCheck]` on `AggregateData.Version`).
- **Migrations.** `MigrationBuilder.Sql(string)` runs raw SQL inside a migration; the repository's `EnableYafRowLevelSecurity` (`src/Persistence.EfCore.PostgreSql/Tenancy/RowLevelSecurityMigrationExtensions.cs`) is the precedent for a migration helper. The partition helper (T35) follows it: it turns the table that `CreateTable` just created, still empty, into a partitioned one, so the model snapshot and `has-pending-model-changes` stay as EF generates them. No replacement of `IMigrationsSqlGenerator` is needed; the migrator builds its own options and would not keep a replaced service (`PostgresDatabaseMigrator{TContext}.cs`, `CreateContext`).
- **Raw commands.** The migrator and `RoleGrants` already run parameterised `NpgsqlCommand`s on the context's connection; the partition functions and the commit-safe query follow the same pattern. Interpolated raw SQL stays banned (`09` §7).

## 4. ASP.NET Core 11 authentication

- `AuthenticationHandler<TOptions>` with `HandleAuthenticateAsync` is the base for a custom scheme, in the shared framework `Microsoft.AspNetCore.App` that `YAF.Http` references.
- The repository already composes its schemes under a policy scheme with `ForwardDefaultSelector` (`src/Http/Authentication/JwtBearerSetup.cs`, lines 47–59). T55 adds the API key scheme to that selector: a request with `X-Api-Key` goes to it, any other to the bearer selection as today.

## 5. What this repository already has

Read on 23b8b06; the plan builds on it.

- The classification attributes `[FieldId]`, `[Searchable]` and `[StoredInClear]` exist in `YAF.Core` (`src/Core/Classification/`); nothing reads them yet. `IDataSubjectOwnedMemento` exists in `YAF.Domain`; `[NoDataSubject]` does not (`02` §11 amendment: it ships with its reader in M6).
- `MementoDataGenerator` emits every memento member as a plain settable property (`src/Analyzers/Mementos/MementoDataGenerator.cs`); the protected storage shape is new.
- `AggregateRepository<…>` takes `(db, tracker)` and reads its paging options from the context's application service provider (`Paging`); the field protector is resolved the same way (decision log).
- `RoleGrants` grants the runtime role `SELECT, INSERT, UPDATE, DELETE` on all tables and by default privileges; only the migration history is revoked (plan 0019, T7). Plan 0019 left the append-only tables to M6 ("What is not planned").
- `YafPostgreSqlFixture.CreateDatabaseWithRolesAsync` creates a migrator and a runtime login; there is no maintenance login.
- `IExecutionContextScopeFactory` is internal to `YAF.Application`, visible to `YAF.Http` and `YAF.Testing.Integration` ("YAF's own entry-point packages", `04` §7). The sealer, the security-event writer, re-encryption and verification are entry points of background work; T19 adds `YAF.Persistence.EfCore` to that list.
- The test fixture `Course` (`tests/Persistence.EfCore.PostgreSql.Tests/Fixtures/Course.cs`) has two `EmailAddress` members, a type classified `[PersonalData]`, and no data subject. Once the generator protects personal members (T14) its columns would move; T14 marks them `[StoredInClear]` with a reason and the memento `[NoDataSubject]`, so the fixture keeps testing the value-object converter.

## 6. Settled by a ticket's first test, not by a document

| Assumption | First test | If it fails |
|---|---|---|
| `AesGcm.Decrypt` throws a `CryptographicException` subtype on a bad tag | T9 `Open_TamperedTag_Throws` | The suite maps whatever it throws to the same failure; no plan change |
| `pg_current_xact_id()::text::bigint` as a column default works on a partitioned table | T35 `PartitionYafTableByMonth_RowGetsItsTransactionId` | Fill the column in the interceptor's insert with `DEFAULT` replaced by an explicit sub-select; plan update if the shape changes |
| Rows with `xact_id` below the snapshot's `xmin` never gain an older neighbour | T43 `NextBatch_LongTransactionOpen_StopsBeforeIt` | Stop the ticket and comment; the open point of `18` §4 goes back to the owner |
| The maintenance role can create and drop a month only through the functions | T42 `MaintenanceRole_DropsTableDirectly_IsRefused` | Stop and comment; Q6 (b) is the fallback |
| The runtime role cannot update or delete a month directly | T40 `RuntimeRole_UpdatesPartitionDirectly_IsRefused` | Stop and comment |
| A hash of the re-read `changes` text equals the sealer's hash | T44 `Seal_RereadRow_HashesTheSame` | Hash a canonical form computed in .NET instead; comment on the ticket |
| EF projects a row type plus the source row's id and tenant id in one final `Select` | T30 `ToUnprotectedListAsync_PagedProjection_ReturnsClearValues` | The helper takes an explicit selector for the row id; plan update |
