# ADR-0035 — JWT bearer authentication in the HTTP package

> **Status** Proposed
> **Date** 2026-12
> **Deciders** maintainers
> **Supersedes** in part: 0003, the row `YAF.Http` of its allow-list for core packages, which this ADR extends

## Context

`spec/09-security.md` §3 makes bearer tokens (OIDC JWT) one of the two authentication schemes of `YAF.Http`: signature, issuer, audience, lifetime, algorithm and `typ` always validated, keys from the provider's HTTPS metadata, several providers selected by issuer. M4 builds it (`specs/0018-identity-tenancy/plan.md`, T36–T38, T82).

The platform's handler for this is `Microsoft.AspNetCore.Authentication.JwtBearer`. It is a NuGet package, not part of the ASP.NET Core shared framework. ADR-0003's row for `YAF.Http` allows "the ASP.NET Core shared framework, `Microsoft.AspNetCore.OpenApi`" and says that adding to the table requires a superseding ADR; `tests/Architecture.Tests/DependencyTests.cs` refuses this package by name (`HttpDependencies_AspNetCoreNuGetPackage_IsRefused`). On 2026-12-01 the owner agreed to the dependency (plan 0018, decision log Q1).

Verified on nuget.org (`https://api.nuget.org/v3-flatcontainer/<id>/<version>/<id>.nuspec`) on 2026-12-02: `Microsoft.AspNetCore.Authentication.JwtBearer` 11.0.0, licence MIT, framework reference `Microsoft.AspNetCore.App`; for `net11.0` it depends on `Microsoft.IdentityModel.Protocols.OpenIdConnect` 8.19.2. Through it, by the `net10.0` groups of their nuspecs, come `Microsoft.IdentityModel.Protocols`, `.Tokens`, `.JsonWebTokens`, `.Logging` and `.Abstractions` 8.19.2, `System.IdentityModel.Tokens.Jwt` 8.19.2 and `Microsoft.Bcl.Cryptography` 10.0.2, each MIT, plus `Microsoft.Extensions.Logging.Abstractions`, which ADR-0003 already allows.

## Drivers

1. Token validation is done by reviewed platform code, never written by hand (ADR-0004; `yaf-security`).
2. `spec/09-security.md` §3 is met in full: metadata discovery, key rollover, several issuers.
3. Permissive licences only (ADR-0003, licence policy).
4. Few transitive packages in every app that references `YAF.Http`.

## Options considered

| Option | For | Against |
|---|---|---|
| **A — `Microsoft.AspNetCore.Authentication.JwtBearer` in `YAF.Http`** (chosen) | The platform's own handler, maintained with ASP.NET Core; metadata retrieval, key caching and rollover included; the scheme `09` §3 composes is in the package that composes it | Eight further packages in every app that references `YAF.Http`; a second release train (IdentityModel 8.x) to follow for advisories |
| B — a YAF validator over `System.Security.Cryptography`, or a handler of YAF's own over `Microsoft.IdentityModel.JsonWebTokens` | No package, or fewer packages | Hand-written token validation, metadata retrieval and key rollover: security code YAF would own and have to test to the standard of the platform's handler (plan 0018, alternatives rejected) |
| C — an adapter package of its own (`YAF.Http.JwtBearer`) | `YAF.Http` keeps its present row | Bearer is not optional in `09` §3: `UseYafHttp` composes it under the policy scheme, so every app would reference the adapter; a package that only moves the dependency |
| D — do nothing | No new dependency | M4 has no authentication; T36 and all that follows cannot be built |

## Decision

1. ADR-0003's allow-list row for `YAF.Http` reads: **the ASP.NET Core shared framework, `Microsoft.AspNetCore.OpenApi`, `Microsoft.AspNetCore.Authentication.JwtBearer` and the packages it brings** (listed in Context). No HTML sanitizer and no `Asp.Versioning`, as before.
2. Only `src/Http` references the package. The Controllers and MinimalApis packages and `YAF.Testing.Integration` receive it through their reference to `YAF.Http`; `YAF.Testing.Integration` may use its types to sign test tokens (`spec/15-testing.md` §3.2), never a scheme that bypasses validation.
3. `YAF.Http` uses the package only to implement the bearer scheme of `spec/09-security.md` §3. Unsigned tokens stay refused, and symmetric algorithms too, except for the Development issuer that section names; no option turns validation off.
4. The version is pinned in `Directory.Packages.props` (plan 0018, T2); the transitive packages are not pinned unless a security fix requires it (ADR-0032).
5. Every other row and rule of ADR-0003 stands, and ADR-0003 is not edited beyond its status line.

## Consequences

**Positive**

- Bearer validation is the code every ASP.NET Core app already trusts; YAF configures it, it does not reimplement it.
- One package gives discovery, key rollover and several issuers.

**Negative / costs**

- Every app that references `YAF.Http` restores the JwtBearer package, six `Microsoft.IdentityModel.*` packages, `System.IdentityModel.Tokens.Jwt` and `Microsoft.Bcl.Cryptography`, and may meet a version conflict with its own IdentityModel pin.
- IdentityModel ships on its own schedule: an advisory there means a pin bump in YAF (plan 0018, risks).
- The handler's defaults (`MapInboundClaims` `true`, for one) do not match `09` §3; YAF must set them and test that it does.
- The architecture test lists more assembly names to keep current when the package moves.

## Enforcement

| Mechanism | What it checks |
|---|---|
| `tests/Architecture.Tests`, `DependencyTests` (`IsAllowedForHttp`, `IsAllowedForTestingIntegration`) | `YAF.Http` and `YAF.Testing.Integration` reference only their allow-lists; the JwtBearer and IdentityModel assemblies are added by exact name (plan 0018, T3) |
| `DependencyTests.HttpDependencies_AspNetCoreNuGetPackage_IsRefused` | Another `Microsoft.AspNetCore.*` NuGet package is still refused (T3 names `Microsoft.AspNetCore.Mvc.Versioning`) |
| `Directory.Packages.props` and the plan's `factory:delta` `dependencies` | The pin is the declared one (ADR-0034) |
| CI licence check, NuGet audit, `dependency-review` (ADR-0003, ADR-0032) | Licences and known vulnerabilities of the package and its transitive packages |
| `tests/Http.Tests` bearer and startup tests (T36, T82) | The strict validation of `09` §3; review checks that no option weakens it |

## Guidance for agents

- Reference `Microsoft.AspNetCore.Authentication.JwtBearer` from `src/Http` only, never from another package under `src/`.
- Never add a further `Microsoft.AspNetCore.*` or `Microsoft.IdentityModel.*` package on the strength of this ADR; it covers this package and what it brings.
- Never write token validation, signature checks or metadata retrieval of your own; configure the handler.
- Never add an option that accepts unsigned tokens, symmetric algorithms outside the Development issuer of `09` §3, or a test scheme that skips validation.
- When an IdentityModel type seems needed in the public API of `YAF.Http`, stop and ask: it must be in the plan's declared delta.

## Related

- ADR-0003 — dependency policy; its row `YAF.Http` is extended by this ADR
- ADR-0004 — security by design; ADR-0015 — identity, authentication and authorization
- ADR-0032 — restore without lock files; ADR-0034 — declared guard changes
- `spec/09-security.md` §3; `spec/15-testing.md` §3.2; `spec/18-build-plan.md` §1 item 8
- `specs/0018-identity-tenancy/plan.md` (decision log Q1, T1–T3), `specs/0018-identity-tenancy/research.md` §2
