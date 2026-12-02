# ADR-0036 — Tenant settings before a save travel in a command of their own

> **Status** Proposed
> **Date** 2026-12
> **Deciders** maintainers
> **Supersedes** in part: 0010, item 2 of "Two-layer tenant isolation", for a transaction whose first command is a save; the rest of the item stands

## Context

ADR-0010 makes PostgreSQL row-level security the second layer of tenant isolation: the policy reads the transaction-local setting `yaf.tenant_ids`, and "the setting is sent in the same batch as the first command of every transaction, so pooled connections cannot leak a tenant and there is no extra round trip". `spec/05-persistence.md` §4 and §11 say the same. M4 builds it (`specs/0018-identity-tenancy/plan.md`, T30).

A probe on 2026-12-01 with `Npgsql.EntityFrameworkCore.PostgreSQL` 11.0.0, EF Core 11.0.0 and Npgsql 11.0.0, the versions `Directory.Packages.props` pins, against `postgres:19` (research §6) found:

- A `DbCommandInterceptor` that puts `SELECT set_config('yaf.tenant_ids', …, true), …;` in front of a query's `CommandText` works, with and without an explicit transaction: the query sees the settings, the next command on the connection does not.
- The same prefix in front of a `SaveChanges` batch breaks the save: `DbUpdateConcurrencyException`, "expected to affect 1 row(s), but actually affected 0". The provider's `NpgsqlModificationCommandBatch.Consume` reads the rows affected of command *i* from `NpgsqlDataReader.Statements[i]` (read in the provider's source on its `main` branch), so a statement in front shifts every index. `NpgsqlDataReader` is sealed and cannot be wrapped.
- Sent as a command of their own before such a batch (`CommandSource.SaveChanges`), the settings apply and the save writes its rows.

A second probe on 2026-12-02 (research §13) found that, under the default `AutoTransactionBehavior.WhenNeeded`, a save of one row runs without a transaction. A transaction-local setting sent beside it would be gone before the save runs.

## Drivers

1. No row of another tenant is read or written, even when application code is wrong (ADR-0010).
2. Every save works, whatever its first statement.
3. No extra round trip where the provider leaves a way to avoid one (`05` §4, §11).
4. No dependency on internal EF Core or provider services.

## Options considered

| Option | For | Against |
|---|---|---|
| **A — prefix in the first command, except a save: before a save the settings are a command of their own** (chosen) | Queries and raw SQL keep one round trip; every save works; public interception API only | A transaction that starts with a save costs one extra round trip; two paths to test |
| B — the prefix in front of every first command, saves included, as ADR-0010 says | One path; no extra round trip | Every transaction that starts with a save fails (Context) |
| C — the settings as a command of their own at the start of every transaction | One path; no reader handling | One extra round trip for every query too, which `05` §4 and §11 ask to avoid |
| D — replace the provider's `IModificationCommandBatchFactory` so that a save can carry the prefix | No extra round trip anywhere | An internal EF Core service (`EF1001`); it breaks with a provider update |
| E — wrap the data reader so that the save sees the indices it expects | No extra round trip anywhere | `NpgsqlDataReader` is sealed |

## Decision

1. When the first command of a transaction is a query or raw SQL, the settings (`yaf.tenant_ids`, and the bypass setting during an audited elevation) travel in front of it, in the same batch, as ADR-0010 says.
2. When the first command of a transaction is a `SaveChanges` batch, the interceptor first sends the settings as a command of their own, in that transaction, and then lets the batch run unchanged.
3. Every save runs in a transaction: `YafDbContext` sets `Database.AutoTransactionBehavior` to `Always` in its constructor, so that a setting sent before a save is still in force when the save runs.
4. The settings stay transaction-local (`set_config(…, true)`) and are parameters, never text; nothing is set at session level.
5. Everything else in ADR-0010, item 2 and the rest of its decision, stands. ADR-0010 is not edited beyond its status line; `05` §4 and §11 are amended by plan 0018, T72.

## Consequences

**Positive**

- Every save works under row-level security with the pinned provider.
- Queries, the common case, keep the single round trip ADR-0010 promised.
- The interceptor uses only the public `DbCommandInterceptor` API.

**Negative / costs**

- A transaction whose first command is a save makes one more round trip.
- The interceptor has two paths and tracks per transaction whether the settings were sent; both paths, and a retry of the unit of work, must be tested.
- A save of one row now opens a transaction it did not need before.
- The decision rests on how the provider reads rows affected. A provider update that changes it could make B possible, or break A; the tests below are what notice.

## Enforcement

| Mechanism | What it checks |
|---|---|
| `tests/Persistence.EfCore.PostgreSql.Tests`, `TransactionScopeTests` (plan 0018, T30; Docker, runtime role) | A query carries the settings in its own command and a second command has no prefix (`Query_CarriesTheSettingsInItsOwnCommand`, `SecondCommand_HasNoPrefix`); a save as first command writes its rows (`Save_AsFirstCommand_WritesItsRows`); a save without an explicit transaction gets one (`Save_WithoutAnExplicitTransaction_GetsOne`); the values are parameters (`Values_AreParameters`) |
| Tenant isolation component tests (plan 0018, T35) | A query in a transaction sends one command, a transaction that starts with a save sends two; a retried unit of work sends the settings again; raw SQL without the settings returns nothing |
| Review | That no option or code path skips the settings before a save |

## Guidance for agents

- Never put a statement in front of a `SaveChanges` batch; send the settings before it as a command of their own.
- Never set `AutoTransactionBehavior` to anything but `Always` on a YAF context, and never send the settings at session level.
- Never replace an internal EF Core or provider service (`EF1001`) to save the round trip.
- When a provider update changes how a save reports rows affected, or the tests above fail after a pin bump, stop and ask: this ADR may need superseding.

## Related

- ADR-0010 — persistence, tenancy and unit of work; item 2 of its tenant isolation is amended by this ADR
- ADR-0004 — security by design
- `spec/05-persistence.md` §4, §11
- `specs/0018-identity-tenancy/plan.md` (deviation 3, alternatives rejected, T30, T35, T72), `specs/0018-identity-tenancy/research.md` §6, §13
