# ADR-0047 — Background work: the direct connection, jobs without a tenant and deduplication

> **Status** Proposed
> **Date** 2026-12
> **Deciders** maintainers
> **Supersedes** in part: 0013, in three points: the connection on which the job runners listen and `ISingletonWorker` takes its session lock ("Heartbeats"), the tenant of a job row ("Jobs"), and how long a deduplication key holds ("Jobs"); 0010, for `yaf_jobs` alone: the tenant filter of "Two-layer tenant isolation" item 1, the framework-tables paragraph, the meaning of `[SharedAcrossTenants]` and the table's coverage by the isolation checks; 0004, for `yaf_jobs` alone: the guidance that a new table for tenant data implements the tenant memento interface

## Context

ADR-0013 decided jobs, cron and process managers before their milestone, M8, was planned. Plan 0032 (`specs/0032-jobs-cron-processes/plan.md`) plans the framework side of M8, and three points of ADR-0013 did not survive contact with the specification and the code built since. The owner settled the first two on 2026-12-15 (plan 0032, Owner's questions Q2 and Q3, option (a) of each, decision log) and accepted the third the same day (deviation 10).

**The direct connection.** ADR-0013 ("Heartbeats") puts the singleton guard's session advisory lock, and the runners' `LISTEN/NOTIFY` wake-up, on a session-mode connection: `ConnectionStrings:<name>-direct` when the main connection goes through a transaction-mode pooler, otherwise, by implication, the main connection. ADR-0046 decision 2 found that a pooler cannot be detected from a connection string, and that a `LISTEN` through one loses its notifications without an error; it sent the outbox relay to the direct string only and left the runners and `ISingletonWorker` to M8 (decision 4).

**Jobs without a tenant.** ADR-0013 says `yaf_jobs` carries `tenant_id` and is under row-level security, and that a job runs in the tenant it was scheduled in. A cron occurrence is a `yaf_jobs` row of queue `cron`, and a cron job has no tenant; `ExecutionContextSeed` takes no empty tenant id. The policy `yaf_tenant` matches a null tenant to no tenant, so a row without a tenant is invisible to every scope that has not elevated. Such a row cannot be a tenant-owned entity, which breaks with two more accepted records for this one table: ADR-0010 filters every tenant-owned entity by the current tenant (item 1 of "Two-layer tenant isolation"), lists `yaf_jobs` with `yaf_outbox` and `yaf_inbox` among the framework tables that carry a tenant id, and reserves `[SharedAcrossTenants]` for tenant-less tables; ADR-0004's guidance says a new table for tenant data implements the tenant memento interface.

**Deduplication.** ADR-0013 says `DeduplicationKey` "suppresses a pending duplicate", and `spec/07-jobs-and-scheduling.md` §1 indexes the key over pending rows. Then a second job with the key can be scheduled while the first runs, and the first can no longer return to `pending` after a failure, a `Retry` or a release at stop: the index refuses it. `yaf.reencrypt` is such a job.

## Drivers

- No setting that silently does nothing: nothing listens or locks where a pooler can silence it (ADR-0046).
- Tenant isolation is not loosened for the sake of triggers and maintenance work.
- A cron occurrence and its job are written in one transaction, as ADR-0013 decides.
- A keyed job that fails or is released can always run again.

## Options considered

**Wake-up and the session lock** (Q3):

1. **As ADR-0013 reads: on the main connection unless a pooler is in front** (Q3 (b)). Low latency with one connection string. Not chosen: no connection string reveals a pooler, the reason ADR-0046 gave for the relay.
2. **Both only on `ConnectionStrings:<name>-direct`; polling and a lease row in `yaf_leases` otherwise** (Q3 (a)) — chosen, as ADR-0046 decided for the relay.

**A job row without a tenant** (Q2):

1. **A second row-level security policy that shows rows without a tenant to a scope without a tenant, so that every completion commits with its handler** (Q2 (b)). Not chosen: a change to the isolation policy for triggers and maintenance work, which gain little from it; an anonymous request has no tenant either.
2. **`tenant_id` nullable; such a row is reachable only inside an elevation; the runner settles it after the handler's transaction, not in it** (Q2 (a)) — chosen. The policy is not changed.
3. **Settling every job from the runner's standing scope, a tenant's too.** One path, but `spec/07-jobs-and-scheduling.md` §1.1's "commit together" would hold for no job, and a process manager's `Send` and timeouts rest on it. Not chosen.

**How long a deduplication key holds** (deviation 10):

1. **While the job is pending, as ADR-0013 says.** Not chosen: a running keyed job could not return to `pending` once a duplicate had been scheduled.
2. **While the job is pending or running; the unique index covers both states** — chosen.

## Decision

1. **The direct connection.** The job runners listen for `NOTIFY yaf_jobs`, and `ISingletonWorker` takes its session advisory lock, only on `ConnectionStrings:<name>-direct`, never on the main connection string, whether or not a pooler is in front of it. Without the direct string the runners poll and the singleton guard is a lease row in `yaf_leases`.
2. **A job row may have no tenant.** `tenant_id` of `yaf_jobs` is nullable. Such a row is read and written only inside an elevation: the cron trigger and the runner have one, and application code schedules a job without a tenant only inside an elevation it opened itself; otherwise the scheduler refuses. The runner settles a job without a tenant from its standing scope after the handler's unit of work has committed, not in it. A job with a tenant is still completed in its handler's unit of work. The row cannot be an `ITenantOwnedMemento`: `yaf_jobs` is marked `[SharedAcrossTenants]`, keeps the policy `yaf_tenant`, and the job stores' own tenant predicate takes the place of the tenant filter of `spec/05-persistence.md` §4.
3. **Deduplication.** A deduplication key is held while a job with it is pending or running, and the unique index covers both states. A requeue against an open key is refused with `core.jobs.duplicate_open`.
4. **Superseded in part:** ADR-0013, only as items 1–3 say. ADR-0010, for `yaf_jobs` alone, as item 2 says: the table has no tenant filter but the stores' predicate, `[SharedAcrossTenants]` marks it though it holds tenants' rows, and the migrator's isolation check and `RowLevelSecurityAssert` do not cover it. ADR-0004's guidance on the tenant memento interface, for `yaf_jobs` alone. The rest of ADR-0013, ADR-0010 and ADR-0004 stands; ADR-0010 ("Connection pooling") and ADR-0046 are unchanged.

## Consequences

- One rule for every listener and session lock of the framework: the relay, the runners and `ISingletonWorker` use the direct string or fall back.
- A host without a pooler and without `-direct` polls for jobs, and its singleton workers use leases, though the main connection would have served. Low latency and session locks cost a second connection string; in lease mode a takeover can briefly overlap, so singleton work stays idempotent (ADR-0013).
- For a job without a tenant "the job's completion commits together" (`spec/07-jobs-and-scheduling.md` §1.1) does not hold: a crash between the handler's commit and the settle runs the job again. Handlers are idempotent by contract, and a cron job is a trigger.
- The isolation of `yaf_jobs` rests on the job stores' tenant predicate, and on the policy `yaf_tenant`, which the app applies itself with `EnableYafRowLevelSecurity("yaf_jobs")` in its migration. Nothing verifies that it did: the migrator's isolation check and `RowLevelSecurityAssert` read tenant-owned tables only. The owner accepted this gap (plan 0032, deviation 2).
- A keyed job that is running blocks a new job with its key; the caller sees the duplicate suppressed, and an operator's requeue sees `core.jobs.duplicate_open`.

## Enforcement

- Direct connection: the tests of plan 0032's T46 (with the direct string a commit wakes another instance; without it the runner polls and says so) and T54 (the session lock on the direct string, the lease otherwise); the singleton worker's acceptance in lock mode and in lease mode (T63).
- Jobs without a tenant: the scheduler refuses a job without a tenant outside an elevation (T20); the runner completes it (T25, `JobWithoutATenant_IsCompletedByTheRunner`), and a killed runner's job is run by another (T25, `ExpiredClaimOfAKilledRunner_IsRunByAnother`); no test covers a crash between the handler's commit and the settle; a job row of another tenant is invisible without the elevation (T39, T42); the stores' tenant predicate holds without the policy (T41, T47, T48, the `WithoutThePolicy_…` tests).
- Deduplication: the stores' tests that a key suppresses a duplicate while one is pending or running, that a keyed job that fails, retries or is released returns to pending, and that a requeue against an open key is refused (T25, T40, T41, T48).
- The policy on an app's own `yaf_jobs` is not enforced by any check; it is left to the app and to review.

## Guidance for agents

- Never open a `LISTEN` or take a session advisory lock on the main connection string, and never infer a pooler from a connection string. Go through `ISingletonWorker` and the runners' wake-up.
- Schedule a job without a tenant only inside an elevation you opened, and only for triggers and maintenance work. Do not add a policy or a filter that shows rows without a tenant to a scope without a tenant.
- Do not move the completion of a job with a tenant out of its handler's unit of work.
- Write every job handler idempotent; a job without a tenant can run twice.
- An app's migration applies `EnableYafRowLevelSecurity("yaf_jobs")`; do not rely on a check to catch its absence.

## Related

- ADR-0013 — jobs, cron and process managers; superseded in part
- ADR-0046 — the relay's wake-up on the direct connection (decision 2), which left this to M8 (decision 4)
- ADR-0010 — tenant isolation, for `yaf_jobs` superseded in part (item 2); "Connection pooling" unchanged
- ADR-0004 — the guidance on the tenant memento interface, for `yaf_jobs` superseded in part; fail closed
- `spec/07-jobs-and-scheduling.md` §1, §1.1, §4; `spec/05-persistence.md` §4, §10, §11 "Pooling"
- `specs/0032-jobs-cron-processes/plan.md` — Q2, Q3, deviations 2, 3 and 10, decision log
