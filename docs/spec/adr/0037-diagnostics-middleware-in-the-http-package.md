# ADR-0037 — ASP.NET Core diagnostics middleware in the HTTP package

> **Status** Proposed; guidance on experimental diagnostics superseded in part by ADR-0039
> **Date** 2026-12
> **Deciders** maintainers
> **Supersedes** in part: 0003, the row `YAF.Http` of its allow-list for core packages, which this ADR extends

## Context

`spec/12-observability.md` §2 rule 9 makes HTTP logging opt-in through `AddYafHttpLogging()`, with route parameters redacted per `RequestPathParameterRedactionMode.Strict` unless classified public. Rule 8 makes per-request buffering of `Debug` logs, flushed when the request fails, available and off by default (`Telemetry:LogBuffering`). M5 builds both in `YAF.Http` (`specs/0020-configuration-observability/plan.md`, T36, T37).

`RequestPathParameterRedactionMode` and the per-request buffer (`AddPerIncomingRequestBuffer`) are in `Microsoft.AspNetCore.Diagnostics.Middleware`, not in the ASP.NET Core shared framework and not in `Microsoft.Extensions.Telemetry` (`specs/0020-configuration-observability/research.md` §5, with the sources it cites). ADR-0003's row for `YAF.Http` allows "the ASP.NET Core shared framework, `Microsoft.AspNetCore.OpenApi`", extended by ADR-0035 with `Microsoft.AspNetCore.Authentication.JwtBearer`; adding to the table requires a superseding ADR. `tests/Architecture.Tests/DependencyTests.cs` refuses the package today (`IsAllowedForHttp`). On 2026-12-05 the owner agreed to the dependency (plan 0020, Q3, option (a)).

Verified on nuget.org on 2026-12-04 (research §2): `Microsoft.AspNetCore.Diagnostics.Middleware` 11.0.1, licence MIT, framework reference `Microsoft.AspNetCore.App`; it depends on `Microsoft.Extensions.Compliance.Abstractions`, `.Compliance.Redaction`, `.DependencyInjection.AutoActivation`, `.Telemetry.Abstractions` and `.Telemetry` 11.0.1. `Microsoft.Extensions.Telemetry` in turn brings `Microsoft.Extensions.AmbientMetadata.Application` 11.0.1, `Microsoft.Extensions.Logging.Configuration` and `Microsoft.Extensions.ObjectPool` 11.0.0. All are Microsoft packages under MIT, and all but the middleware package match the `Microsoft.Extensions.*` row of `YAF.Application` and `YAF.Infrastructure`.

## Drivers

1. Logs hold no directly identifying data (`12` §2 rule 3): route parameters are redacted by reviewed platform code, not by a parser of YAF's own.
2. `12` §2 rules 8 and 9 are met as written, with the redaction mode the spec names.
3. Permissive licences only (ADR-0003, licence policy).
4. Few transitive packages in every app that references `YAF.Http`.

## Options considered

| Option | For | Against |
|---|---|---|
| **A — `Microsoft.AspNetCore.Diagnostics.Middleware` in `YAF.Http`** (chosen) | The library `12` §2 rule 9 names; redaction of route parameters through the classification and redactors of `11` §3; per-request buffering included; MIT, from Microsoft; precedent ADR-0035 | One more ASP.NET Core NuGet package and the `Microsoft.Extensions.Telemetry` family in every app that references `YAF.Http`; a further package to follow for advisories |
| B — HTTP logging on the shared framework's `IHttpLoggingInterceptor`, no package | No new dependency | Logs the route template instead of the path, so not the redaction mode rule 9 names; no per-request buffering, a deviation from rule 8 (plan 0020, alternatives rejected) |
| C — both features to M9 | No new dependency in M5 | `12` §2 rules 8 and 9 stay unbuilt, and the observability milestone closes without them |
| D — do nothing | No new dependency | Rules 8 and 9 are never met, or are met by hand-written redaction in a security-relevant path |

## Decision

1. ADR-0003's allow-list row for `YAF.Http` reads: **the ASP.NET Core shared framework, `Microsoft.AspNetCore.OpenApi`, `Microsoft.AspNetCore.Authentication.JwtBearer` and the packages it brings (ADR-0035), `Microsoft.AspNetCore.Diagnostics.Middleware` and the packages it brings** (listed in Context). No HTML sanitizer and no `Asp.Versioning`, as before.
2. Only `src/Http` references the package. The Controllers and MinimalApis packages and `YAF.Testing.Integration` receive it through their reference to `YAF.Http`.
3. `YAF.Http` uses the package only for the HTTP logging of `12` §2 rule 9 and the per-request buffering of rule 8. Both stay off by default; bodies are never logged, and no option logs route parameters in clear unless they are classified public.
4. The version, 11.0.1, is pinned in `Directory.Packages.props` (plan 0020, T2); the transitive packages are not pinned unless a security fix requires it (ADR-0032).
5. Every other row and rule of ADR-0003 stands, and ADR-0003 is not edited beyond its status line.

## Consequences

**Positive**

- Route-parameter redaction and request buffering are the platform's code; YAF configures them and tests the result, with the same classifications and redactors as every other log (`11` §3).

**Negative / costs**

- Every app that references `YAF.Http` restores the middleware package and the `Microsoft.Extensions.Telemetry` and `Compliance` packages it brings, even when HTTP logging and buffering are off.
- `Microsoft.Extensions.Telemetry` mentions an experimental diagnostic (`EXTEXP0003`, research §5). A call of an experimental API fails the build; it is named by the ticket and never suppressed without the owner.
- The exact output of `Strict` for a route parameter is checked only by T36's tests (research §8); a change in a later version shows there.
- The architecture test lists more assembly names to keep current when the package moves.

## Enforcement

| Mechanism | What it checks |
|---|---|
| `tests/Architecture.Tests`, `DependencyTests` (`IsAllowedForHttp`) | `YAF.Http` references only its allow-list; the middleware and its `Microsoft.Extensions.*` assemblies are added by exact name (plan 0020, T3, `HttpDependencies_DiagnosticsMiddleware_IsAllowed`) |
| `DependencyTests.HttpDependencies_AspNetCoreNuGetPackage_IsRefused` | Another `Microsoft.AspNetCore.*` NuGet package is still refused |
| `Directory.Packages.props` and the plan's `factory:delta` `dependencies` | The pin is the declared one (ADR-0034) |
| CI licence check, NuGet audit, `dependency-review` (ADR-0003, ADR-0032) | Licences and known vulnerabilities of the package and its transitive packages |
| `tests/Http.Tests` (`HttpLoggingTests`, T36; buffering tests, T37) | Off by default, no bodies, allow-listed headers, route parameters redacted, no query string; buffered `Debug` flushed only when a request fails |

## Guidance for agents

- Reference `Microsoft.AspNetCore.Diagnostics.Middleware` from `src/Http` only, never from another package under `src/`.
- Never add a further `Microsoft.AspNetCore.*` package on the strength of this ADR; it covers this package and what it brings.
- Never log request bodies or query strings, and never set a redaction mode other than `Strict` for unclassified route parameters.
- Never suppress an experimental-API diagnostic of the package or its dependencies; stop and ask.
- When a type of the package seems needed in the public API of `YAF.Http`, stop and ask: it must be in the plan's declared delta.

## Related

- ADR-0003 — dependency policy; its row `YAF.Http` is extended by this ADR
- ADR-0035 — JWT bearer in the HTTP package, the same extension for authentication
- ADR-0005 — compliance by design; ADR-0016 — observability; ADR-0032 — restore without lock files; ADR-0034 — declared guard changes
- `spec/12-observability.md` §2 rules 8, 9; `spec/11-privacy-and-compliance.md` §3
- `specs/0020-configuration-observability/plan.md` (Q3, T1–T3, T36, T37), `specs/0020-configuration-observability/research.md` §2, §5
