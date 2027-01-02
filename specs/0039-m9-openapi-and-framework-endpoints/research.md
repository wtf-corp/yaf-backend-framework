# 0039 — Research

Read and observed on 2027-01-02, on Windows 11 with SDK 11.0.1xx, against `origin/main` at e054458a. "Observed" means a probe was run in a scratch clone or a scratch app outside the repository; "read" means source or documentation only. Nothing here was run on Linux.

## §1 Packages

From nuget.org (package metadata).

| Package | Version | Licence | Source | Dependencies | Note |
|---|---|---|---|---|---|
| `Microsoft.AspNetCore.OpenApi` | 11.0.1 | MIT | `dotnet/dotnet`, commit d203efbc | `Microsoft.OpenApi` [3.11.0, 4.0.0) | In ADR-0003's row for `YAF.Http` already; no pin yet |
| `Microsoft.OpenApi` | 3.11.0 (resolved), 3.11.1 (latest) | MIT | `microsoft/OpenAPI.NET` | — | Comes with the package above |
| `Microsoft.Extensions.ApiDescription.Server` | 11.0.1 | MIT | `dotnet/dotnet` | none; a development dependency | MSBuild targets and the tool `dotnet-getdocument` |
| `Scalar.AspNetCore` | 3.6.0 | MIT | `github.com/scalar/scalar`, commit 78887abf | none | The assembly is 1.9 MB: it embeds the UI's script (`@scalar/api-reference` 1.89.0) |
| `Swashbuckle.AspNetCore.SwaggerUI` | 11.0.1 | MIT | — | — | Looked up as an alternative only; `08` §5 says no Swashbuckle |

## §2 The build-time document

Read: `GetDocumentCommand.cs` and `GetDocumentCommandWorker.cs` of `dotnet/aspnetcore` at v11.0.1. Observed in a scratch app and in the sample's Catalog API.

- After a build, `dotnet-getdocument` loads the app's assembly, runs `Program` and **starts the host, hosted services included**. The server is replaced by one that does not listen. The entry assembly is then named `GetDocument.Insider`.
- Catalog as it stands does not survive this: the build fails with `Process … timed out after 2 minutes` (observed).
- With every `IHostedService` but the web host's own and every startup validator removed from the services when the entry assembly is `GetDocument.Insider`, Catalog's document is written and the build passes, with no database and no broker (observed). `IHostApplicationBuilder.ConfigureContainer` with a provider factory of our own is enough to do that as the last step before the container is built (observed). `AddYafHttp` has that builder.
- The tool ignores `OpenApiOptions.OpenApiVersion` and writes `3.2.0` unless it gets `--openapi-version OpenApi3_1`; with it the document says `3.1.2` (both observed). The option goes in the property `OpenApiGenerateDocumentsOptions`.
- `--file-name v1` gives `openapi/v1.json` for the document `v1` (observed). Another document is `<file-name>_<document>.json`, so `v2` becomes `v1_v2.json` (read). A file name takes letters, digits, `-` and `_` only, so `v1.openapi.json` is not possible (read).
- Any text the app writes to standard error during the generation fails the build (observed).
- A build that changed nothing skips the step (1.1 s, observed). Its input is the API project's own output, so a change in a referenced project that does not rebuild the API project leaves the old document. A clean build, as in CI, has no such gap.
- Catalog's document without YAF's transformers has 557 lines for 8 operations.
- `policy.json` leaves `**/*.openapi.json` out of the size count, not `openapi/v1.json`. `17-ci-and-release.md` §2 says that OpenAPI documents are excluded.

## §3 What the platform's document holds, and lacks

Observed in the scratch app and the document of Catalog, except where noted.

- `OpenApiOptions.OpenApiVersion` is 3.2 by default; pinned to 3.1 the served document says `3.1.2`.
- A typed id in a route is `{"type":"string"}` without a format. In a body it refers to a component `SessionId` that is `{}`: the serializer sees a custom converter and says nothing. The same must be expected of a smart enumeration and of `Optional<T>` (read).
- `304` of `StatusCodeHttpResult` and the failures of `ProblemHttpResult` add nothing: Catalog's operations list only their success.
- `ListQuery` binds itself, so no operation shows `after`, `limit`, `sort` or a filter (read: it binds through `BindAsync`).
- Controllers also list `text/plain`, `text/json` and `application/*+json`, which minimal APIs do not.
- By default an endpoint is in a document when its group name is null or is the document's name (`ShouldInclude`).
- **XML comments** come from a source generator in the package. It replaces calls of `AddOpenApi` in the compilation it runs in. Called from a library (as `AddApiDocs` would), the app's comments are missing; called in the app's own code, they are there (both observed). Options set elsewhere through `Configure<OpenApiOptions>` still apply, and run after the comments (observed).
- The generator skips `private` methods; `internal` and `public` ones work (observed). The sample's endpoint handlers are `private static` (14 places).
- The app needs its own reference to the package: with only a transitive one the build fails with `CS9137`, as the package's build file does not flow (observed).
- Comments of commands and responses flow from referenced projects when these set `GenerateDocumentationFile` (observed). The text keeps line breaks, written as `\r\n` on Windows although the source file has `\n` (observed). On Linux it is probably `\n` (not checked), so the committed document would differ by platform until YAF joins the lines.

## §4 Scalar and its content security policy

Observed with Scalar.AspNetCore 3.6.0 in headless Edge.

- The page loads two scripts from its own origin and one inline module script. `WithNonce()` gives the inline script a nonce per request, kept in `HttpContext.Items`, and sends `Cache-Control: no-store`.
- With `default-src 'none'; script-src 'self' 'nonce-…'; style-src 'self' 'unsafe-inline'; connect-src 'self'; img-src 'self' data:; font-src 'self'; base-uri 'none'; form-action 'none'; frame-ancestors 'none'` the page renders the operations and the console shows no violation.
- Without `'unsafe-inline'` for styles it still renders the text, but the browser refuses several inline styles.
- `Telemetry` is on by default. The developer toolbar shows an advertisement for hosting on `localhost`; `ShowDeveloperTools = Never` removes it. The assistant and MCP features have options of their own.
- Prefilled credentials are possible in `ScalarOptions.Authentication`: `ScalarApiKeySecurityScheme.Value`, `ScalarHttpSecurityScheme.Username`, `.Password` and `.Token`, and the members of the OAuth flows.
- Read: `SecurityHeadersMiddleware` writes the policy in an `OnStarting` callback that runs last, so an endpoint's own header is overwritten. The UI's routes need a hook there.

## §5 Unsupported content types and methods (#2263)

Observed in a scratch app, and for the method in a test on `tests/Http.Tests`' host.

- For a minimal API endpoint with a body, routing's `AcceptsMatcherPolicy` selects an endpoint of its own: type `Endpoint`, not `RouteEndpoint`, with no metadata. It sets `415`. YAF's authorization refuses it, since it declares nothing.
- The same happens to a wrong method: `DELETE` on an endpoint that is open to anonymous callers and mapped for `GET` only answers `401`. #2263 does not name this case. An unknown path also answers `401`; that is the deny-by-default of `08` §2 and is left alone.
- With `AcceptsMatcherPolicy` removed from the services the real endpoint is selected, authorization runs as usual, and the minimal API throws `BadHttpRequestException` with status `415`. But `AddRouting`, which `AddControllers` calls, adds the policy back when it is missing, so the removal depends on the order of the app's calls (read). Two endpoints on one route that differ only in their content type would be ambiguous.
- For controllers MVC selects the real action, and `IClientErrorFactory` gives the body of a bare `415` (observed by replacing it).

## §6 Headers of a deprecated version

Read. RFC 9745 §2.1: `Deprecation` is a structured field item whose value is a Date, for example `Deprecation: @1688169599`. The date may lie in the future. RFC 8594 §3: `Sunset` is an HTTP-date.

## §7 The two flaky tests

**`OutboxRelayTelemetryTests.NoPayload_IsInAnyAttribute` (#2273): cause shown.** `Backoff.Delay(1)` draws whole milliseconds from 0 to 1000. A draw of 0, 1 in 1001, makes the refused row due at once on the test's stopped clock. Because the other row of the batch was published, the relay claims again in the same cycle and publishes the refused row a second time: three spans. With the delay forced to zero in the clone, this test and no other of the class failed (1 of 10).

**`TelemetryTests.RefusedToken_CountsASecurityEventAsync` (#2286): cause shown.** The lock of the singleton worker `yaf.audit-sealer` holds a lease of 30 seconds on the collection's shared clock. Other tests of the collection advance that clock. The sealer then loses its lock, and its run ends asynchronously and records `elevation.ended`, which can fall after the test has created its collector. With the clock advanced by 31 seconds just before the collector in the clone, 2 of 6 runs failed, both with the items `elevation.ended` and `authn.failed` where one item is expected. An earlier pair of runs gave 1 of 2.

## §8 The two correctness items

Read only.

- **#2270.** `EfUnitOfWork<TContext>.RunAttemptAsync` clears the change tracker only before a retry of the same unit of work. After a refused unit of work the rows added to the context stay tracked as added. `EfIdempotencyStore.RequireUnitOfWork` lets go of them, but only when the next unit of work of the scope uses the store. One that does not would save them. Whether a row can be left unsaved on the path of a real command is what the ticket's test has to show.
- **#2271.** `IdempotencyPurgeJob` deletes every expired row in one statement. PostgreSQL's `DELETE` waits for a transaction that has deleted one of them. The command timeout is 30 seconds (`YafPostgresServiceCollectionExtensions.cs`, line 202), after which the cron run fails; the rows are deleted by a later run.

## §9 Automatic merge of a green pull request (#2313)

Read. `automerge.mjs` arms with `gh pr merge --auto`. GitHub refuses that when nothing is left to wait for, with "Pull request is in clean status" (#2337). The run then fails and nothing merges the pull request.

## §10 A privileged permission outside the pipeline

Read, after the document review of #2338.

- `authz.privileged_used` and the step-up check exist only in `AuthorizationMiddleware<TRequest, TResult>`, which runs for a dispatched request. `PermissionHandler`, the edge check, only asks `IPermissionEvaluator.HoldsAsync`. An app's endpoint with a hand-written `RequirePermission` of a privileged permission therefore has neither today.
- `AuthorizationResultHandler` answers the outcome of the edge check once per request and records `authz.denied` already. It knows whether the endpoint dispatches a request (`DispatchedRequest`).
- `YAF.Http` may use internals of `YAF.Application` (`Application.csproj`), so the step-up rule can be shared without new public API.
- `EfOutboxAdmin` records `outbox.discarded`; releasing a message and every action of `EfJobAdmin` record no security event. The reason of a cancelled job is kept in the row's last error.
- `AddYafUnsafeOption` asks for an event recorder only when the switch is on, so registering one in `AddYafHttp` does not affect a host without `AddYafApplication`.
