# Authentication

Authentication decides who sends a request. A YAF service accepts bearer tokens: JSON web tokens that an OpenID Connect provider issues and signs. When it enables them, it also accepts API keys (see [API keys](#api-keys)). The service validates each token or key in full and makes the caller the actor of the request's execution context, so that a use case, the audit trail and the security events know who acted. What the caller may then do is a matter of authorization, which runs after it.

The types live in `YAF.Http`, in the namespace `YAF.Http.Authentication`. The bearer handler itself is ASP.NET Core's `Microsoft.AspNetCore.Authentication.JwtBearer` (ADR-0035); YAF configures it and does not replace it.

## The host

A service turns authentication on when it sets up HTTP: `AddYafHttp(http => http.AddAuthentication())`. `UseYafHttp()` then installs, after the exception handler, ASP.NET Core authentication, the middleware that begins the request's execution context and ASP.NET Core authorization, in this order. The sample's Catalog host:

[!code-csharp[](../../samples/conference/src/Services/Catalog/Api/Program.cs#host)]

`AddAuthentication()` registers JWT bearer authentication as the default scheme, bound to the section `Auth:Jwt`. Calling it again changes nothing. Once it has been called, `AddYafHttp(configure)` sets the fallback policy of authorization: an endpoint that declares no authorization needs an authenticated caller and is then refused with `403`. Nothing is open by default.

### Required extension points

`UseYafHttp()` checks two things before it sets up the pipeline, and refuses to start without them:

- authentication, added with `AddYafHttp(http => http.AddAuthentication())`;
- an <xref:YAF.Application.Authorization.IPrivilegeSource>, the app's own store of grants.

Without either, `UseYafHttp()` throws an `InvalidOperationException` whose message names each one that is missing and says how to add it. The service does not start. There is no setting that skips the check.

The Catalog service keeps no grants of its own. In the Development environment only, `AddCatalogInfrastructure()` registers a stand-in that reads the grants from configuration, under `DevelopmentPrivileges:<user id>:<tenant id>`, each written as `feature.permission`:

[!code-csharp[](../../samples/conference/src/Services/Catalog/Infrastructure/Authorization/DevelopmentPrivilegeSource.cs#development-privilege-source)]

It is registered with `TryAddSingleton`, so a host that registered its own privilege source first keeps it. In any other environment the Catalog host has no privilege source, and `UseYafHttp()` stops it at startup until a real one is registered.

## Validating a token

Every token is validated in full, in every environment. The bearer handler reads the issuer and the signing keys from the provider's OpenID Connect metadata, at `.well-known/openid-configuration` below the configured authority, and checks:

- the signature, with a key of that metadata; an unsigned token is refused;
- the issuer;
- the audience, which must be one of the configured audiences;
- the lifetime, within the clock skew, 60 seconds by default; a token without an expiry is refused;
- the algorithm, against an allow-list of asymmetric algorithms, `RS256`, `ES256` and `PS256` by default; `none` and the HMAC algorithms are refused when the host starts;
- the type in the token's header, `JWT` or `at+jwt`.

There is no setting that turns a check off, and no switch that accepts unsigned tokens. Claim names are not mapped (`MapInboundClaims` is `false`): each claim is read by the name the provider writes, as set in `Auth:Jwt:Claims`.

### Several providers

A service can accept the tokens of more than one provider. Each is an entry of `Auth:Jwt:Providers:<name>` with its own authority and audiences; the name is a label only. A token is validated by the provider whose authority is its issuer. The issuer is read from the token before validation only to choose that provider; the chosen scheme then validates the token in full, its issuer included. A token whose issuer is no provider's authority is refused. The algorithms, the clock skew and the claim names apply to every provider. No two providers may have the same authority. Two authorities are compared as absolute addresses with trailing slashes trimmed: the scheme and the host in lower case and a default port dropped, the path exactly. So `https://id.example/` and `https://ID.example:443` are one authority, and the host does not start; `https://id.example/Realm` and `https://id.example/realm` are two.

## Refused tokens

A request without a token is anonymous. It reaches an endpoint that allows anonymous callers; any other endpoint challenges it. A request whose token fails a check is not authenticated either, and is challenged the same way. The challenge is a `401` problem document (see [Failures](http-minimal-apis.md#failures)) with a `WWW-Authenticate` header:

| The request | `code` | `WWW-Authenticate` |
|---|---|---|
| has no token | `core.authorization.unauthenticated` | `Bearer` |
| has a token that was refused | `core.authentication.invalid_token` | `Bearer error="invalid_token"` |
| has a valid token without a subject | `core.authorization.unauthenticated` | — |

The response never says which check failed. A refused token records the security event `authn.failed`, with the kind of the validation failure as its reason, and writes log event 3002 with the error code. Neither contains the token. The codes are in <xref:YAF.Http.HttpErrors> and <xref:YAF.Application.Authorization.AuthorizationErrors>.

## From the caller to the execution context

After authentication, and before authorization, a middleware begins the request's execution context:

- **The actor** is made from the validated token. A request without a token is `Principal.Anonymous`. A token that carries the claim `Auth:Jwt:Claims:Service` names is a service's, `Principal.Service(name)`, with the claim's value as the name; a service principal can also carry the methods its entry point gives, `Principal.Service(name, authenticationMethods)`. That claim is not set by default, so no token is taken for a service's. Any other token is a user's, with the token's `amr` and `acr` as the methods and the context class it authenticated with.
- **A request with an API key** authenticates as the key's owner, the user or the service the key was created for, with `amr = api-key`. A user's key gives `Principal.User` with the owner's id, the method `api-key` and no context class; a service's key gives `Principal.Service(name, authenticationMethods)` with the method `api-key`. The caller has the owner's privileges: the privilege source is asked for the owner's grants, as for a token of the owner. Nothing of the key reaches the execution context.
- **The tenant** is the one the request names, by default in the header `X-Tenant-Id`. An authenticated caller must hold at least one grant in it; a malformed tenant id, a route or query that names another tenant, or a tenant without a grant of the caller refuses the request with its problem document. The source and the names are the keys of `TenantResolution`.
- **The correlation id** is new, there is no initiator, and **the origin** is `http`.

The context ends when the rest of the pipeline has run.

### The user id

A user's id is derived from the token's issuer and subject: a name-based UUID over the pair. Two providers never give one id, a subject that looks like a UUID cannot pass for another provider's user, and the provider's name is not an input, so renaming it changes nothing. Apps store these ids.

An app that keeps its own user ids registers one <xref:YAF.Http.Authentication.IUserIdResolver>, as a singleton. It maps an <xref:YAF.Http.Authentication.ExternalIdentity> (the issuer, the subject and the claims of the token) to the app's user id, or returns `null` to keep the derived id. It is the extension point for linking accounts and for moving users to another provider. Its answer is kept per issuer and subject for `Authorization:PrivilegeCache:Lifetime`, so a changed link applies within that time. An exception it throws fails the request. The subject is personal data: keep it only where accounts are linked, and never log it.

## Local runs

A service run on its own in Development can use tokens of `dotnet user-jwts`. The tool signs with HS256, writes its keys to `Authentication:Schemes:Bearer:SigningKeys` in user secrets, and its audiences to `Authentication:Schemes:Bearer:ValidAudiences`. When such a key is configured and the environment is Development, a bearer scheme of its own validates the tokens of the issuer `dotnet-user-jwts` in full: signature with those keys, issuer, audience, lifetime and type. Every other provider keeps the asymmetric algorithms. In Development `Auth:Jwt:Authority` and `Auth:Jwt:Audiences` may then be left out, and the service accepts only the tool's tokens. In any other environment a configured key stops the host at startup.

## API keys

An API key lets a caller that cannot obtain a token, such as a script or another system, authenticate as a user or a service. API keys are off by default.

### Turning them on

Set `Auth:ApiKey:Enabled` to `true`. `AddAuthentication()` reads it when the host is built and then adds the API key scheme next to the bearer scheme. Two more extension points become required, and `UseYafHttp()` refuses to start without either, naming each one that is missing:

- an <xref:YAF.Http.Authentication.IApiKeyStore>, the app's own store of keys;
- a key ring with a usable key of the purpose `api-key-pepper`, registered with `services.AddYafEncryption()` of `YAF.Infrastructure`. The pepper is a secret key under which the stored hashes are computed, so a copy of the store alone is not enough to check a guessed key.

With API keys off, the header `X-Api-Key` is ignored, and no store or pepper is needed.

### Creating a key

<xref:YAF.Http.Authentication.ApiKeys> creates keys; with API keys on, it is registered as a scoped service. `ApiKeys.Create(owner, expiresAt)` takes the principal the key authenticates as, a user (`Principal.User`) or a service (`Principal.Service`), and the time the key stops being accepted. Any other owner throws an `ArgumentException`. It returns a <xref:YAF.Http.Authentication.CreatedApiKey> with two parts:

- `Key`, the key itself, `yaf_<key id>_<secret>`: a random key id as 32 lower-case hexadecimal digits, then a random 32-byte secret as 43 base64url characters. Show it to its owner once, then drop it. It is never stored and cannot be recovered.
- `Stored`, a <xref:YAF.Http.Authentication.StoredApiKey>: the key id, a random 16-byte salt, the HMAC-SHA-256 of salt and secret under the current pepper key, that pepper key's id, the expiry and the owner. It holds no secret. The app saves it in its store.

The store has one method, `FindAsync(keyId, ct)`. It returns the stored key with that id, every member unchanged, or `null` when there is none. Revoking a key is up to the app: it removes the key from its store or stops returning it. A rotation of the pepper keeps older keys valid as long as the pepper key named with their hash stays in the ring; a key whose pepper key has left the ring is refused.

### Sending a key

The caller sends the key in the header `X-Api-Key`. A request with that header goes to the API key scheme, whether or not it also carries a bearer token; any other request is validated as a bearer token, as before. The key is accepted when:

- the header occurs once and its value has the form of a key;
- the store has a stored key with its key id;
- its secret matches the stored hash, compared in constant time;
- it has not expired.

The tenant is then resolved as for a token: the owner must hold a grant in the tenant the request names.

A refused key is answered with `401` and the code `core.authorization.unauthenticated`, and the response does not say which check failed. The refusal records the security event `authn.failed`, with the kind of failure as its reason (`Malformed`, `UnknownKey`, `UnknownPepperKey`, `InvalidSecret` or `Expired`), and writes log event 3002 with the key id. The key is never logged, only its key id.

### The cache

Stored keys are cached by key id for at most 60 seconds, and never past the key's expiry. The cache holds what the store returned, never a presented key or its secret, and a key id the store does not know is not cached. The secret and the expiry are checked on every request, cached or not. A key removed from the store is therefore refused within 60 seconds.

## Rules

1. Call `AddYafHttp(http => http.AddAuthentication())` and register an `IPrivilegeSource`; `UseYafHttp()` refuses to start without either.
2. Never write a scheme, a handler or a switch that accepts a token without validating it. Local runs and tests use signed tokens of a development or test issuer, through the same validation.
3. Set `Auth:Jwt:Authority` to an HTTPS address outside Development, and name at least one audience.
4. Code after the middleware reads the caller from the execution context, not from the token's claims.
5. Assert on the error code of a refusal, never on its message. Never log a token or a subject.
6. A development privilege source, such as the sample's, is registered in Development only.
7. Show a created API key to its owner once and store only its `Stored` part. Never store or log the key.

## Configuration

`AddAuthentication()` binds <xref:YAF.Http.Authentication.JwtAuthOptions> from `Auth:Jwt` and validates it when the host starts. A wrong value stops the host with an `OptionsValidationException` that lists every problem and names its key.

| Key | Default | Meaning |
|---|---|---|
| `Auth:Jwt:Authority` | none | The address of the identity provider, whose metadata names the issuer and the signing keys. Must be absolute; outside Development, HTTPS. |
| `Auth:Jwt:Audiences` | none | The audiences a token may be issued for. At least one. |
| `Auth:Jwt:ClockSkew` | `00:01:00` | How far the clocks of provider and service may differ when the lifetime is checked. |
| `Auth:Jwt:Algorithms` | `RS256`, `ES256`, `PS256` | The signature algorithms a token may use. A configured list replaces the default. Only `RS`, `PS` and `ES` with 256, 384 or 512 are allowed. |
| `Auth:Jwt:Claims:Subject` | `sub` | The claim that holds the subject. |
| `Auth:Jwt:Claims:Tenant` | `tenant` | The claim that holds the tenant, when `TenantResolution:Source` is `Claim`. |
| `Auth:Jwt:Claims:AuthenticationMethods` | `amr` | The claim that lists the methods the caller authenticated with. |
| `Auth:Jwt:Claims:AuthenticationContext` | `acr` | The claim that names the authentication context class. |
| `Auth:Jwt:Claims:Service` | none | The claim whose presence marks a service's token, and whose value is its name. |
| `Auth:Jwt:Providers:<name>:Authority`, `…:Audiences` | none | A further provider (<xref:YAF.Http.Authentication.JwtProviderOptions>). With a provider, the top-level authority and audiences may be left out; when either is set, the top level is one more provider. |

For example, with placeholder values:

```json
{
  "Auth": {
    "Jwt": {
      "Authority": "https://login.example.com/",
      "Audiences": [ "catalog-api" ]
    }
  }
}
```

The claim names are <xref:YAF.Http.Authentication.JwtClaimOptions>.

`AddAuthentication()` also binds <xref:YAF.Http.Authentication.ApiKeyAuthOptions> from `Auth:ApiKey`:

| Key | Default | Meaning |
|---|---|---|
| `Auth:ApiKey:Enabled` | `false` | Whether the service accepts API keys in the header `X-Api-Key`. When `true`, the app registers an `IApiKeyStore` and a key ring with the `api-key-pepper` purpose. Read when the host is built. |

## Testing it

<xref:YAF.Testing.Integration.YafWebApplicationFactory%602> starts the app with a test issuer, and the app validates its tokens through the same bearer path as in production. The factory sets `Auth:Jwt:Authority` and `Auth:Jwt:Audiences:0` to the issuer and audience of its <xref:YAF.Testing.Integration.Auth.TestAuth>, serves the issuer's metadata and key set to the bearer handler in process, and replaces the app's privilege source with its own. The signing key is an ECDSA P-256 key generated once per test process and never written anywhere. There is no test scheme that skips validation. The factory refuses to start an app in the Production environment.

The sample's tests share one Catalog app per collection:

[!code-csharp[](../../samples/conference/tests/Catalog/Api.IntegrationTests/CatalogApiHost.cs#host)]

A test grants a user permissions in a tenant of its own through the factory's `Auth`:

[!code-csharp[](../../samples/conference/tests/Catalog/Api.IntegrationTests/Sessions/SessionEndpointsTests.cs#start-app)]

`client.As(user, tenant)`, from <xref:YAF.Testing.Integration.Auth.YafHttpClientExtensions>, makes every later request of the client carry a token of that user, valid for an hour, and name the tenant in `X-Tenant-Id`. Extra arguments are written to the token's `amr` claim. The token's subject is the user id, so the caller in the app is the user the test granted to:

[!code-csharp[](../../samples/conference/tests/Catalog/Api.IntegrationTests/Sessions/SessionEndpointsTests.cs#create-then-get)]

A request without `As` has no token, and an endpoint that needs an authenticated caller answers it with `401`. Tests no longer set an execution context directly: the earlier `ActAs` helper is gone, and every test request is authenticated as a real one is.

The token attack suite, `TokenAttacks<TEntryPoint, TDbContext>` in `YAF.Testing.Integration.Security`, sends ten requests with tokens that must be refused with `401`: no token, an unsigned token, a token signed with another key, an HMAC token signed with the issuer's public key, a wrong issuer or audience, an expired or not yet valid token, a token without a subject and an oversized token. A test class inherits it and names a path that needs an authenticated caller; the sample's is `CatalogTokenAttacks`, which attacks `GET /api/v1/sessions/{id}`.

- Run the token attack suite against every service.
- Test a refusal by its status and its `code`.
- Use a user and a tenant of your own per test; grant with `Auth.User(user).InTenant(tenant).With(...)`.
