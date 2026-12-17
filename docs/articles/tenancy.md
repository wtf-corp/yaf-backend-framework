# Tenancy

A YAF service serves many tenants from one database. Every row of a business table belongs to one tenant, and a request sees and changes only the rows of its own. Two layers keep the tenants apart: a query filter in EF Core, which every query of the service's context gets, and PostgreSQL row-level security, which the database applies to every statement of the runtime role. A bug in one layer still meets the other.

The request's tenant is settled at the HTTP edge, before the request is authorized, and is the tenant of the request's execution context. Persistence reads it from there. Who the caller is and what the caller may do are described in [authentication](authentication.md) and [authorization](authorization.md); how a service stores its aggregates is in [persistence](persistence.md).

The types live in `YAF.Http` (`YAF.Http.Authentication`), `YAF.Application` (`YAF.Application.Context`), `YAF.Persistence.EfCore` and `YAF.Persistence.EfCore.PostgreSql` (`YAF.Persistence.EfCore.PostgreSql.Tenancy`).

This release isolates the tenants of business tables and of the outbox and inbox tables, `yaf_outbox`, `yaf_inbox` and `yaf_inbox_dead`, whose rows belong to tenants (see [messaging](messaging.md)). The job and idempotency tables and the helper that builds tenant-scoped cache keys are in the specification and not built yet.

## The tenant of a request

The middleware that begins the execution context finds the request's tenant from one source, `TenantResolution:Source` (<xref:YAF.Http.Authentication.TenantSource>):

| Source | Where the tenant id is read |
|---|---|
| `Header` (default) | The header `TenantResolution:Header`, `X-Tenant-Id` by default |
| `RouteSegment` | The route value `TenantResolution:RouteParameter`, as in `/tenants/{tenantId}/…` |
| `Claim` | The claim of the caller's token that `Auth:Jwt:Claims:Tenant` names, `tenant` by default. An anonymous caller has none |

A request that names no tenant has none. Then it decides:

- A tenant id that is not a UUID, or several values, such as two tenant claims, refuses the request with `core.tenant.malformed`, a validation error (`400` by default).
- A route value or query parameter named `TenantResolution:RouteParameter`, `tenantId` by default, must name the same tenant. One that names another refuses the request with `core.tenant.mismatch`, also a validation error, and records the security event `tenant.violation`.
- An authenticated caller must hold at least one grant in the tenant, asked of the permission evaluator. Otherwise the request is refused with `core.authorization.forbidden` (`403`) and `authz.denied` is recorded.
- An anonymous caller's tenant is taken as given. It selects which tenant's public data an endpoint with `[AllowAnonymousRequest]` reads, and grants nothing.

A refusal is a problem document (see [Failures](http-minimal-apis.md#failures)), and the handler does not run. The events name the endpoint and the place of the refusal, never a tenant id the request carried. The codes are in <xref:YAF.Http.HttpErrors> and <xref:YAF.Application.Authorization.AuthorizationErrors>.

A request that needs a permission and has no tenant is refused by the authorization check (see [The two checks](authorization.md#the-two-checks)). A `[UserScoped]` request needs no tenant.

### An address that names another tenant

<xref:YAF.Http.Authorization.CrossTenantAttribute>, or `.CrossTenant()` on the endpoint, switches the equality check of the route and the query off. It is for an endpoint whose address names another tenant on purpose, and it grants nothing: the handler still sees only the request's tenant. The attribute shows in the authorization inventory. Seeing more than one tenant takes an elevation (see [Elevation](#elevation)).

## The execution context's tenant

Code after the middleware reads the tenant from `IExecutionContext.TenantId`, never from the header, the route or the token. The context also carries `AdditionalTenants`, the tenants the scope may also read when a widened read scope was granted; a request that comes through HTTP has none. Persistence reads both through <xref:YAF.Application.Context.ITenantScope>, which `AddYafApplication` registers per scope. It is read-only, and it has no tenant when there is no execution context.

## The first layer: the query filter

`ApplyYafModel(this)`, which the context calls last in `OnModelCreating` (see [The context and its conventions](persistence.md#the-context-and-its-conventions)), adds the named query filter `tenant`:

- to every entity type that implements `ITenantOwnedMemento`. An aggregate's data class does, through its base class <xref:YAF.Persistence.EfCore.AggregateData>, which carries `TenantId`. The `MementoData` generator emits the rest of the class:

[!code-csharp[](../../samples/conference/src/Services/Catalog/Infrastructure/Persistence/DataModel/SessionData.cs#data-class)]

- to every child of an aggregate, an entity type that implements `IOwnedEntityMemento`. Its data class has no tenant member, so the model gives it the shadow property `TenantId`, column `tenant_id`, and the filter reads that. A migration adds the column to the child's table. An owned child type is filtered through its owner.

A query returns the rows of the context's tenant and of its additional tenants, and every row inside a cross-tenant elevation. With no tenant, or no execution context, it returns no row: the filter fails closed. An aggregate of another tenant is therefore not found, and the sample's `GET /api/v1/sessions/{id}` answers `404` with `catalog.session.not_found`, exactly as for an id that does not exist. A caller cannot tell the two apart.

The tenant interceptor guards the writes. On a save it gives an added row without a tenant, root or child, the context's tenant. It refuses with an `InvalidOperationException`, and records `tenant.violation`, when an added, modified or deleted row belongs to another tenant, or was loaded with another tenant, or when the context has no tenant. The message names the entity type, never an id.

`IgnoreQueryFilters` is a banned API outside `YAF.Persistence.EfCore`.

### Tables without a tenant

Reference data that every tenant reads goes in a data class marked <xref:YAF.Persistence.EfCore.SharedAcrossTenantsAttribute> with a reason. Its rows have no tenant, and no filter and no row-level security apply to them. Every other entity type of a YAF context is tenant-owned, or a child of a tenant-owned one: otherwise the model fails to build with an `InvalidOperationException` that names the entity type. YAF's architecture rules list every marked class with its reason, for review.

## The second layer: row-level security

A migration puts each tenant-owned table under PostgreSQL row-level security. In the `Up` of the migration that creates the table, or of one right after it, call `migrationBuilder.EnableYafRowLevelSecurity("<table>")` from <xref:YAF.Persistence.EfCore.PostgreSql.Tenancy.RowLevelSecurityMigrationExtensions>, and `DisableYafRowLevelSecurity` in its `Down`. The sample's Catalog service does so for `sessions` in its migration `SessionsRowLevelSecurity`. The method:

- enables row-level security on the table, `ENABLE ROW LEVEL SECURITY`;
- forces it, `FORCE ROW LEVEL SECURITY`, so that it binds the table's owner too;
- creates the policy `yaf_tenant`, for reads and writes alike (`USING` and `WITH CHECK`).

The policy lets a row through when its `tenant_id` is one of the tenants in the setting `yaf.tenant_ids`, or when the setting `yaf.bypass_rls` is `on`. Both settings are read through scalar sub-selects, so that PostgreSQL evaluates them once per statement and not per row. Without the settings, no row is visible and no row can be written. A superuser and a role with `BYPASSRLS` are not bound by any policy.

### The settings of a transaction

`AddYafPostgres` registers an interceptor that sends the settings with the first command of every transaction: `SELECT set_config('yaf.tenant_ids', …, true), set_config('yaf.bypass_rls', …, true)`, with both values as parameters. `yaf.tenant_ids` is the context's tenant and its additional tenants, separated by commas; `yaf.bypass_rls` is `on` inside a cross-tenant elevation and `off` otherwise. The settings are local to the transaction, so a pooled connection never carries a tenant into the next one.

- A query gets the statement in front of its own text, which costs no round trip.
- A save runs it as a command of its own in the save's transaction.
- When the settings change within a transaction, as when an elevation opens or ends, the next command sends them again.
- A command that runs outside a transaction, such as an asynchronous validation rule before the unit of work, gets `SET TRANSACTION READ ONLY` and the settings in front, and runs in the implicit transaction of its batch: it reads its tenant's rows and cannot write.
- A command of a migration is left as it is.

The unit of work and the query transaction are described in [persistence](persistence.md#the-unit-of-work-and-the-query-transaction).

### Two roles

A service's database has two login roles, and the service never connects as the first:

| Role | Used by | Rights |
|---|---|---|
| Migrator | The service's migrator, through `ConnectionStrings:<name>-migrator` | Owns the schema and its tables; needs `CREATEDB` if the migrator is to create the database |
| Runtime | The service, through `ConnectionStrings:<name>` | `USAGE` on the model's schemas and `SELECT, INSERT, UPDATE, DELETE` on their tables; not a superuser, no `BYPASSRLS`, owns no table |

The migrator is a worker host of its own that runs <xref:YAF.Persistence.EfCore.Migrator.MigratorWorker%601>; the sample's is `Catalog.Migrator`. It migrates under an advisory lock, with the model of the service's context and none of its interceptors. Still under the lock, it grants the runtime role named by `Postgres:Roles:<name>:Runtime` the rights in the table, and the same as default privileges for the tables its role creates in those schemas later. It creates no role. Then it checks the database and fails when:

- the runtime role does not exist, is a superuser, has `BYPASSRLS`, or owns a table;
- a tenant-owned table of the model, a child's table included, does not exist, has row-level security not enabled or not forced, or has no policy `yaf_tenant`.

The failure is an `InvalidOperationException` that names the role or the table, and the process exits with 1. A database in which the runtime role could get past row-level security is never left behind as migrated. The service itself never migrates.

The migrator's role owns the tables, and `FORCE` binds it, and a migration sends no settings. A migration that reads or changes rows of a tenant table therefore sees none. No migration of this release changes rows; a data step in a migration is a question for the milestone that first needs one.

### Turning row-level security off

`Persistence:DisableRowLevelSecurity` (<xref:YAF.Persistence.EfCore.PersistenceOptions>) is `false` by default. It is for a database whose tenant-owned tables do not all have row-level security yet. When it is `true`, the migrator reports a tenant-owned table whose row-level security is not enabled, not forced or without the policy `yaf_tenant` as a warning that names the table (event 2006 `RowLevelSecurityNotEnforced`) instead of refusing to finish. Only the query filter then isolates the tenants of that table.

What it does not do:

- It does not switch row-level security off on any table, drop a policy or change a migration. A table that has the policy keeps filtering.
- It does not stop the interceptor from sending the tenant settings, and `yaf.bypass_rls` stays limited to cross-tenant elevation.
- It does not touch the query filter, which stays on for every tenant-owned entity.
- It does not relax the checks of the runtime role, and a tenant-owned table that does not exist still fails the migrator.

It is an unsafe option. `AddYafDbContext`, and so `AddYafPostgres`, registers it in the host's unsafe-options registry. Outside Development a host with the switch on does not start unless `Security:AcknowledgedUnsafe` lists the key; the failure names the key. When the switch is on and allowed, the start logs a warning and records a `config.insecure_flag` security event. Turning it on is a decision about a weaker control, to be made and recorded by whoever runs the service.

## Elevation

A request that must see more than its tenant opens a cross-tenant elevation with `ITenantElevation.CrossTenantAsync`, with a reason. Who may open one, the events it records and the sample's operator report are in [Elevation](authorization.md#elevation). While it is open:

- the query filter lets every row through;
- the interceptor sends `yaf.bypass_rls` as `on`, so the policy lets every row through;
- a save may write a row of any tenant, and an added row must carry its tenant: one without is refused.

When the elevation is disposed, the filter and the settings return to the request's tenant at the next command.

## What row-level security does not protect against

Row-level security protects against a bug in the application: a missing filter, a raw query, a wrong context. It does **not** protect against arbitrary SQL run as the runtime role. Such SQL can call `set_config` itself, set `yaf.tenant_ids` to any tenant or `yaf.bypass_rls` to `on`, and then read and write the rows of every tenant. The policy trusts the settings; it cannot tell who set them.

SQL injection is therefore prevented by other controls: access is through LINQ or parameterised SQL only (see the rules of [persistence](persistence.md#rules)). Neither does row-level security bind a superuser, a role with `BYPASSRLS` or a migration (see [Two roles](#two-roles)), and it does not cover a table marked `[SharedAcrossTenants]`, or a table without the policy while `Persistence:DisableRowLevelSecurity` is on (see [Turning row-level security off](#turning-row-level-security-off)).

## Rules

1. Read the tenant from the execution context, never from a header, a route or a claim.
2. Every data class is tenant-owned, a child of a tenant-owned one, or marked `[SharedAcrossTenants("reason")]` with a reason a reviewer can check.
3. Call `EnableYafRowLevelSecurity` for every tenant-owned table, a child's table included, and `DisableYafRowLevelSecurity` in the migration's `Down`. Give a child's table its `tenant_id` column.
4. The service connects as the runtime role only: no superuser, no `BYPASSRLS`, no table it owns. Only the migrator connects as the migrator role.
5. Never call `set_config` on `yaf.tenant_ids` or `yaf.bypass_rls`, and never run SQL built from input. SQL is LINQ or parameterised.
6. Do not call `IgnoreQueryFilters`. Widen visibility only with `ITenantElevation.CrossTenantAsync`, and dispose the elevation as soon as the read is done.
7. Mark an endpoint `[CrossTenant]` only when its address names another tenant on purpose; it grants nothing.
8. Do not change rows of a tenant table in a migration.
9. Leave `Persistence:DisableRowLevelSecurity` off. Where it must be on, list it in `Security:AcknowledgedUnsafe`, and turn it off again once every tenant table has its policy.

## Configuration

`AddYafHttp(http => http.AddAuthentication())` binds <xref:YAF.Http.Authentication.TenantResolutionOptions> from `TenantResolution` and validates it when the host starts; a wrong value stops the host and names the key.

| Key | Default | Meaning |
|---|---|---|
| `TenantResolution:Source` | `Header` | Where the tenant is read from: `Header`, `RouteSegment` or `Claim`. |
| `TenantResolution:Header` | `X-Tenant-Id` | The header that holds the tenant id. Must not be empty. |
| `TenantResolution:RouteParameter` | `tenantId` | The route value and query parameter that hold a tenant id; with `RouteSegment`, the source. Must not be empty. |
| `Auth:Jwt:Claims:Tenant` | `tenant` | The claim that holds the tenant, with `Claim` (see [Configuration](authentication.md#configuration) of authentication). |
| `ConnectionStrings:<name>` | none | The runtime role's connection string, which the service reads. |
| `ConnectionStrings:<name>-migrator` | none | The migrator role's connection string, which only the migrator reads. |
| `Postgres:Roles:<name>:Runtime` | none | The name of the runtime role the migrator grants and checks. Only the migrator reads it. |
| `Persistence:DisableRowLevelSecurity` | `false` | An unsafe option: when `true`, the migrator warns about a tenant table without row-level security instead of failing (see [Turning row-level security off](#turning-row-level-security-off)). Outside Development it needs `Security:AcknowledgedUnsafe`. |

The migrator throws an `InvalidOperationException` that names the key when its connection string or the runtime role's key is missing. For example, the migrator of the Catalog service, with placeholder values:

```json
{
  "ConnectionStrings": {
    "catalog-migrator": "Host=db.example.com;Database=catalog;Username=catalog_migrator;SSL Mode=VerifyFull"
  },
  "Postgres": {
    "Roles": {
      "catalog": { "Runtime": "catalog_runtime" }
    }
  }
}
```

There is no setting that switches the query filter off. `Persistence:DisableRowLevelSecurity` switches no policy off either: it only lets the migrator finish without one.

## Testing it

<xref:YAF.Testing.Integration.YafWebApplicationFactory%602> creates the app's database with three logins, as in production: a migrator that owns the database, a runtime role that may only connect and a maintenance role, none a superuser nor with `BYPASSRLS`. The app gets the runtime login as `ConnectionStrings:<name>` and the maintenance login as `ConnectionStrings:<name>-maintenance`, and the factory runs the app's migrator once, which migrates, grants and checks the isolation as in a deployment. A missing policy fails the factory's start. `NewTenant()` gives each test a tenant of its own, and `SeedAsync(tenant, actor, seed)` runs a test's own work in that tenant as the runtime role. The sample's host:

[!code-csharp[](../../samples/conference/tests/Catalog/Api.IntegrationTests/CatalogApiHost.cs#host)]

The sample's `TenantIsolationTests` show the three tests every service has:

- **Not visible is not found.** A session created in one tenant is fetched by a user who holds every sessions permission in another tenant, and the answer is `404` with `catalog.session.not_found`.
- **Every tenant table is protected.** <xref:YAF.Testing.Integration.Security.RowLevelSecurityAssert>`.AllTenantTablesProtectedAsync(db)` reads the catalog and fails, with a <xref:YAF.Testing.YafAssertionException> that names every table and what it lacks, unless each tenant-owned table of the context's model has row-level security enabled and forced and the policy `yaf_tenant`.
- **The runtime role without settings sees nothing.** A plain connection with the app's connection string, outside YAF, checks that `current_user` is the runtime role and that `SELECT count(*) FROM sessions` is 0 after a session was stored.

The cross-tenant request suite, <xref:YAF.Testing.Integration.Security.CrossTenantRequests%602>, sends every endpoint that needs a permission four requests that name the wrong tenant: none, a malformed one, one in which the user holds no grant, and the user's own tenant with another one in the address. Each must be refused with the framework's error, and no row of the app's tables may change, except rows the refusals append to the security events table, which name only the suite's tenants. The leases table `yaf_leases` is not compared: it holds the names of the service's locks and their instants, no tenant's data, and has no row-level security policy, and a singleton worker renews its lease while the requests run. It sends the tenant in the header and refuses to run for another source. The sample's `CatalogCrossTenantRequests` inherits it; [Testing it](authorization.md#testing-it) in the authorization article lists it with the other suites.

- Run `TenantIsolationTests`' three kinds of test and the cross-tenant request suite against every service.
- Use a tenant of your own per test, from `NewTenant()`.
- Test a tenant refusal by its status and its `code`, and a write to another tenant by its `tenant.violation` event.
- Run the startup guard suite, `StartupGuards`, against every service: in Production it proves that the app refuses to start with `Persistence:DisableRowLevelSecurity` on and not acknowledged (see [Startup guards](testing.md#startup-guards)).
