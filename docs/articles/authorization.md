# Authorization

Authorization decides what the caller of a request may do. Who the caller is was settled before, by [authentication](authentication.md), and is the actor of the request's execution context. A YAF service declares access once, on the request type, and checks it twice: at the HTTP edge, before the endpoint runs, and in the application pipeline, before the handler runs. Nothing is allowed that was not declared.

The types live in `YAF.Application`, in the namespace `YAF.Application.Authorization`, and the edge check in `YAF.Http`, in `YAF.Http.Authorization`. The edge check is ASP.NET Core authorization; YAF adds its requirement and its policies to it and does not replace it.

This release does not publish the capability catalogue over HTTP: the endpoint `GET /capabilities` of the specification is not built yet.

## Markers

Every request type carries exactly one of four markers, each an attribute of `YAF.Application.Authorization`:

| Marker | Who may send the request |
|---|---|
| <xref:YAF.Application.Authorization.RequiresPermissionAttribute> `(feature, permission)` | An authenticated caller who holds that permission in the request's tenant |
| <xref:YAF.Application.Authorization.UserScopedAttribute> | Any authenticated user. The request needs no tenant and acts on the caller's own data; it cannot require a tenant permission |
| <xref:YAF.Application.Authorization.AllowAnonymousRequestAttribute> | Anyone, also a caller without a token. Only for data that is public by design |
| <xref:YAF.Application.Authorization.SystemOnlyAttribute> | Only the service's system actor: consumers, jobs, cron handlers and process managers. It cannot be mapped to an endpoint |

A marker is not inherited: each concrete request declares its own. In the sample's Catalog service, publishing a session needs the privileged permission `sessions.publish`:

[!code-csharp[](../../samples/conference/src/Services/Catalog/Application/Sessions/PublishSession/PublishSessionCommand.cs#command)]

The public programme is open to anyone:

[!code-csharp[](../../samples/conference/src/Services/Catalog/Application/Sessions/GetPublicProgramme/GetPublicProgrammeQuery.cs#query)]

A request without a marker, or with more than one, is refused with `core.authorization.undeclared` whoever sends it, and the architecture rules of `YAF.Testing` report it (see [Architecture rules](testing.md#architecture-rules)).

## Capabilities

A permission belongs to a feature, and the features of a service are declared in code, in a capability catalogue: a class that implements <xref:YAF.Application.Authorization.ICapabilityCatalog> and holds each <xref:YAF.Application.Authorization.Feature> in a public static field. `Feature.Define` takes the feature's name and its permissions, each made with `Permission.Define(name, privileged)`. The Catalog's catalogue:

[!code-csharp[](../../samples/conference/src/Services/Catalog/Application/Authorization/Capabilities.cs#capabilities)]

The service registers its catalogue with `AddCapabilities<TCatalog>()` when it adds the application layer:

[!code-csharp[](../../samples/conference/src/Services/Catalog/Application/ApplicationModule.cs#add-application)]

The catalogue is read once, then. A feature name is lower-case letters, digits and `-`; a permission name may also hold `.`. A name that breaks this, a feature declared twice, a permission declared twice in one feature or a field that is `null` makes `AddCapabilities` throw an `InvalidOperationException` that names every fault of the catalogue, and the service does not start. <xref:YAF.Application.Authorization.ICapabilityProvider> lists the registered features and finds a permission by its pair.

YAF registers one feature of its own, `yaf`, whether a catalogue is registered or not. Its one permission, `cross-tenant`, is privileged and lets a user open a cross-tenant elevation (see [Elevation](#elevation)). An app cannot declare a feature named `yaf`.

Analyzer `YAF4003` reports a `[RequiresPermission]` whose pair no capability catalogue of the same project declares. The pair `yaf`, `cross-tenant` is always known to it.

### Privileged permissions

A permission declared with `privileged: true` grants broad or irreversible power. Three things set it apart:

- It is never answered from the privilege cache. The privilege source is asked on every request that needs it, so revoking it takes effect at the next request.
- Each use records the security event `authz.privileged_used`, with the pair as its reason.
- It may require a stronger sign-in. When `Auth:StepUp:RequiredAmr` lists methods, the actor must have authenticated with one of them (the token's `amr`); when `Auth:StepUp:RequiredAcr` lists context classes, the actor's (the token's `acr`) must be one of them. Otherwise the request is refused with `core.authorization.step_up_required`. Both lists are empty by default, and an ordinary permission is never affected.

## Grants: the privilege source

Who holds which permission in which tenant is the app's business. An app keeps its grants where it likes and exposes them through one <xref:YAF.Application.Authorization.IPrivilegeSource>: given a principal and a tenant, `GetPermissionsAsync` returns the set of <xref:YAF.Application.Authorization.PermissionGrant> values, each a feature and a permission as a marker names them. A principal with no grant in the tenant gets an empty set. A source that cannot answer throws, and the check denies.

It is the one extension point an app must implement. `UseYafHttp()` refuses to start a host that has no `IPrivilegeSource`, with an `InvalidOperationException` that says what is missing; there is no setting that skips the check. The sample's Catalog service keeps no grants of its own: it registers a stand-in, `DevelopmentPrivilegeSource`, which reads the grants from configuration, in the Development environment only. In any other environment the Catalog host does not start until a real source is registered. [Required extension points](authentication.md#required-extension-points) shows the stand-in and the check.

### The permission evaluator

The checks do not call the source directly. They ask <xref:YAF.Application.Authorization.IPermissionEvaluator>, which `AddYafApplication` registers per scope:

- `HoldsAsync` answers whether a principal holds one permission in a tenant; `HasAnyAsync` whether it holds any. The middleware that begins the execution context uses the second to refuse a tenant in which the caller holds no grant.
- The system principal holds every permission and an anonymous one none, without a lookup.
- An ordinary permission is answered from the privilege cache: the grants of each principal in each tenant, as the source last returned them. Within `Authorization:PrivilegeCache:Lifetime`, 60 seconds by default, the cache answers. After it, the source is asked again.
- When that lookup fails, cached grants still answer for `Authorization:PrivilegeCache:StaleOnError` more, 30 seconds by default. Beyond that a failed lookup denies.
- A privileged permission is always asked of the source, and a failed lookup denies at once.

When an app changes a user's grants, it calls `Evict(userId)` on <xref:YAF.Application.Authorization.IPrivilegeCacheInvalidator>. The user's cached grants in every tenant are dropped, and the next check asks the source.

## The two checks

**At the edge.** An endpoint takes its check from the request it dispatches. `MapYafGet<TRequest>`, `MapYafPost<TRequest>` and the other `MapYaf*` helpers, and `.Dispatches<TRequest>()` on any endpoint, read the request type's marker when the endpoint is mapped:

- `[RequiresPermission]` becomes a <xref:YAF.Http.Authorization.RequirePermissionAttribute> with the same pair;
- `[UserScoped]` becomes a policy that needs an authenticated caller;
- `[AllowAnonymousRequest]` becomes ASP.NET Core's `[AllowAnonymous]`;
- `[SystemOnly]`, no marker or more than one throws an `InvalidOperationException`, and the endpoint is not mapped.

The Catalog's publish endpoint names its request once, in `MapYafPost<PublishSessionCommand>`, and repeats no permission:

[!code-csharp[](../../samples/conference/src/Services/Catalog/Api/Sessions/PublishSessionEndpoint.cs#publish-endpoint)]

The permission is checked with the permission evaluator, for the actor and the tenant of the request's execution context. A caller who does not hold it, or a request without a tenant, is refused with `403`; an anonymous caller is challenged with `401`. Write `[RequirePermission(feature, permission)]`, or call `.RequirePermission(feature, permission)`, by hand only on an endpoint that dispatches no request, such as a file download.

Nothing is open by default. Once `AddAuthentication()` has been called, `AddYafHttp(configure)` sets the fallback policy: an endpoint that declares no authorization needs an authenticated caller and is then refused with `403`. A group made with `MapYafGroup` denies the same way unless its endpoint declares its own access.

**In the pipeline.** The default pipeline runs <xref:YAF.Application.Authorization.AuthorizationMiddleware%602> after the telemetry and the exception boundary and before the input guard and validation (see [The pipeline](application-pipeline.md#the-pipeline)). It reads the request type's marker once per type and decides, in this order:

| Case | Outcome |
|---|---|
| No marker, or more than one | `core.authorization.undeclared` |
| `[AllowAnonymousRequest]` | passes |
| `[SystemOnly]` | passes for the system actor, else `core.authorization.system_only` |
| The system actor on any other request | `core.authorization.system_actor` |
| An anonymous actor | `core.authorization.unauthenticated` |
| `[UserScoped]` | passes |
| `[RequiresPermission]` without a tenant | `core.authorization.tenant_required` |
| `[RequiresPermission]`, permission not held | `core.authorization.forbidden` |
| `[RequiresPermission]`, privileged, step-up not met | `core.authorization.step_up_required` |

A refusal is a failed result with the error, and the handler does not run; over HTTP it becomes a problem document (see [Failures](http-minimal-apis.md#failures)). A stream query is checked by its own marker. The codes are in <xref:YAF.Application.Authorization.AuthorizationErrors>.

Both checks run on every request that comes through HTTP. The pipeline's check is the one that also covers consumers, jobs and every other entry point.

### Actor and initiator

A decision is always made on the execution context's actor. Over HTTP the actor is the authenticated caller. In asynchronous work the actor is the service's system principal, which may send only `[SystemOnly]` requests; the user who started the work travels as the initiator and is used for audit and correlation, never for a permission check. A handler that needs that user's present rights asks the `IPrivilegeSource` for the initiator itself.

### One resource

A marker decides whether a caller may send a request at all. Whether the caller may touch one particular resource, such as one registration, is decided in the handler, after it has loaded the resource, by an <xref:YAF.Application.Authorization.IResourceAuthorizer%601>. Its `AuthorizeAsync` returns a success or the failure for the handler to return. The rule is the service's; YAF gives the hook. The sample does not use one yet.

## Elevation

Persistence shows a request only the rows of its tenant. A request that must read across tenants opens a cross-tenant elevation with <xref:YAF.Application.Authorization.ITenantElevation>, the only way to widen tenant visibility:

- `CrossTenantAsync(reason, ct)` opens it for the current scope when the actor is the system principal or holds `yaf.cross-tenant` in its current tenant. The reason must not be empty.
- It records `elevation.started` with the reason, and `elevation.ended` when the returned scope is disposed.
- An actor who may not elevate gets an <xref:YAF.Application.Authorization.ElevationDeniedException>, `authz.denied` is recorded, and the exception boundary turns it into `core.authorization.forbidden`.
- Elevations do not nest: opening a second one in the same scope throws an `InvalidOperationException`.

The sample's operator report requires `yaf.cross-tenant` by its marker and counts the sessions of every tenant inside an elevation, kept as narrow as the one read:

[!code-csharp[](../../samples/conference/src/Services/Catalog/Application/Sessions/CountSessionsAcrossTenants/CountSessionsAcrossTenantsQuery.cs#query)]

[!code-csharp[](../../samples/conference/src/Services/Catalog/Application/Sessions/CountSessionsAcrossTenants/CountSessionsAcrossTenantsHandler.cs#elevation)]

The endpoint attribute <xref:YAF.Http.Authorization.CrossTenantAttribute>, or `.CrossTenant()`, is something else. It lets the route or the query name a tenant other than the request's and grants nothing: the handler still sees one tenant unless it elevates.

## Security events and metrics

Every refusal records the security event `authz.denied`, with the request's name and the error code as its reason:

- in the pipeline, by the authorization middleware; a request without a marker also records `authz.undeclared_request`;
- at the edge, when ASP.NET Core authorization refuses with `403`, the refusal of the fallback policy included; the event names the request the endpoint dispatches, else the endpoint;
- at the edge, by tenant resolution, when the caller holds no grant in the named tenant;
- by the elevation, when the actor may not elevate.

A challenge with `401` records no `authz.denied`. A privileged permission that passes records `authz.privileged_used`. Each decision of the pipeline also adds one to the counter `yaf.authz.decisions` of meter `YAF.Application`, with the tag `outcome`: `allowed`, or the last segment of the refusal's code, such as `forbidden`.

## Rules

1. Every request type carries exactly one marker. Choose `[AllowAnonymousRequest]` only for data that is public by design.
2. Declare access on the request, never again on its endpoint: map it with `MapYaf*<TRequest>` or `.Dispatches<TRequest>()`. Write `[RequirePermission]` by hand only on an endpoint that dispatches no request.
3. Declare every permission in the service's capability catalogue (`YAF4003`). Mark a permission `privileged: true` when it grants broad or irreversible power.
4. Register an `IPrivilegeSource`; a host without one does not start. A development stand-in, such as the sample's, is registered in Development only.
5. Call `IPrivilegeCacheInvalidator.Evict` when the app changes a user's grants.
6. Decide on the actor, never on the initiator. Asynchronous work sends `[SystemOnly]` requests only.
7. Check access to one resource in the handler, with an `IResourceAuthorizer<TResource>`.
8. Widen tenant visibility only with `ITenantElevation.CrossTenantAsync`, with a reason, and dispose it as soon as the read is done.
9. Assert on the error code of a refusal, never on its message.

## Configuration

`AddYafApplication` binds <xref:YAF.Application.Authorization.PrivilegeCacheOptions> and <xref:YAF.Application.Authorization.StepUpOptions> from the host's configuration. A value that does not parse or is out of range stops the host at startup with a message that names the key.

| Key | Default | Meaning |
|---|---|---|
| `Authorization:PrivilegeCache:Lifetime` | `00:01:00` | How long the grants of a principal in a tenant are used without asking the privilege source again. A positive time span. |
| `Authorization:PrivilegeCache:StaleOnError` | `00:00:30` | How long after the lifetime cached grants still answer while the source fails. Zero or more. |
| `Authorization:PrivilegeCache:MaxEntries` | `10000` | How many principal and tenant pairs the cache holds. When it is full, the entry stored first goes. At least 1. |
| `Auth:StepUp:RequiredAmr` | none | The authentication methods of which a privileged permission needs at least one. |
| `Auth:StepUp:RequiredAcr` | none | The authentication context classes of which a privileged permission needs one. |

The capability catalogue is code, not configuration. The sample's `DevelopmentPrivileges` section belongs to its stand-in, not to YAF.

## Testing it

<xref:YAF.Testing.Integration.YafWebApplicationFactory%602> replaces the app's privilege source with its own, so a test grants in code what the app would read from its store. `Auth.User(user).InTenant(tenant).With(...)` grants permissions of the catalogue, `Revoke(...)` takes them away, and `client.As(user, tenant)` sends the requests as that user (see [Testing it](authentication.md#testing-it) in the authentication article). The factory's `SecurityEvents` lists the events the app recorded, so a test can check `authz.denied` or `elevation.started`. Its `Clock` moves the privilege cache's time.

`YAF.Testing.Integration.Security` has three authorization suites. A test class inherits each and names the app; the sample's are in `samples/conference/tests/Catalog/Api.IntegrationTests/Security/`.

- **The authorization inventory**, <xref:YAF.Testing.Integration.Security.AuthorizationInventory%602>, lists every endpoint with its access, one line per endpoint and method: the method, the route, the access (`anonymous`, `permission`, `authenticated`, `policy` or `undeclared`), the permissions and the request. It compares the list with `authorization.approved.txt` next to the derived suite, and fails on an endpoint that declares no access and on one whose access differs from its request's marker. When the inventory changes on purpose, read the listed lines, replace the approved file with the received file beside it, and commit both changes together.
- **Privilege revocation**, <xref:YAF.Testing.Integration.Security.PrivilegeRevocation%602>, revokes a permission at the source after a request has warmed the cache. A privileged permission must be refused on the next request; an ordinary one once the cache's lifetime has passed on the test clock, or at once after `Evict`. The derived class names one permission of each kind and a request that needs it; the sample's uses `sessions.publish` and `sessions.view`.
- **Cross-tenant requests**, <xref:YAF.Testing.Integration.Security.CrossTenantRequests%602>, sends every endpoint that needs a permission four requests that name the wrong tenant: none, a malformed one, one in which the user holds no grant, and an address that names another tenant. Each must be refused with the framework's error, and no row of the app's tables may change, except rows the refusals append to the security events table, which name only the suite's tenants. The leases table `yaf_leases` is not compared: it holds the names of the service's locks and their instants, no tenant's data, and has no row-level security policy, and a singleton worker renews its lease while the requests run.

- Run the three suites against every service, together with the token attack suite.
- Test each refusal by its status and its `code`, and a privileged action by its `authz.privileged_used` event.
- Use a user and a tenant of your own per test.
