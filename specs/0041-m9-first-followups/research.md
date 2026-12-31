# 0041 — Follow-ups of M9, first part: research

Third-party behaviour the plan relies on, read in the sources on 2026-12-30 (§5 and the last point of §1 added in fix round 1, §6 observed in fix round 3 on 2026-12-31). ASP.NET Core and `System.Threading.RateLimiting` at 11.0.1 (the shared framework this repository builds on), PostgreSQL as the test fixture runs it (`postgres:19`).

## 1. MVC: the 415 of an unsupported content type, binding sources, and which methods are actions (T19, T21; see §6 for T18)

- `MvcCoreMvcOptionsSetup.Configure` adds `options.Filters.Add(new UnsupportedContentTypeFilter())` (`src/Mvc/Mvc.Core/src/Infrastructure/MvcCoreMvcOptionsSetup.cs`, tag `v11.0.1`). That filter (`src/Mvc/Mvc.Core/src/ModelBinding/UnsupportedContentTypeFilter.cs`) has order `-3000`, "to ensure it executes before `ModelStateInvalidFilter`". When the model state holds an `UnsupportedContentTypeException`, it sets `context.Result = new UnsupportedMediaTypeResult()`: the 415 without a code that #2157 saw. Without the filter the error stays in the model state, and `ModelStateInvalidFilter` of an `[ApiController]` answers through `ApiBehaviorOptions.InvalidModelStateResponseFactory`, which `AddYafControllers` already sets to the problem document of `core.request.malformed`. `YafControllerBase` carries `[ApiController]` (`src/Http.Controllers/YafControllerBase.cs`, line 29).
- The same setup adds `new BindingSourceMetadataProvider(typeof(CancellationToken), BindingSource.Special)` to `ModelMetadataDetailsProviders`. `InferParameterBindingInfoConvention.InferParameterBindingSources` infers a source only for a parameter whose `BindingInfo.BindingSource` is null, and infers `Body` for a complex type. A provider of the same kind for `ListQuery` gives that type a source, so that an `[ApiController]` action does not take it from the body.
- `DefaultApplicationModelProvider.IsAction` (same tag, line 410) refuses a method whose `GetBaseDefinition().DeclaringType == typeof(object)` and a method that implements `IDisposable.Dispose` (`IsIDisposableMethod`, line 680, through the interface map). `ControllerActionGenerator` should skip the same two kinds.
- Endpoint routing's `AcceptsMatcherPolicy` (`src/Http/Routing/src/Matching/AcceptsMatcherPolicy.cs`, tag `v11.0.1`) applies to endpoints whose `IAcceptsMetadata` lists content types. When it eliminates every candidate by content type, it selects an endpoint named "415 HTTP Unsupported Media Type" that only sets the status: a bare `415`, before any YAF code runs. Minimal API endpoints with a body carry that metadata; §6 shows what that gives in YAF.

## 2. Token buckets: the replenishment period (T10)

`TokenBucketRateLimiter`'s constructor throws `ArgumentException` when `options.ReplenishmentPeriod <= TimeSpan.Zero` (`src/libraries/System.Threading.RateLimiting/src/System/Threading/RateLimiting/TokenBucketRateLimiter.cs`, line 64). `InMemoryRateLimitStore` sets the period to `TimeSpan.FromMinutes(1) / PermitsPerMinute`, 600 000 000 ticks divided by the limit. Above about 1.2 billion the quotient rounds to zero ticks. The partitioned limiter creates a partition's bucket on that partition's first request, so the exception comes at run time and gives a 500. Any cap of 600 000 000 or less keeps the period at one tick or more. The plan takes 1 000 000: the largest limit that `YafWebApplicationFactory` sets (`15` §5, note of 2026-12-23).

## 3. PostgreSQL: a delete that meets a row another transaction deletes (T7)

In read committed, an `UPDATE` or `DELETE` that finds a target row already updated or deleted by a concurrent transaction waits for that transaction. If it commits a deletion, the waiting statement ignores the row. If it rolls back, the waiting statement goes ahead with the row (PostgreSQL documentation, "Transaction Isolation", section "Read Committed Isolation Level"). A row that another transaction inserts after the statement began is not in its snapshot. Npgsql's EF Core provider runs `ExecuteDeleteAsync` as one `DELETE` statement.

So under Q2 (c) the claim deletes the expired row of its own key in the command's transaction, and the purge cannot delete the row the command then inserts:

| Order | What happens |
|---|---|
| The purge commits its delete before the claim reads | The claim finds no row; the store inserts one |
| The purge has deleted the row and not committed; the claim reads | The claim sees the old row as expired, and its delete waits for the purge. After the purge commits, it deletes nothing; the store inserts |
| The claim deletes first; the purge meets the row | The purge waits for the command. After the command commits, the purge ignores the deleted row and never sees the inserted one |
| The command rolls back | The purge deletes the old expired row, as it would have without the command |

## 4. HSTS: a response without the header (T13)

RFC 6797, §8.6 ("Missing Strict-Transport-Security Response Header Field"): a user agent that receives responses from a known HSTS host over a secure channel without the header "MUST continue to treat the host as a Known HSTS Host" until the max-age it noted is reached. §5.3: only the host can update or delete its policy, and a max-age of zero deletes it. So one `500` without `Strict-Transport-Security` changes nothing for a browser that already noted the policy. It matters only for a client whose first HTTPS response from the host is that `500`.

## 5. MVC: where an action's endpoint gets `IAcceptsMetadata` (T25, T26)

In ASP.NET Core 11.0.1 the only MVC type that implements `IAcceptsMetadata` is `ConsumesAttribute` (`src/Mvc/Mvc.Core/src/ConsumesAttribute.cs`, line 26, with `ContentTypes` and `RequestType`). MVC copies an action's attributes into its endpoint's metadata, so an action has the metadata only when it, or its controller, declares `[Consumes]`. A parameter bound from the body adds none. No controller of `ParityApp.Controllers` declares `[Consumes]`, and `YAF.Http.Controllers` adds none, so `Limits<,>.BodyEndpoint`, which looks only for `IAcceptsMetadata`, finds no endpoint on that host (doc review of #2262, F3), nor in any app built only on controllers.

An MVC action's endpoint carries its `ControllerActionDescriptor` in its metadata. Its `Parameters` hold each parameter's `BindingInfo`, whose `BindingSource` is `BindingSource.Body` for a body parameter, also when `[ApiController]` inferred it (`InferParameterBindingInfoConvention`, §1). T25 reads that. The other ways were rejected (plan, "Alternatives rejected"): metadata added by `AddYafControllers` would also bring the matcher's bare `415` above, and `[Consumes]` on the fixture would leave the suite failing for every other app built on controllers.

## 6. Observed: what each style answers for a `text/plain` body (T18)

Observed on 2026-12-31 on `docs/0041-m9-first-followups` at b8bd8f33 (YAF as on `main` at f2d777ca), with throwaway tests that were deleted afterwards and are not committed. Build with `-p:UseSharedCompilation=false -nr:false`, run with `--no-build`. Each test posted the body `hello` with `Content-Type: text/plain; charset=utf-8`.

| Host | Endpoint | Caller | Answer |
|---|---|---|---|
| `ControllerJsonTests`'s host (`tests/Http.Controllers.Tests`) | `POST /minimal/sessions`, minimal API binding `SessionView`, `AllowAnonymous()` | anonymous | `401`, `application/problem+json`, `core.authorization.unauthenticated` |
| the same | `POST /controller/sessions`, controller action binding `SessionView` | anonymous | `415`, `application/problem+json`, MVC's problem with `type` `https://tools.ietf.org/html/rfc9110#section-15.5.16`, no `code` |
| `HttpTestHost` (`tests/Http.Tests`) with a bearer issuer | `POST /anon`, minimal API binding `SessionView`, `AllowAnonymous()` | anonymous | `401` `core.authorization.unauthenticated` |
| the same | `POST /authed`, the same with `RequireAuthorization()` | anonymous | `401` `core.authorization.unauthenticated` |
| the same | `POST /anon` | a valid bearer token | `403` `core.authorization.forbidden` |
| the same | `POST /authed` | a valid bearer token | `403` `core.authorization.forbidden` |

So a minimal API endpoint never reaches the binding that would answer `core.request.malformed`, and never answers `415` either. The routing matcher replaces it with its rejection endpoint (§1), which carries no metadata, not even the `AllowAnonymous` of the endpoint it replaced. YAF's authorization denies an endpoint that declares nothing (`08` §2), so the caller gets `401` or `403`. It fails closed, but the code misleads. A controller action is selected as usual and answers through `UnsupportedContentTypeFilter` (§1). #2157 assumed that minimal APIs answer `core.request.malformed`, and that does not hold.
