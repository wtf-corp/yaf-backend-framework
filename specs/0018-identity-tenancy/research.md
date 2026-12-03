# 0018 — Identity and tenancy (M4): research

What the plan relies on and how it was checked. Probes were built on 2026-12-01 in a scratch folder outside the repository, against `origin/main` at 5c7ae1b, and are not committed. Package metadata was read from the nuget.org flat container (`https://api.nuget.org/v3-flatcontainer/<id>/index.json` and `…/<id>.nuspec`) on 2026-12-01.

## 1. Environment

- .NET SDK 11.0.100 (`dotnet --version`), `global.json` as on `main`.
- Docker 29.6.2 with the image `postgres:19`, the one `YafPostgreSqlFixture.Image` pins.
- Probe A (§2–§4): a web project with `Microsoft.AspNetCore.Authentication.JwtBearer` 11.0.0. It creates tokens with `JsonWebTokenHandler.CreateToken` and validates them with `JsonWebTokenHandler.ValidateTokenAsync`, the handler `JwtBearerOptions.TokenHandlers` holds by default.
- Probe B (§5–§9): a console app with `Npgsql.EntityFrameworkCore.PostgreSQL` 11.0.0 (EF Core 11.0.0, Npgsql 11.0.0, the versions `Directory.Packages.props` pins) against a `postgres:19` container. It creates a table owned by one role and reads and writes it as another role that is neither owner nor superuser.
- Probes D, E and F (§12, §13), built on 2026-12-02: a library with no package reference; a console app over the ASP.NET Core shared framework; a console app with the Npgsql provider against `postgres:19`.
- Probe C (§10): a library with `AnalysisLevel` `latest` and `AnalysisMode` `All` that declares the public names of this plan as stubs. It did not use the repository's `.editorconfig`, the banned API analyzer or the public API analyzer.

## 2. JWT bearer authentication is a NuGet package, not part of the shared framework

`Microsoft.AspNetCore.Authentication.JwtBearer` is not in `Microsoft.AspNetCore.App`. The stable version for .NET 11 is 11.0.0 (licence MIT). For `net11.0` it depends on `Microsoft.IdentityModel.Protocols.OpenIdConnect` 8.19.2, which brings `Microsoft.IdentityModel.Protocols`, `.Tokens`, `.JsonWebTokens`, `.Logging` and `.Abstractions` (all MIT, all from the same repository, AzureAD/azure-activedirectory-identitymodel-extensions-for-dotnet).

ADR-0003's row for `YAF.Http` allows "the ASP.NET Core shared framework, `Microsoft.AspNetCore.OpenApi`". `tests/Architecture.Tests/DependencyTests.cs` has a test that refuses exactly this package (`HttpDependencies_AspNetCoreNuGetPackage_IsRefused`, "a NuGet package is a new dependency that needs its ADR-0003 review, whatever its name"). So bearer authentication needs an ADR and a change of that test (plan, Q1).

Defaults of `JwtBearerOptions` 11.0.0, read from a new instance: `MapInboundClaims` is `true`, `UseSecurityTokenValidators` is `false`, `TokenHandlers` holds one `JsonWebTokenHandler`, `RequireHttpsMetadata` is `true`. `JsonWebTokenHandler.MaximumTokenSizeInBytes` is 256 000.

## 3. What strict validation refuses (probe A)

`TokenValidationParameters` with one RSA public key, `ValidAlgorithms` `RS256`, `ES256`, `PS256`, `ValidTypes` `JWT` and `at+jwt`, `ClockSkew` 60 s, `RequireSignedTokens` and `RequireExpirationTime`:

| Token | Result |
|---|---|
| Signed with the key, RS256 | valid |
| `alg` `none`, no signature | `SecurityTokenInvalidSignatureException` (IDX10504) |
| HS256, with the bytes of the RSA public key as the HMAC key (algorithm confusion) | `SecurityTokenInvalidSignatureException` (IDX10511) |
| RS256, signed with another RSA key under the same key id | `SecurityTokenInvalidSignatureException` (IDX10511) |
| `typ` `foo` | `SecurityTokenInvalidTypeException` (IDX10257) |
| Another issuer | `SecurityTokenInvalidIssuerException` (IDX10205) |
| Another audience | `SecurityTokenInvalidAudienceException` (IDX10214) |
| Expired five minutes ago | `SecurityTokenExpiredException` (IDX10223) |
| `nbf` five minutes ahead | `SecurityTokenNotYetValidException` (IDX10222) |

With `MapInboundClaims` `false` on the handler, the claims of a valid token keep their names: `aud`, `iss`, `exp`, `nbf`, `sub`, `iat`. The issuer of a token can be read before validation (`new JsonWebToken(token).Issuer`), which is what selecting a provider by issuer needs (`09` §3). A value read that way is used only to choose which provider validates the token.

Not probed: an OIDC metadata endpoint, `acr` and `amr`, and the size limit. T36 tests the first against an in-process metadata document, T13 the second, T50 the third.

## 4. `dotnet user-jwts` signs with a symmetric key

`dotnet user-jwts create --audience api` on SDK 11.0.100, in a project with a `UserSecretsId`:

- The token's header is `{"alg":"HS256","typ":"JWT"}`.
- It writes `Authentication:Schemes:Bearer:ValidAudiences` and `ValidIssuer` (`dotnet-user-jwts`) to `appsettings.Development.json`.
- It writes the signing key to user secrets under `Authentication:Schemes:Bearer:SigningKeys:0` (`Id`, `Issuer`, `Value`, `Length`).

`09` §3 says both that symmetric algorithms are refused and that a service run on its own uses `dotnet user-jwts`, whose key is trusted only in Development. The two cannot both hold as written (plan, Q2). The probe's secrets were cleared afterwards.

## 5. The policy of `05` §4 as PostgreSQL accepts it (probe B)

The policy text of `05` §4, `tenant_id = ANY ((SELECT string_to_array(current_setting('yaf.tenant_ids', true), ',')::uuid[]))`, fails when the first row is written: `42883: operator does not exist: uuid = uuid[]`. `ANY` followed by a parenthesised `SELECT` is the sub-query form, which compares `tenant_id` with each row of the sub-query, and that row is an array. With a cast around the scalar sub-query PostgreSQL takes the array form:

    USING (tenant_id = ANY ((SELECT string_to_array(current_setting('yaf.tenant_ids', true), ',')::uuid[])::uuid[])
           OR (SELECT current_setting('yaf.bypass_rls', true)) = 'on')

with the same expression as `WITH CHECK`. The settings are still read through scalar sub-selects, as `05` §4 asks. The two forms of `ANY` are in [PostgreSQL, Subquery Expressions](https://www.postgresql.org/docs/current/functions-subquery.html) and [Row and Array Comparisons](https://www.postgresql.org/docs/current/functions-comparisons.html). The probe did not measure how often the sub-selects run; T35 reads the plan of a query over many rows.

With that policy, `ENABLE` and `FORCE ROW LEVEL SECURITY`, and a login role that is neither the owner nor a superuser and has no `BYPASSRLS`:

| Case | Result |
|---|---|
| No setting, never set on the connection | 0 rows; `current_setting('yaf.tenant_ids', true)` is null |
| Insert without the setting | `42501: new row violates row-level security policy for table "items"` |
| After a transaction that set it locally | the setting is the empty string, not null; 0 rows, no cast error |
| `yaf.bypass_rls` `on`, set locally | rows of every tenant |

A superuser and, without `FORCE`, the table's owner are not subject to the policy ([Row Security Policies](https://www.postgresql.org/docs/current/ddl-rowsecurity.html)). The Testcontainers default user `postgres` is a superuser, so a test that connects with it proves nothing about row-level security. T20 gives the fixture a migrator and a runtime login.

## 6. Sending the settings with the first command (probe B)

[Npgsql, Basic usage](https://www.npgsql.org/doc/basic-usage.html) describes two ways to send several statements at once: `NpgsqlBatch`, and several statements separated by semicolons in one `CommandText`, which it calls legacy batching. It says of a batch that it "is automatically wrapped in an implicit transaction" when no transaction was begun. EF Core builds one `DbCommand` per query, so the prefix below uses the second way; the first row of the table shows that it gets the same implicit transaction.

Not verified: whether `BeginTransaction` reaches the server at once or together with the next command. The page does not say. The design does not depend on it; T35's round-trip test counts the commands the interceptor sends, not the packets.

| Case | Result |
|---|---|
| `SELECT set_config('yaf.tenant_ids', @ids, true), set_config('yaf.bypass_rls', @b, true); SELECT count(*) FROM items`, no explicit transaction | the second statement sees the first's settings; the next command on the connection sees none |
| `ExecuteNonQuery` of the prefix and an `UPDATE` of two rows | 2: the prefix's `SELECT` is not counted |
| `ExecuteScalar` of the prefix and a `SELECT count(*)` | the prefix's value, a tenant id. A scalar command needs its own handling |
| `SET TRANSACTION READ ONLY; SELECT set_config(…); INSERT …` without `BEGIN` | `25006: cannot execute INSERT in a read-only transaction` |
| The same after `BeginTransaction` | `25006` |
| Savepoint, then `set_config(…, true)`, then `ROLLBACK TO` the savepoint | the setting is back at its value before the savepoint. The interceptor has to send the settings again |

So one command can carry the access mode, the settings and the work, with or without an explicit transaction.

**EF Core through a command interceptor.** A `DbCommandInterceptor` that puts the prefix in front of `CommandText` in `ReaderExecutingAsync`, adds its parameter, and calls `NextResultAsync` on the reader in `ReaderExecutedAsync`:

- `ToListAsync`, `AnyAsync`, `CountAsync` return the right rows, with and without a transaction.
- `SaveChangesAsync` fails when its batch is the first command of the transaction: `DbUpdateConcurrencyException`, "expected to affect 1 row(s), but actually affected 0". The provider's `NpgsqlModificationCommandBatch.Consume` reads the rows affected of command *i* from `NpgsqlDataReader.Statements[i]` ([source, `main`](https://github.com/npgsql/efcore.pg/blob/main/src/EFCore.PG/Update/Internal/NpgsqlModificationCommandBatch.cs)), so a statement in front shifts every index. `NpgsqlDataReader` is sealed, so the reader cannot be wrapped.
- With the settings sent as a command of their own before such a batch (`eventData.CommandSource == CommandSource.SaveChanges`), the save writes its rows.

So the settings travel in the batch of the first command when that command is a query or raw SQL. A transaction whose first command is a `SaveChanges` batch costs one extra round trip (plan, deviation 3).

## 7. Named query filters over members of the context (probe B)

EF Core has named query filters since version 10: `HasQueryFilter("tenant", …)` and `HasQueryFilter("softDelete", …)` on one entity type, and `IgnoreQueryFilters(["tenant"])` to leave out one of them. A second unnamed `HasQueryFilter` replaces the first. A filter may name a member of the context, and where no context instance is at hand (an `IEntityTypeConfiguration<T>`) the documentation's way is a field of the context's type that the filter names ([EF Core, Global query filters](https://learn.microsoft.com/en-us/ef/core/querying/filters), read 2026-12-01). The same page warns that a filter on the principal end of a required navigation also removes the dependents an `Include` joins, unless both ends carry matching filters.

Probe B, on EF Core 11.0.0: a filter built in a helper outside the context, over a constant of the context being configured (`context.Tenants.Contains(i.TenantId)`, where `Tenants` is an internal property of a base class of the context), is evaluated against the context that runs the query. The same model returned tenant 1's row and, after the property changed, tenant 2's. That is the form `ApplyYafModel(this ModelBuilder, YafDbContext)` needs. `IgnoreQueryFilters(["tenant"])` left the other filter and the policy in force.

`IgnoreQueryFilters()` and `IgnoreQueryFilters(IReadOnlyCollection<string>)` are both in `BannedSymbols.txt` already.

## 8. Roles (documentation)

- `GRANT SELECT, INSERT, UPDATE, DELETE ON ALL TABLES IN SCHEMA …` covers the tables that exist; `ALTER DEFAULT PRIVILEGES FOR ROLE <owner> IN SCHEMA … GRANT … TO <role>` covers the tables that owner creates later ([GRANT](https://www.postgresql.org/docs/current/sql-grant.html), [ALTER DEFAULT PRIVILEGES](https://www.postgresql.org/docs/current/sql-alterdefaultprivileges.html)).
- `pg_roles` has `rolsuper` and `rolbypassrls`; `pg_class` has `relrowsecurity`, `relforcerowsecurity` and `relowner`; `pg_policies` lists each policy with `qual` and `with_check` ([System catalogs](https://www.postgresql.org/docs/current/catalogs.html), [pg_policies](https://www.postgresql.org/docs/current/view-pg-policies.html)).
- `pg_advisory_lock(key)` is held by the session until `pg_advisory_unlock` or the session's end ([Advisory Locks](https://www.postgresql.org/docs/current/explicit-locking.html#ADVISORY-LOCKS)). The migrator holds its own connection, which is not pooled through a transaction-mode pooler (`05` §10).
- Creating a role needs `CREATEROLE`; a role's password is a secret. Neither is probed; the plan's Q3 asks who creates the login roles.

## 9. What probe B did not check

- The interceptor with `ExecuteSqlRaw`, `ExecuteUpdate`, `ExecuteDelete` and scalar commands through EF Core. T30 tests each.
- The execution strategy's retry with the interceptor's state. T30 resets its state when a transaction ends, and T35 tests a retried unit of work.
- Two concurrent requests on one pooled connection. T35 runs them with `Maximum Pool Size=1`.
- `MigrateAsync` under a role that owns the schema and is not a superuser. T33 tests it.

## 10. Analyzer rules that this plan's names set off (probe C)

Stubs of the public types of the plan's delta, with every rule on:

| Rule | Where | Why it stays |
|---|---|---|
| CA1040 | `ICapabilityCatalog` | `04` §8 declares the catalogue as a class of static `Feature` fields behind a marker interface |
| CA1711 | `Permission` | `04` §8 names the type; the rule reserves the suffix for code-access permissions |

Nothing else was reported for: the four request markers, `Feature`, `IPrivilegeSource`, `IPermissionEvaluator`, `IPrivilegeCacheInvalidator`, `IResourceAuthorizer<TResource>`, `ITenantElevation`, `ElevationDeniedException`, the security event types, `MarkupAttribute`, `ITenantScope`, `RequirePermissionAttribute`, `CrossTenantAttribute`, `YafHttpBuilder`, `JwtAuthOptions`, `IUserIdResolver`, `TenantResolutionOptions`, `ControlAttribute`, `TestAuth`, `As`, `RowLevelSecurityAssert`, `SharedAcrossTenantsAttribute`, `MigratorWorker<TDbContext>`.

The same probe showed a limit of C#: `builder.Dispatches<TRequest>()` cannot also be generic in the builder's type, because a call names either all type arguments or none (CS0246, CS0699 on `TBuilder Dispatches<TRequest>(this TBuilder builder)`). The plan declares it on `RouteHandlerBuilder` and on `IEndpointConventionBuilder`.

## 11. What is left to the tickets

| Assumption | Checked by |
|---|---|
| `JwtBearerHandler` with a policy scheme that forwards by the token's issuer | T37 |
| `IAuthorizationMiddlewareResultHandler` writes the `401` and `403` problem documents; `IAuthorizationRequirementData` on endpoint metadata is enforced for minimal APIs | T42, T43 |
| `EndpointDataSource` lists every endpoint with its metadata, for the inventory and the cross-tenant suite | T51, T52 |
| A further analyzer rule on the real implementations | Fixed in code; a new exception is a plan update |

## 12. What `YAF.Application` can use without a package (probes D and E, 2026-12-02)

`YAF.Application` has no package reference (plan 0013, research §3). Probe D is a `net11.0` class library with no `PackageReference` and no `FrameworkReference`, built with SDK 11.0.100. It compiles, with 0 warnings:

- `services.AddOptions<T>().Configure<IServiceProvider>(…)`, `.Validate(…)` and `.ValidateOnStart()`; `IOptions<T>`;
- `provider.GetService<IConfiguration>()`, `configuration["A:B"]`, `configuration.GetSection("A:B").GetChildren()` and `IConfigurationSection.Value`;
- `ILoggerFactory.CreateLogger(string)`, `ILogger`, and a `[LoggerMessage]` partial method (the generator runs);
- `IMeterFactory.Create(string)` and `Counter<long>`;
- `IServiceProviderIsService.IsService(Type)`;
- `IHostedLifecycleService`, `services.AddHostedService<T>()`, `services.TryAddSingleton<T>()`.

With four more lines the same project fails:

| Line | Error |
|---|---|
| `services.AddLogging()` | CS1061: no such method on `IServiceCollection` |
| `services.AddMetrics()` | CS1061 |
| `services.AddOptions<T>().Bind(configuration)` | CS1061: no `Bind` on `OptionsBuilder<T>` |
| `services.Configure<T>(configuration)` | CS1503: an `IConfiguration` is not an `Action<T>` |

So the contracts are there and the implementations and the configuration binder are not. T6 takes the factories from the host, and T10 and T13 read configuration key by key.

Probe E asks a built provider's `IServiceProviderIsService` which builders register the two factories:

| Services of | `ILoggerFactory` | `IMeterFactory` |
|---|---|---|
| `new ServiceCollection()` | no | no |
| `Host.CreateEmptyApplicationBuilder(…)` | yes | yes |
| `Host.CreateApplicationBuilder()` | yes | yes |
| `WebApplication.CreateBuilder()` | yes | yes |
| `WebApplication.CreateEmptyBuilder(…)` | yes | yes |

So T6's startup check refuses no host that was built with a .NET host builder. It refuses a bare service collection that is started as a host, and the plan names the test hosts of that kind.

## 13. A save of one statement has no transaction (probe F, 2026-12-02)

Probe F saves through EF Core 11.0.0 and the Npgsql provider 11.0.0 with a command interceptor that prints `CommandEventData.CommandSource` and whether `DbCommand.Transaction` is set:

| `Database.AutoTransactionBehavior` | Save of one row | Save of two rows |
|---|---|---|
| `WhenNeeded` (the default) | `SaveChanges`, no transaction | `SaveChanges`, in a transaction |
| `Always`, set in the context's constructor | in a transaction | in a transaction |

`AutoTransactionBehavior` is a property of `DatabaseFacade`, so of each context instance; no method of `DbContextOptionsBuilder` sets it. Setting it in the constructor of the context took effect for the first save. A transaction-local setting sent as a command of its own beside a save without a transaction would be gone before the save runs (§6), which is why T30 sets `Always` in the constructor of `YafDbContext`.

## 14. Where a context finds the interceptors added to its options (2026-12-03)

T91's `EfQueryTransaction` looks for an `IQueryTransactionInterceptor` on its own context. Checked against Microsoft.EntityFrameworkCore 11.0.0, the version `Directory.Packages.props` pins through `Microsoft.EntityFrameworkCore.Relational` 11.0.0. Sources: the package's XML documentation (`lib/net11.0/Microsoft.EntityFrameworkCore.xml` in the local NuGet cache) and a throwaway console probe with Npgsql.EntityFrameworkCore.PostgreSQL 11.0.0, deleted afterwards.

- `CoreOptionsExtension.Interceptors` exists, of type `IEnumerable<IInterceptor>?`. Its documentation: "The options set from the `DbContextOptionsBuilder.AddInterceptors` method for scoped interceptors". A second property, `SingletonInterceptors`, holds those that implement `ISingletonInterceptor`; `TransactionScopeInterceptor` is a `DbCommandInterceptor` and is not one.
- A context reads it with `db.GetService<IDbContextOptions>().FindExtension<CoreOptionsExtension>()?.Interceptors`. `IDbContextOptions.FindExtension<TExtension>()` is documented in the same file, and `GetService<T>` is EF Core's `AccessorExtensions` method on `IInfrastructure<IServiceProvider>`.
- The probe registered one `DbCommandInterceptor` with `AddInterceptors`, as `AddYafPostgres` does, and another as an `IInterceptor` singleton in the application's service provider. `Interceptors` listed the first only, and `SingletonInterceptors` was empty. The documentation of `AddInterceptors` names one more source, interceptors that extensions register in EF Core's internal service provider; those are not in `CoreOptionsExtension` either. So the lookup finds only an interceptor added to the context's options. Without one, `EfQueryTransaction` sends its own `SET TRANSACTION READ ONLY` (fail closed).
- With the options built by `AddDbContext`'s callback, two scopes got two different interceptor instances, so the per-context state of `TransactionScopeInterceptor` is not shared between contexts.

