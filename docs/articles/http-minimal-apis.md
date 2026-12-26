# HTTP with minimal APIs

A service exposes its use cases over HTTP in one of two styles: minimal APIs or MVC controllers. This page is about minimal APIs, the style of the sample's Catalog service. Whatever the style, an endpoint does four things: it binds the request, builds a command or a query, sends it through the dispatcher and turns the result into a response. Validation, transactions and business rules run in the [application pipeline](application-pipeline.md), not in the endpoint.

The types live in two packages. `YAF.Http` holds what every style shares: the mapping from a result to a response, the problem document of a failure, the exception handler and the JSON settings. `YAF.Http.MinimalApis` adds <xref:YAF.Http.MinimalApis.IEndpoint>, `MapEndpoints<TMarker>()` and the typed result extensions.

## The host

A service sets up HTTP in its `Program.cs`. `AddYafHttp()` registers the problem document mapper, the exception handler, the options and the JSON settings; `AddYafHttp(http => http.AddAuthentication())` also adds bearer authentication. `UseYafHttp()` installs the exception handler and then authentication, the middleware that begins the request's execution context and authorization (see [The host](authentication.md#the-host)). It must come before the endpoints so that it encloses them. `MapEndpoints<Program>()` maps every endpoint of the service's assembly. The sample's Catalog host:

[!code-csharp[](../../samples/conference/src/Services/Catalog/Api/Program.cs#host)]

A second call of `AddYafHttp()` changes nothing; `UseYafHttp()` is called once. `MapEndpoints<TMarker>()` maps the endpoints of the assembly that declares `TMarker`, usually `Program`; mapping the same assembly on the same route builder again does nothing.

This release has no API documentation yet. Who the caller is, and what the caller may do, are described in [Authentication](authentication.md) and [Authorization](authorization.md). The integration tests send their requests as a user, with a token of a test issuer (see [Testing it](#testing-it)).

## Endpoints

An endpoint is an `internal sealed` class that implements <xref:YAF.Http.MinimalApis.IEndpoint>. Its static `Map` method adds the route; its handler is a named method with XML docs, not a lambda, so that the API documentation can carry the comments.

Creating a session binds the body to the command itself, sends it and answers `201 Created` with a `Location` header:

[!code-csharp[](../../samples/conference/src/Services/Catalog/Api/Sessions/CreateSessionEndpoint.cs#create-endpoint)]

Reading a session binds the id from the route, builds the query and answers `200 OK` with the session, or a problem document:

[!code-csharp[](../../samples/conference/src/Services/Catalog/Api/Sessions/GetSessionEndpoint.cs#get-endpoint)]

The command the first endpoint binds is the use case's own record, from the application project (see [Commands and queries](application-pipeline.md#commands-and-queries)):

[!code-csharp[](../../samples/conference/src/Services/Catalog/Application/Sessions/CreateSession/CreateSessionCommand.cs#command)]

Each endpoint maps its route with a helper of <xref:YAF.Http.MinimalApis.YafRouteBuilderExtensions> that names the request its handler sends: `MapYafGet<TRequest>`, `MapYafPost<TRequest>`, `MapYafPut<TRequest>`, `MapYafPatch<TRequest>` or `MapYafDelete<TRequest>`. The helper derives the endpoint's authorization from the request type's marker, so the endpoint repeats no permission. A request with `[SystemOnly]`, with no marker or with more than one makes the helper throw `InvalidOperationException` when the endpoint is mapped. A route mapped with ASP.NET Core's own `MapGet` or `MapPost` names its request with `.Dispatches<TRequest>()`. `MapYafGroup(prefix)` maps a route group that denies by default: an endpoint of the group that declares no access of its own is refused. [The two checks](authorization.md#the-two-checks) describes what each marker becomes at the edge.

A typed id such as `SessionId` binds from the route directly, because the generated id implements `IParsable<T>`. A route value that does not parse is a request that could not be read (see [Failures](#failures)).

### How endpoints are found

No types are scanned at runtime. A source generator in the YAF analyzers finds every class and struct of the assembly that implements `IEndpoint` and writes a registry that calls each one's `Map` in declaration order. The assembly names the registry in a `[assembly: YafEndpoints(...)]` attribute, which `MapEndpoints<TMarker>()` reads. An abstract or generic type, and a type the registry cannot name, such as a private nested class, are left out. An assembly with no endpoint, or one that does not reference the analyzers, has no attribute, and `MapEndpoints` throws `InvalidOperationException` at startup.

The analyzers reach an app through the `YAF.Core` package. A project that references YAF by project reference, as the sample does, adds the analyzers project itself.

## From result to response

A handler returns a `Result` or a `Result<T>`. The extensions of <xref:YAF.Http.MinimalApis.ResultHttpExtensions> turn it into a typed result, which tells the API documentation of the success response and the problem document:

| Method | Success | Return type |
|---|---|---|
| `ToHttpResult()` on `Result<T>` | `200 OK`, the value as the body; `304 Not Modified` for a matching `If-None-Match` | `Results<Ok<T>, StatusCodeHttpResult, ProblemHttpResult>` |
| `ToCreatedHttpResult(location)` | `201 Created`, `Location` and the value | `Results<Created<T>, ProblemHttpResult>` |
| `ToAcceptedHttpResult(location)` | `202 Accepted`, `Location` and the value | `Results<Accepted<T>, ProblemHttpResult>` |
| `ToHttpResult()` on `Result`, `ToNoContentHttpResult()` | `204 No Content` | `Results<NoContent, ProblemHttpResult>` |

Every method takes the request's `HttpContext`, which a handler binds as a parameter without an attribute. A failure, a `default` result included, becomes the problem document of the <xref:YAF.Http.IProblemDetailsMapper> registered in the request's services. The `location` function gives a `Uri` from the value and is called only on success. Each method answers through the matching method of <xref:YAF.Http.HttpResultMapper>, which every style uses, so a result gives the same response whichever style serves it. A versioned value, one that implements <xref:YAF.Application.IVersionedResponse>, read with `GET` or `HEAD` carries its version as a strong `ETag`; when `If-None-Match` names that tag or `*`, the answer is `304 Not Modified` with the `ETag` and no body, in both styles. The `304` is a `StatusCodeHttpResult`, which adds no response to the API documentation.

## Failures

A failed result is answered with a problem document (`application/problem+json`). Its status comes from the most severe kind among the errors: `Validation` is 400 (or 422, see [Configuration](#configuration)), `NotFound` 404, `Conflict` 409, `PreconditionFailed` 412, `Unauthenticated` 401, `Forbidden` 403, `RateLimited` 429, `Unavailable` 503 and `Failure` 500. Besides `type`, `title`, `status`, `detail` and `instance`, the document has:

- `code`, the code of the deciding error, which a client switches on;
- `traceId`, the trace id of the request;
- `errors`, every error with its code, message, `target` and arguments.

The `type` is the configured base URI followed by the code. A `Failure` shows a generic message, never its own: the details go to the log only.

An exception that escapes an endpoint is answered by the exception pipeline that `UseYafHttp()` installs:

- a request that could not be read, a malformed JSON body or a route value that does not parse among them, is 400 with the code `core.request.malformed`;
- anything else is 500 with the code `core.request.unhandled` and the generic message, and is logged once, with the trace id;
- a request the client cancelled closes with 499 and no error log.

Both codes are in <xref:YAF.Http.HttpErrors>.

## Rules

1. An endpoint binds, builds the request, sends it through `IDispatcher` and maps the result. It holds no logic and injects no repository, `DbContext` or domain type.
2. Map results with the typed result extensions; never build an error response by hand.
3. An endpoint is an `internal sealed` class that implements `IEndpoint`, with a named handler method that has XML docs.
4. Map an endpoint with `MapYaf*<TRequest>`, or `.Dispatches<TRequest>()`, so that its access comes from its request. Never repeat a permission on it.
5. Call `UseYafHttp()` once, before `MapEndpoints<Program>()`.
6. Routes are `/api/v{major}/<plural-kebab-resource>`; ids are generated by the server. Creating a resource answers `201` with its `Location`.
7. Request and response records live with the use case in the application project. Domain types are never serialized.
8. One style per service.

## Configuration

`AddYafHttp()` binds two option classes and validates them when the host starts. A wrong value stops the host with an `OptionsValidationException` that names the key.

| Key | Default | Meaning |
|---|---|---|
| `Http:ValidationStatusCode` | `400` | The status of a problem document whose errors are all `Validation`. `422` is the one other value allowed. |
| `Http:ProblemDetails:TypeBaseUri` | `urn:yaf:error:` | The absolute URI that the error code is appended to, giving the document's `type`. With `https://errors.example.com/` the error `catalog.session.full` has the type `https://errors.example.com/catalog.session.full`. |

The classes are <xref:YAF.Http.HttpOptions> and <xref:YAF.Http.ProblemDetailsOptions>. `AddYafHttp()` also sets the JSON of requests and responses: camelCase property names, enums as their names, and smart enumerations as their code. A route parameter that cannot be bound throws in every environment, so that the exception handler answers it.

## Testing it

Test an endpoint over HTTP, against the real host and a real database. <xref:YAF.Testing.Integration.YafWebApplicationFactory%602> starts the app in memory over a PostgreSQL database of its own, which the app's migrator sets up (see the [testing article](testing.md#integration-tests)). Docker must be running; such tests carry the trait `Category=Docker`.

The sample's tests share one Catalog app per xUnit collection: the collection's definition is also its fixture, so the app and its database start once for all its tests.

[!code-csharp[](../../samples/conference/tests/Catalog/Api.IntegrationTests/CatalogApiHost.cs#host)]

Each test takes the shared app and grants a new user permissions in a tenant of its own, through the factory's <xref:YAF.Testing.Integration.Auth.TestAuth>:

[!code-csharp[](../../samples/conference/tests/Catalog/Api.IntegrationTests/Sessions/SessionEndpointsTests.cs#start-app)]

A success test sends the request as that user, with `client.As(user, tenant)`, and follows the `Location` it gets back:

[!code-csharp[](../../samples/conference/tests/Catalog/Api.IntegrationTests/Sessions/SessionEndpointsTests.cs#create-then-get)]

A failure test checks the status, the media type and the `code` of the problem document, never the message:

[!code-csharp[](../../samples/conference/tests/Catalog/Api.IntegrationTests/Sessions/SessionEndpointsTests.cs#not-found)]

- Cover each endpoint's success and at least one failure code.
- Use a tenant of your own from `NewTenant()`, grant the user what the request needs with `Auth.User(user).InTenant(tenant).With(...)`, and send the request with `client.As(user, tenant)` (see [Testing it](authentication.md#testing-it) in the authentication article).
- Test the result mapping itself, without a host, only for your own extensions; the YAF mapping is tested in `tests/Http.Tests` and `tests/Http.MinimalApis.Tests`.
