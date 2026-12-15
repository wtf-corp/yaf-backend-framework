# 0032 — Jobs, cron and process managers (M8, first part): research

What the plan relies on and where it was checked. Dates are the day of the check.

## 1. Cronos 0.13.0 (nuget.org and the repository's README, 2026-12-15)

- **Version.** `https://api.nuget.org/v3-flatcontainer/cronos/index.json` lists 0.13.0 as the newest version. It is not pinned in `Directory.Packages.props` yet.
- **Licence and dependencies.** The package's nuspec (`…/cronos/0.13.0/cronos.nuspec`): licence expression `MIT`; dependency groups for .NET Framework 4.0 and 4.5, .NET Standard 1.0 and 2.0 and `net6.0`; the `net6.0` group, which `net11.0` resolves, is empty. Owner HangfireIO, project `https://github.com/HangfireIO/Cronos`. This is what ADR-0003 and ADR-0013 say of it.
- **API** (README of the `main` branch, which the 0.13.0 package ships as its readme):
  - `CronExpression.Parse("* * * * *")` parses five fields; `CronExpression.Parse("*/30 * * * * *", CronFormat.IncludeSeconds)` parses six, with seconds first. The format is an argument: the library does not tell the two apart by itself, so `CronSchedule` counts the fields (T17).
  - `GetNextOccurrence(DateTimeOffset from, TimeZoneInfo zone)` returns `DateTimeOffset?`: the next occurrence **after** `from`, with the zone's offset at that instant, or `null` when there is none. An overload takes `DateTime` of kind UTC. `GetOccurrences(from, to, zone, …)` enumerates a range, `from` included and `to` excluded by default.
  - 0.13.0 added `GetPreviousOccurrence` and `GetOccurrencesDescending`; 0.12.0 added the jitter character `H`, which takes a seed argument of `Parse`. Macros (`@hourly`, …) are accepted by `Parse`.
- **Characters.** `*`, `,`, `-`, `/` in every field; `L`, `W`, `?` in day of month; `L`, `#`, `?` in day of week; day of week 0–6 with 7 also Sunday, or `SUN`–`SAT`. `07` §3 names these and not `H` or the macros, so `CronSchedule` refuses an expression with `H` or a leading `@` (decision log).
- **Daylight saving** (README, "Daylight Saving Time"). Spring forward: an occurrence in the missing hour is moved to the next valid time, not skipped (`30 02 * * *` runs at 03:00 on that day). Fall back: an interval expression (a `*`, a range or a step in the second, minute or hour field) occurs in both passes of the repeated hour; any other expression occurs once, in the first pass. T17's table of expected instants is written from these rules, for `Europe/Warsaw` on 2027-03-28 and 2027-10-31.

## 2. Npgsql EF Core provider (npgsql.org/efcore/modeling/indexes.html, 2026-12-15; pinned 11.0.0)

- "Treating nulls as non-distinct": `HasIndex(…).IsUnique().AreNullsDistinct(false)` makes PostgreSQL treat nulls as equal in a unique index (`NULLS NOT DISTINCT`, PostgreSQL 15 and later; the test image is `postgres:19`, `src/Testing.Integration/YafPostgreSqlFixture.cs`). The method is the provider's, so the deduplication index of jobs without a tenant is completed where the provider is known (T38, T39).

## 3. PostgreSQL

- `FOR UPDATE SKIP LOCKED` in the sub-select of one `UPDATE … RETURNING`: as plan 0027's research §3 records it for the outbox; `SkipLockedOutboxClaims` on `main` is the working form T42 follows.
- `LISTEN`/`NOTIFY` on a connection of its own, and what Npgsql 11.0.0 offers for waiting on a notification: plan 0028's research §5; `OutboxListener` and `OutboxNotifier` on `main` are the working form that T45 generalises and T46 uses.
- Session advisory locks (PostgreSQL documentation, "Advisory Lock Functions"): `pg_try_advisory_lock(key bigint)` returns at once with `true` or `false`; the lock belongs to the session and is released by `pg_advisory_unlock` or when the session ends, also when the connection breaks. A transaction-mode pooler gives a statement no session of its own, which is why the lock is taken on the direct connection only (ADR-0047, T2). `hashtextextended(text, 0)` gives a `bigint` from a name.
- A B-tree index entry is limited to about a third of a page, 2,704 bytes with the default 8 kB page ("index row size … exceeds btree version 4 maximum 2704"; PostgreSQL documentation, "B-Tree Indexes", and the message of `nbtree`). A `varchar(512)` is at most 2,048 bytes in UTF-8, so the inbox key `(consumer, message_id)` with a consumer of 512 characters fits (T67). Lengthening a `varchar` column needs no table rewrite (documentation of `ALTER TABLE`, notes on `SET DATA TYPE`). Stated from the documentation as known on 2026-12-15, not re-fetched in this session; T67's test with a 512-character consumer proves it on the test image.
- `SELECT … FOR UPDATE` locks the selected row until the transaction ends; a second transaction that selects the same row `FOR UPDATE` waits. EF Core has no operator for it, so the read is raw SQL in the PostgreSQL package (T51).

## 4. This repository at bac9ab9

- `src/Application/Pipeline/EntryPointPipeline.cs` and `UnitOfWork/UnitOfWorkScope.cs`: the reduced pipeline of entry points exists, internal, with the limit taken from the handler type's `[Timeout]` or `Pipeline:DefaultTimeout`. A job's `JobOptions.Timeout` needs a limit passed in (T22).
- `src/Infrastructure/Messaging/Outbox/OutboxRelay.cs`, `IOutboxStore.cs`, `src/Persistence.EfCore/Messaging/EfOutboxStore.cs`, `src/Persistence.EfCore.PostgreSql/Messaging/SkipLockedOutboxClaims.cs`, `OutboxListener.cs`, `OutboxNotifier.cs`: the pattern of a claiming loop with one standing scope and elevation, a public store port, the store over the unit-of-work context, the provider's claim, and the wake-up on the direct connection.
- `src/Persistence.EfCore.PostgreSql/Tenancy/RowLevelSecurityMigrationExtensions.cs`: the policy `yaf_tenant` compares `tenant_id` with the tenants of the scope, or lets every row through inside an elevation. A row whose `tenant_id` is null matches no tenant, so it is read and written only inside an elevation, with no change to the policy.
- `src/Application/Registration/IHandlerRegistry.cs`, `IntegrationEventHandlerRegistration.cs`, `src/Analyzers/Handlers/HandlerRegistryGenerator.cs`: handlers are listed by the generator with typed invokers; nothing is found by reflection.
- `src/Application/Context/ExecutionContextSeed.cs`: a seed takes no empty tenant id; "no tenant" is `null`.
- `tests/Architecture.Tests/DependencyTests.cs` line 313–315 already admits Cronos for `YAF.Infrastructure` (ADR-0003's row).
- `src/Persistence.EfCore/Audit/AuditSealerService.cs`: the sealer runs on every instance, each batch under an advisory transaction lock; `IReEncryption` and `IAuditChainVerifier` are services with one entry each (plan 0023, Q2).
- Both samples' `errors.approved.txt` list the `core.*` codes, so a ticket that adds one changes both files.
- `Directory.Packages.props` has no pin for Cronos; `.editorconfig` holds per-file sections for marker interfaces (`ICapabilityCatalog.cs`, CA1040).
