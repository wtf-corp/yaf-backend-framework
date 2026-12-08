# 0025 — Follow-ups of M6 maintenance: research

Third-party behaviour this plan relies on, checked on 2026-12-08. The repository pins EF Core 11.0.0 (`Microsoft.EntityFrameworkCore.Relational`, `Directory.Packages.props` line 33) and `Npgsql.EntityFrameworkCore.PostgreSQL` 11.0.0 (line 36). `YAF.Persistence.EfCore.PostgreSql` turns retries on: `npgsql.EnableRetryOnFailure()` (`src/Persistence.EfCore.PostgreSql/YafPostgresServiceCollectionExtensions.cs` line 127).

## §1 EF Core: what a retrying execution strategy runs again (T8)

"Connection Resiliency", <https://learn.microsoft.com/en-us/ef/core/miscellaneous/connection-resiliency> (page updated 2025-08-18, read 2026-12-08):

- "Execution strategies and transactions": when code begins its own transaction, the operations "need to be played back if a failure occurs". The fix is to run them through the strategy as one delegate: "If a transient failure occurs, the execution strategy will invoke the delegate again." The delegate is run again **whole**, including any work in it that is not part of the transaction.
- "Transaction commit failure and the idempotency issue": "if the connection is dropped while the transaction is being committed the resulting state of the transaction is unknown. By default, the execution strategy will retry the operation as if the transaction was rolled back, but if it's not the case this will result in an exception if the new database state is incompatible or could lead to data corruption if the operation does not rely on a particular state, for example when inserting a new row with auto-generated key values."
- Option 1 of that section: use client-generated keys, so that a replay "throws instead of adding a duplicate row". Option 3: `IExecutionStrategy.ExecuteInTransaction` (and its async form) "begins and commits a transaction and also accepts a function in the `verifySucceeded` parameter that is invoked when a transient error occurs during the transaction commit".

**What this means for `AuditConcurrencyTests.TwoTransactionsOfOneTenant_NeitherWaits` at 6c32c60.** The test holds a transaction open inside `CreateExecutionStrategy().ExecuteAsync` and, inside the same delegate, runs a second save (`Instance.SaveAsync`, itself an `ExecuteAsync` with its own transaction) that commits on its own. Both delegates make a new `CourseData`, with a new id, each time they run. Two replays give exactly one extra course, so one extra audit row, "expected 2 rows, found 3":

1. the outer delegate is replayed after the second save committed: a new held course and a second committed course (3 rows);
2. the inner delegate is replayed after a commit whose acknowledgement was lost: a second committed course (3 rows).

A replay needs a transient failure, which is rare; the test failed once, in a full solution run with Docker under load (#1363, T24 of plan 0024), and passed in its project alone (348 of 348). This is the leading explanation, not a proof: T8 first reproduces it by injecting one transient failure (Approach, "The flaky audit test"). Which exceptions Npgsql's strategy retries is checked by T8's implementer in the source of `NpgsqlRetryingExecutionStrategy` at 11.0.0 and cited in the pull request; the plan names none.

The exact overloads of `ExecuteInTransactionAsync` are also checked by T8's implementer at 11.0.0; the plan relies only on what the page above states.
