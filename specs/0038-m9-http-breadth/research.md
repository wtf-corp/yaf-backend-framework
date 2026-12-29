# 0038 — The HTTP breadth (M9, first part): research

What the plan relies on outside this repository's own code, checked on 2026-12-22. No new package: everything below is in the ASP.NET Core shared framework or in .NET's base library, which ADR-0003's row for `YAF.Http` and the Controllers/MinimalApis packages already allows.

## 1. Versions checked

- SDK 11.0.101 (`global.json` asks for 11.0.100 with `latestFeature`); runtime `Microsoft.NETCore.App` 11.0.1 and shared framework `Microsoft.AspNetCore.App` 11.0.1 (informational version `11.0.1+d203efbcc95e6e682202de9bfe890a1bfd20a3f9`).
- Method: a throwaway `net11.0` web project outside the repository, which reflected over the shared framework and ran two small hosts. Its output is quoted below. Nothing of it is committed.
- ASP.NET Core source, branch `main` of `dotnet/aspnetcore`, file `src/Middleware/RateLimiting/src/RateLimitingMiddleware.cs`, read on 2026-12-22 (§4).
- PostgreSQL: the image `postgres:19` of `YafPostgreSqlFixture`; advisory locks as this repository already uses them (§7).
- Testcontainers.PostgreSql 4.17.0 (tag `4.17.0`, commit `5edbe99a009d1d3bafaeec4ff4f45b85745b291f`), Npgsql 11.0.0 (tag `v11.0.0`, commit `4d174200ed48e3e3ab16419dbf84dd655da59de6`, the version `Npgsql.EntityFrameworkCore.PostgreSQL` 11.0.0 depends on) and Microsoft.AspNetCore.TestHost 11.0.0, on runtime 11.0.1 and Docker 29.10.2, read and probed on 2026-12-29 (§11).
- ASP.NET Core source at tags `v11.0.0` (commit `1def4cdc07dc10fc267136060e3ef5c1a96d4a99`) and `v11.0.1` (commit `eaa350d1b3433cb72cdc1c80529274914e73374e`) of `dotnet/aspnetcore`, read through the GitHub API on 2026-12-29 (§12). The machine has both shared frameworks; `global.json` asks for SDK 11.0.100.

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

## 11. TLS on the test database, and `TestServer`'s body limit (T61, T63, T62)

Checked on 2026-12-29: the source at the tags of §1, read through the GitHub API, and a probe. The probe was a throwaway `net11.0` console project outside the repository, referencing Testcontainers.PostgreSql 4.17.0, Npgsql 11.0.0 and Microsoft.AspNetCore.TestHost 11.0.0. It generated a CA and a server certificate with `CertificateRequest`, started `postgres:19` with TLS and connected in each mode below. Nothing of it is committed.

**Testcontainers.PostgreSql 4.17.0** (`src/Testcontainers.PostgreSql/PostgreSqlBuilder.cs`):

- `WithSsl` takes **file paths**, not PEM content: `public override PostgreSqlBuilder WithSsl(FilePath certificateFilePath, FilePath certificateKeyFilePath)` (line 140), `WithSsl(string certificateFilePath, string certificateKeyFilePath, string caCertificateFilePath)` (line 153) and `WithSsl(FilePath, FilePath, FilePath)` (line 165). The probe called `WithSsl(string, string)`, an overload of the base builder that the package's XML documentation does not list; it compiled and worked.
- `Build` maps the files to `/etc/ssl/postgresql/server.crt` and `server.key` and adds `-c ssl=on`, `-c ssl_cert_file=/var/run/postgresql/ssl/server.crt` and `-c ssl_key_file=…/server.key` (lines 183–187); `ssl_ca_file` only when a CA is given (lines 190–194).
- When the image keeps its own entrypoint, it runs `install -d /var/run/postgresql/ssl; install -m 600 /etc/ssl/postgresql/* /var/run/postgresql/ssl; if [ "$(id -u)" = 0 ]; then chown -R postgres /var/run/postgresql/ssl; fi; exec docker-entrypoint.sh "$@"` (line 34, set at line 209). The comment above it says why: PostgreSQL accepts a key only with mode 0600 owned by the server's user, or 0640 owned by root. The probe's log shows the key copied in with mode 0644, and the server then started with TLS.
- **No SSL mode in the connection string.** `PostgreSqlContainer.GetConnectionString()` (`src/Testcontainers.PostgreSql/PostgreSqlContainer.cs`, lines 23–31) writes only `Host`, `Port`, `Database`, `Username` and `Password`. The probe read `Host=127.0.0.1`, no `SSL Mode` key, so Npgsql's default `Prefer`.

**Npgsql 11.0.0:**

- `NpgsqlConnectionStringBuilder.RootCertificate`, keyword `Root Certificate`, is "Location of a CA certificate used to validate the server certificate" (`src/Npgsql/NpgsqlConnectionStringBuilder.cs`, lines 559–562). It is a path.
- With `VerifyCA` or `VerifyFull` and a root certificate, `SslRootValidation` (`src/Npgsql/Internal/NpgsqlConnector.cs`, lines 1869–1906) imports the PEM file, puts it in `CustomTrustStore` with `X509ChainTrustMode.CustomRootTrust` and builds the chain. The client therefore trusts the given CA alone, not the machine's store.
- For `VerifyFull` it refuses on `SslPolicyErrors.RemoteCertificateNameMismatch` (line 1879). `SslStream` computes that from `TargetHost = host` (line 1176), the connection string's `Host`.

**The host-name check, probed** (server certificate signed by the generated CA; subject `CN=localhost`):

| Subject alternative names | `Host` | Root certificate | Result |
|---|---|---|---|
| DNS `localhost`, IP `127.0.0.1`, IP `::1` | `127.0.0.1` | the CA | opened, `pg_stat_ssl.ssl` true, TLSv1.3 |
| the same | `localhost` | the CA | opened, TLSv1.3 |
| the same | either | another generated CA | refused: "The remote certificate was rejected by the provided RemoteCertificateValidationCallback" |
| DNS `localhost` only | `127.0.0.1` | the CA | refused, the same message |
| DNS `localhost` only | `localhost` | the CA | opened |
| IP `127.0.0.1` and `::1` only | `127.0.0.1` | the CA | opened |
| IP `127.0.0.1` and `::1` only | `localhost` | the CA | opened. The SAN holds no DNS name, so .NET fell back to the subject's `CN=localhost` |

So `VerifyFull` matches an IP subject alternative name for a host given as an IP address, and refuses a certificate that does not name the host. T61 keeps connecting by the host Testcontainers gives, and names `localhost`, `127.0.0.1` and `::1` in the certificate. Its subject is no host name, so only the alternative names decide.

**Not verified:** which host `Hostname` gives on other Docker setups (a TCP endpoint, Docker inside a container, CI's Linux runners). The probe ran on Docker Desktop for Windows (npipe) and got `127.0.0.1`. T61 therefore fails the fixture's start, naming the host, when the certificate does not name the connection string's host; it never falls back to a weaker mode.

**`TestServer` has no body-size feature** (T62). The probe's `TestServer` host (`UseTestServer`, Microsoft.AspNetCore.TestHost 11.0.0) read `IHttpMaxRequestBodySizeFeature` in its request delegate and received a `POST` of 2 097 152 bytes with `Content-Length`. Output: `status=200 feature=null read=2097152`. No limit feature is offered, so nothing that sets one limits a request there. T52's implementer saw the same answer, `200`, through the test app.

## 12. The cache header of a refusal on the exception path (T64)

Checked on 2026-12-29 in the source at the tags of §1. The files named below are the same at `v11.0.0` and `v11.0.1`, except `HttpProtocol.cs`, whose lines are quoted at `v11.0.1`. No probe: T52's implementer observed the outcome through the test app, `POST /notes (400): expected Cache-Control: no-store, got no-cache,no-store` (#2174).

**The platform's exception handler writes `no-cache,no-store`.** `UseYafHttp` calls `UseExceptionHandler(new ExceptionHandlerOptions { … })` (`src/Http/YafHttpExtensions.cs`), which runs `ExceptionHandlerMiddlewareImpl` (`src/Middleware/Diagnostics/src/ExceptionHandler/ExceptionHandlerMiddlewareImpl.cs`). When it handles an exception and the response has not started, `HandleException`:

- calls `ClearHttpContext(context)` (line 163), which calls `context.Response.Clear()` (line 300). `ResponseExtensions.Clear` (`src/Http/Http.Extensions/src/ResponseExtensions.cs`, lines 20–32) resets the status, clears the headers and empties a seekable body. It does not remove the `OnStarting` callbacks already registered;
- sets `IExceptionHandlerFeature` and `IExceptionHandlerPathFeature` on the request's features (lines 165–166). Nothing removes them afterwards; the `finally` block restores only the path and the services (lines 280–287);
- registers `context.Response.OnStarting(_clearCacheHeadersDelegate, context.Response)` (line 175), before it calls the `IExceptionHandler` services, so before `YafExceptionHandler` writes the problem;
- `ClearCacheHeaders` (lines 307–315) sets `Cache-Control: no-cache,no-store`, `Pragma: no-cache` and `Expires: -1`, and removes the `ETag`.

`ExceptionHandlerOptions` (same folder, `ExceptionHandlerOptions.cs`) has no member that turns this off: `ExceptionHandlingPath`, `CreateScopeForErrors`, `ExceptionHandler`, `AllowStatusCode404Response`, `StatusCodeSelector`, `SuppressDiagnosticsCallback`.

**`OnStarting` callbacks run last registered first,** on both servers YAF's tests use:

- Kestrel: `HttpProtocol` keeps them in a `Stack<KeyValuePair<Func<object, Task>, object>>` (`src/Servers/Kestrel/Core/src/Internal/Http/HttpProtocol.cs`, line 43), pushes in `OnStarting` (line 818) and pops in `FireOnStarting` (line 846).
- `TestServer`: `ResponseFeature.OnStarting` (`src/Hosting/TestHost/src/ResponseFeature.cs`, lines 74–87) wraps the earlier chain, calling the new callback first (line 84) and the earlier ones after it (line 85).

**So, on the exception path:** `SecurityHeadersMiddleware` registered its callback when the request passed it, before the exception. The exception handler registers `ClearCacheHeaders` later. At the start of the response `ClearCacheHeaders` runs first and writes `no-cache,no-store`. The security headers' callback then finds `Cache-Control` set and keeps it, by its rule that a response's own value stays. The other headers of `08` §6 are written, because that callback sets them unconditionally. The `ETag` is gone by then, so the value `08` §6 asks for on that path is always `no-store`.

**What follows for T64:**

- The order of middleware cannot fix it. Any callback registered before the exception runs after `ClearCacheHeaders`. That also holds for a security headers step placed before the exception handler.
- A value written by an `IExceptionHandler`, or by an `OnStarting` callback it registers, is overwritten by `ClearCacheHeaders`, which was registered earlier and therefore runs later. So on this path no value that an endpoint or a handler writes survives today.
- The security headers' callback can tell the path by `IExceptionHandlerFeature`, which is set when the callback runs. Writing the `08` §6 value there whenever the feature is present replaces only the platform's value. On every other response the rule is unchanged.
- `Pragma: no-cache` and `Expires: -1` stay. `08` §6 names only `Cache-Control`, and both agree with `no-store`.
