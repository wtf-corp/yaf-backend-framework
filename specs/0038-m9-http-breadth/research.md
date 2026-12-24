# 0038 — The HTTP breadth (M9, first part): research

What the plan relies on outside this repository's own code, checked on 2026-12-22. No new package: everything below is in the ASP.NET Core shared framework or in .NET's base library, which ADR-0003's row for `YAF.Http` and the Controllers/MinimalApis packages already allows.

## 1. Versions checked

- SDK 11.0.101 (`global.json` asks for 11.0.100 with `latestFeature`); runtime `Microsoft.NETCore.App` 11.0.1 and shared framework `Microsoft.AspNetCore.App` 11.0.1 (informational version `11.0.1+d203efbcc95e6e682202de9bfe890a1bfd20a3f9`).
- Method: a throwaway `net11.0` web project outside the repository, which reflected over the shared framework and ran two small hosts. Its output is quoted below. Nothing of it is committed.
- ASP.NET Core source, branch `main` of `dotnet/aspnetcore`, file `src/Middleware/RateLimiting/src/RateLimitingMiddleware.cs`, read on 2026-12-22 (§4).
- PostgreSQL: the image `postgres:19` of `YafPostgreSqlFixture`; advisory locks as this repository already uses them (§7).

## 2. System.Text.Json (strict request JSON, `08` §3)

On `JsonSerializerOptions` (11.0.1): `AllowDuplicateProperties` (bool, default `true`), `UnmappedMemberHandling` (`JsonUnmappedMemberHandling`), `MaxDepth` (int, default `0`, which means 64), `RespectNullableAnnotations`, `RespectRequiredConstructorParameters`. All four of `08` §3 that concern reading map to a setting: `UnmappedMemberHandling = Disallow`, `AllowDuplicateProperties = false`, `MaxDepth = 32`. They act on deserialization only, so setting them on the one options object of a host leaves responses as they are.

`HttpRequestJsonExtensions.HasJsonContentType(HttpRequest)` returns `true` for `application/merge-patch+json` (probe: a `DefaultHttpContext` with that content type). Minimal APIs and MVC therefore read a merge patch body with the same options as any JSON body (T21).

## 3. MVC (the controllers package, T35–T38)

- `MvcOptions.Conventions` (`IList<IApplicationModelConvention>`); `IActionModelConvention`; `ActionModel.Selectors` (`IList<SelectorModel>`), `ActionModel.ActionMethod` (`MethodInfo`), `ActionModel.Controller`, `ActionModel.Filters`; `SelectorModel.EndpointMetadata` (`IList<object>`). An action convention can therefore add endpoint metadata, `DispatchedRequest` and the edge check among it, per selector (T37).
- `ApiBehaviorOptions.InvalidModelStateResponseFactory` exists: an `[ApiController]` action whose model state is invalid (a body that does not bind, an unknown member under `Disallow`) can answer with YAF's `core.request.malformed` problem instead of MVC's validation problem (T35).
- `Microsoft.AspNetCore.Mvc.JsonOptions.JsonSerializerOptions` is MVC's own options object, separate from minimal APIs' `Microsoft.AspNetCore.Http.Json.JsonOptions.SerializerOptions`: `AddYafControllers` sets the same settings on it (T35).
- `Microsoft.AspNetCore.Mvc.ModelBinding.Binders.TryParseModelBinderProvider` is in `Microsoft.AspNetCore.Mvc.Core`: a type with a static `TryParse` binds from a header in MVC as in minimal APIs, which is how `IfMatch` binds in both styles (T32).
- `Ok<T>` and the other typed results implement `IResult`, not `IActionResult` (probe). `YafControllerBase.Send*` returns `Task<IActionResult>` (`08` §2), so it wraps the `IResult` of `HttpResultMapper` in an `IActionResult` that executes it (T35).
- `ControllerBase.Problem(...)` exists; YAF does not use it, so that both styles take the problem document from `IProblemDetailsMapper`.

## 4. Rate limiting (`08` §6, T28–T30)

In the shared framework: `Microsoft.AspNetCore.RateLimiting.dll` and `System.Threading.RateLimiting.dll`. Members found: `RateLimiterOptions.GlobalLimiter`, `.RejectionStatusCode`, `.OnRejected` (`Func<OnRejectedContext, CancellationToken, ValueTask>`), `.AddPolicy<TPartitionKey>(name, Func<HttpContext, RateLimitPartition<TPartitionKey>>)`; `OnRejectedContext.HttpContext`, `.Lease`; `RateLimitPartition.GetTokenBucketLimiter`, `.GetFixedWindowLimiter`; `PartitionedRateLimiter.Create`, `.CreateChained`; `MetadataName.RetryAfter` (`MetadataName<TimeSpan>`); `RequireRateLimiting(name)` and `DisableRateLimiting()` on endpoint convention builders.

From `RateLimitingMiddleware.cs` (source, `main`):

- An endpoint with `DisableRateLimitingAttribute` metadata goes straight to the next middleware, so it also skips the global limiter.
- Without `EnableRateLimitingAttribute` only the global limiter applies.
- The middleware sets `RejectionStatusCode` and then calls `OnRejected`, which may change the response. It sets **no** `Retry-After`: YAF's `OnRejected` writes it from the lease's `MetadataName.RetryAfter` and writes the problem document (T28).

## 5. Request limits, timeouts, forwarded headers, HSTS, CORS (`08` §1, §6; T23–T26)

- `IHttpMaxRequestBodySizeFeature.MaxRequestBodySize` (`long?`) and `.IsReadOnly`; `IRequestSizeLimitMetadata.MaxRequestBodySize`; `RequestSizeLimitAttribute(long)`. A middleware early in the pipeline can set the default limit of 1 MB, and an endpoint's `[RequestSizeLimit]` still overrides it (T23).
- `AddRequestTimeouts(Action<RequestTimeoutOptions>)`, `UseRequestTimeouts()`; `RequestTimeoutOptions.DefaultPolicy`, `.Policies`, `.AddPolicy`; `RequestTimeoutPolicy.Timeout`, `.TimeoutStatusCode`, `.WriteTimeoutResponse`; `RequestTimeoutAttribute(int)` and `(string)`; `IHttpRequestTimeoutFeature.RequestTimeoutToken`. The default policy can answer `503` with the problem `core.request.timeout`, and the exception handler can tell a timeout from a client's cancellation through the feature (T23).
- `ForwardedHeadersOptions`: `KnownProxies` (`IList<IPAddress>`), `KnownIPNetworks` (`IList<System.Net.IPNetwork>`), `ForwardedHeaders` (default `None`), `ForwardLimit` (default 1). `KnownNetworks` is obsolete ("Please use KnownIPNetworks instead", aka.ms/aspnet/deprecate/005). **The defaults trust loopback**: `KnownProxies` holds `::1` and `KnownIPNetworks` `127.0.0.0/8`. `08` §6 says "nothing trusted by default", so T24 clears both lists before it adds `Http:TrustedProxies` and `Http:TrustedNetworks`.
- `HstsOptions`: `MaxAge` (default 30 days), `IncludeSubDomains` (default `false`), `Preload`, `ExcludedHosts` (default `localhost`, `127.0.0.1`, `[::1]`). `08` §6 wants one year with subdomains, so T25 sets both.
- `CorsPolicyBuilder.WithOrigins`, `.AllowCredentials`, `.DisallowCredentials`, `.SetPreflightMaxAge` exist (T26).
- `KestrelServerOptions.AddServerHeader` exists; `08` §6 "`Server` header removed" sets it to `false` (T22).

## 6. The pipeline and its check at startup (`08` §1; T27)

- An `IStartupFilter` registered in the services of a `WebApplication` runs when the host starts and wraps the app's own pipeline: the probe's filter logged `filter-before-next > filter-after-next` during `StartAsync`, after the app's `Use` calls. So a filter can check, after `next(app)`, what `UseYafHttp` recorded.
- `UseAuthentication()` sets the key `__AuthenticationMiddlewareSet` in `IApplicationBuilder.Properties`, and `UseAuthorization()` the key `__AuthorizationMiddlewareSet`. `UseCors`, `UseRateLimiter` and `UseRequestTimeouts` set no key (probe, which listed the keys after each call).
- A `WebApplication` adds authentication and authorization by itself when the app does not: an endpoint with `[Authorize]` answered `401` in a host that registered a scheme and never called `UseAuthorization` (probe). Once `UseYafHttp` has called both, the keys are set and the host adds nothing. A key already set when `UseYafHttp` begins means the app called the platform's method first, outside YAF's order; T27 refuses that start.

## 7. PostgreSQL advisory locks (idempotency in progress, T14)

`pg_try_advisory_xact_lock` takes a lock that ends with the transaction and returns at once with `false` when another transaction holds it. This repository already relies on it in `src/Persistence.EfCore.PostgreSql/Audit/CommitSafeAuditRowSource.cs`. A transaction-scoped lock works through a transaction-mode pooler, unlike a session lock (`05` §10; ADR-0046). The two-key form `pg_try_advisory_xact_lock(int, int)` gives the idempotency claim a key space of its own (a constant class id and a hash of tenant and key), apart from the single-key locks of the sealer and the migrator. Source: PostgreSQL documentation, "Advisory Lock Functions" (`https://www.postgresql.org/docs/current/functions-admin.html#FUNCTIONS-ADVISORY-LOCKS`).

## 8. Server-sent events and Data Protection (for the later plans)

Recorded so the next plans need not look again; nothing in this plan uses them.

- `TypedResults.ServerSentEvents<T>(IAsyncEnumerable<T>, string?)` and the overload over `IAsyncEnumerable<System.Net.ServerSentEvents.SseItem<T>>` exist; `SseItem<T>` has `Data`, `EventType`, `EventId`, `ReconnectionInterval` (`GET /notifications`, plan 0039).
- `Microsoft.AspNetCore.DataProtection.EphemeralDataProtectionProvider` is public; `EphemeralXmlRepository` is internal. `KeyManagementOptions.XmlRepository` and `.XmlEncryptor` are public. How to tell ephemeral keys apart at startup is left to plan 0040, which must read the source of `KeyManagementOptionsSetup` for 11.0.

## 9. Trace response (`08` §3 row "Tracing", T57)

Verified on 2026-12-23 against the installed shared framework 11.0.1 and the sources named.

- The platform writes no `traceresponse`. The string, in UTF-8 or UTF-16, occurs in no assembly of `Microsoft.AspNetCore.App` 11.0.1 or `Microsoft.NETCore.App` 11.0.1 (a byte search of every `*.dll`); `traceparent` occurs in `Microsoft.Net.Http.Headers.dll` (`HeaderNames.TraceParent`) and `System.Diagnostics.DiagnosticSource.dll` (the propagator). `HostingApplicationDiagnostics` (dotnet/aspnetcore, `src/Hosting/Hosting/src/Internal/HostingApplicationDiagnostics.cs`, main) reads the incoming headers through the propagator and sets `IHttpActivityFeature`; it writes no response header.
- The request's `Activity` exists only when an `ActivitySource` listener, an enabled `DiagnosticListener` or logging at `Critical` asks for one (`ActivityCreator.IsActivityCreated` in the same file), so T57 writes nothing when there is none.
- No W3C recommendation defines `traceresponse`: Trace Context Level 1 (REC) and the Level 2 drafts of 2022-09-29, 2023-04-06 and 2024-03-28 define only `traceparent` and `tracestate`; the working group's 2025 charter lists response headers as future work. YAF therefore uses the format of `traceparent` (`00-<trace id>-<span id>-<flags>`), with the span of the server's `Activity`.

## 10. A typed result for `304` (T58)

Verified on 2026-12-24 against the reference assemblies of the installed shared framework 11.0.1 (`Microsoft.AspNetCore.App.Ref/11.0.1/ref/net11.0/Microsoft.AspNetCore.Http.Results.xml`).

- `Microsoft.AspNetCore.Http.HttpResults` has no type and `TypedResults` no method for `304 Not Modified`: the documentation file names "NotModified" nowhere. `TypedResults.StatusCode(int)` returns a `StatusCodeHttpResult`, which T31's `HttpResultMapper.ToResponse<T>` returns for the `304`, so `Results<Ok<T>, StatusCodeHttpResult, ProblemHttpResult>` can hold every answer of the mapper for a value.
- `Ok<T>` and `ProblemHttpResult` implement `IEndpointMetadataProvider.PopulateMetadata`; `StatusCodeHttpResult` does not. The `304` therefore adds no response metadata to an endpoint, and the API document does not list it until plan 0039 decides how to describe it.
