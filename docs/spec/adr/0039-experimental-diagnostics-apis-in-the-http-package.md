# ADR-0039 — Experimental diagnostics APIs in the HTTP package and the replaced logging generator

> **Status** Proposed
> **Date** 2026-12
> **Deciders** maintainers
> **Supersedes** in part: 0037, its guidance "Never suppress an experimental-API diagnostic of the package or its dependencies", for the two diagnostics named here; the rest of 0037 stands

## Context

ADR-0037 adds `Microsoft.AspNetCore.Diagnostics.Middleware` 11.0.1 to `YAF.Http` for the HTTP logging of `spec/12-observability.md` §2 rule 9 and the per-request buffering of rule 8 (plan 0020, Q3, T36, T37). Building T36 showed two facts that ADR-0037 did not record.

1. **The APIs are experimental.** In 11.0.1, `AddHttpLoggingRedaction` and `LoggingRedactionOptions` carry `[Experimental("EXTEXP0013")]`. The assembly also carries `EXTEXP0003`, which `specs/0020-configuration-observability/research.md` §5 expects on the buffering API that T37 calls. In this repository a diagnostic of that kind fails the build, and ADR-0037 forbids its suppression without the owner. The redaction options are also what an app uses to allow-list a header (`RequestHeadersDataClasses`) or classify a route parameter (`RouteParameterDataClasses`), so an app that configures them sees the same diagnostic.
2. **The logging generator is replaced.** `Microsoft.Extensions.Telemetry.Abstractions` 11.0.1, which the middleware package brings, has `buildTransitive` files that set `DisableMicrosoftExtensionsLoggingSourceGenerator` and remove the `[LoggerMessage]` generator of `Microsoft.Extensions.Logging.Abstractions`; its own generator, `Microsoft.Gen.Logging`, generates the methods instead. The files flow to `YAF.Http` and to every project that references it, apps included. From T15 on (plan 0020), `YAF.Application` references `Microsoft.Extensions.Telemetry.Abstractions` 11.0.1 directly, for the execution context's log enricher. The files then flow to every project that references `YAF.Application`: in practice every YAF package above Domain and every app. The spec expects this generator: `12` §2 rule 4 (`[LogProperties]`) and `research.md` §5. Two things change for a logger provider:
   - the state values of a record come in a different order (in `YafExceptionHandler`'s `Unhandled`: `TraceId`, `ExceptionType`, `{OriginalFormat}` instead of `ExceptionType`, `TraceId`, `{OriginalFormat}`);
   - the state object is emptied once the log call returns, so a provider that keeps a reference to it instead of copying its values reads nothing afterwards. On T15's branch this failed two `Http.Tests` (`ExceptionHandlerTests.UnhandledExceptionInDispatchedHandler_IsLoggedOnceWithTheTraceId`, `RefusalTests.BadToken_RecordsAuthnFailedWithoutTheToken`): the test logger kept the state object. The fix, `RecordingLoggerProvider` copying the values during the call, is in T36.

On 2026-12-05 the owner allowed the suppression of `EXTEXP0013` in `YAF.Http` and its tests, with `EXTEXP0003` to follow for T37, and asked for this record (plan 0020, T36; recorded on issue #1002). On the same day the owner accepted the generator change for `YAF.Application` and its consumers from T15 (recorded on issue #979, option 1). T15 calls no experimental API and needs no suppression.

## Drivers

1. `12` §2 rules 8 and 9 are built with the library ADR-0037 chose.
2. An experimental API is used knowingly, in as few places as possible, and its changes are noticed.
3. A change to how every app's log methods are generated is written down, not discovered.

## Options considered

| Option | For | Against |
|---|---|---|
| **A — suppress the two diagnostics in `YAF.Http` and `Http.Tests` only; record the generator change** (chosen) | The library and redaction mode the spec names; the pin decides when a changed API arrives | Experimental APIs in a shipped package; their shape may change on an update; every app gets `Microsoft.Gen.Logging` |
| B — HTTP logging on the shared framework's `IHttpLoggingInterceptor`, no package (ADR-0037 option B) | No experimental API, no replaced generator | Logs the route template, not the mode rule 9 names; no per-request buffering; already rejected in ADR-0037 |
| C — defer T36 and T37 until the APIs are stable | Nothing experimental ships | `12` §2 rules 8 and 9 stay unbuilt for an unknown time |

## Decision

1. `EXTEXP0013` (`AddHttpLoggingRedaction`, `LoggingRedactionOptions`) is suppressed with `<NoWarn>` in `src/Http/Http.csproj` and `tests/Http.Tests/Http.Tests.csproj` only, each with a comment naming the APIs, the version and the owner's decision. T37 adds `EXTEXP0003` the same way, for the buffering API only. No other diagnostic id, no other project, no `#pragma` and no global suppression.
2. The version stays pinned (ADR-0037 decision 4). A package update is the moment the experimental APIs may change: T36's and T37's tests decide whether it is taken.
3. YAF accepts that `Microsoft.Gen.Logging` generates the `[LoggerMessage]` methods of every project that references `YAF.Http` or, from T15 on, `YAF.Application`. YAF code and tests do not depend on the order of a record's state values, and a logger provider of YAF's, test providers included, copies the values during the log call.

## Consequences

**Positive**

- HTTP logging and buffering use the platform's redaction, as ADR-0037 intended.
- The generator `research.md` §5 describes (classification-aware parameters, `[LogProperties]`) is the one in use wherever `YAF.Application` is (before T15: wherever `YAF.Http` is).

**Negative / costs**

- `YAF.Http` ships code that calls experimental APIs; an app that configures the redaction options needs the same suppression in its own project.
- A package update may change or remove those APIs, and is taken only when the tests pass.
- Every YAF package above Domain and every app that references `YAF.Application` has its log methods generated by `Microsoft.Gen.Logging`: a provider that relied on the order of state values, or kept the state object, behaves differently.

## Enforcement

| Mechanism | What it checks |
|---|---|
| The build (experimental diagnostics are errors) | Any experimental API outside the two suppressed ids fails, also in `YAF.Http` |
| `Directory.Packages.props` and the plan's `factory:delta` (ADR-0034) | The version changes only through a declared pin |
| `tests/Http.Tests`, `HttpLoggingTests` (T36) | Off by default, no bodies, allow-listed headers, route parameters redacted, no query string |
| `tests/Http.Tests`, `RecordingLoggerProvider`, `ExceptionHandlerTests` and `RefusalTests` | The test provider copies values during the call; assertions on values do not depend on their order |
| `src/Application/Application.csproj` (T15) | The direct reference to `Microsoft.Extensions.Telemetry.Abstractions` that brings the generator to `YAF.Application`'s consumers; no `<NoWarn>` there |
| Review | That `<NoWarn>` names only these ids, in only these projects |

## Guidance for agents

- Do not add `EXTEXP0013` or `EXTEXP0003` to any other project, and do not add any other experimental id; stop and ask.
- When a new experimental diagnostic appears after a package update, stop and ask; do not widen the suppression.
- In a logger provider, copy a record's state values during the log call; in a test, compare values by name, not by position.

## Related

- ADR-0037 — the middleware package in `YAF.Http`; its guidance on experimental diagnostics is superseded in part by this ADR
- ADR-0003 — dependency policy; ADR-0016 — observability; ADR-0034 — declared guard changes
- `spec/12-observability.md` §2 rules 8, 9
- `spec/12-observability.md` §2 rule 4
- `specs/0020-configuration-observability/plan.md` (Q3, T15, T36, T37), `specs/0020-configuration-observability/research.md` §5, §8
