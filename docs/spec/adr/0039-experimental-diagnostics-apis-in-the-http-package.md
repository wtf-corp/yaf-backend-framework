# ADR-0039 — Experimental diagnostics APIs suppressed in the HTTP package

> **Status** Proposed
> **Date** 2026-12
> **Deciders** maintainers
> **Supersedes** in part: 0037, its guidance "Never suppress an experimental-API diagnostic of the package or its dependencies", for the two diagnostics named here; the rest of 0037 stands

## Context

ADR-0037 adds `Microsoft.AspNetCore.Diagnostics.Middleware` 11.0.1 to `YAF.Http` for the HTTP logging of `spec/12-observability.md` §2 rule 9 and the per-request buffering of rule 8 (plan 0020, Q3, T36, T37). Building T36 showed that the APIs it needs are experimental, which ADR-0037 did not record.

In 11.0.1, `AddHttpLoggingRedaction` and `LoggingRedactionOptions` carry `[Experimental("EXTEXP0013")]` (`specs/0020-configuration-observability/research.md` §5). In this repository a diagnostic of that kind fails the build, and ADR-0037 forbids its suppression without the owner. The redaction options are also what an app uses to allow-list a header (`RequestHeadersDataClasses`) or classify a route parameter (`RouteParameterDataClasses`), so an app that configures them sees the same diagnostic.

A second id is expected for T37. `specs/0020-configuration-observability/research.md` §5 finds `EXTEXP0003` mentioned in the `Microsoft.Extensions.Telemetry` assembly, at an API it does not name. In `Microsoft.AspNetCore.Diagnostics.Middleware` 11.0.1 it sits on one member only, the property `PerRequestLogBufferingOptions.IncludeScopes` (research §5). Whether T37 uses that property shows when T37 builds.

On 2026-12-05 the owner allowed the suppression of `EXTEXP0013` in `YAF.Http` and its tests, with `EXTEXP0003` to follow for T37, and asked for this record (plan 0020, T36; recorded on issue #1002). The logging generator that the same package brings is a separate decision, ADR-0040.

## Drivers

1. `12` §2 rules 8 and 9 are built with the library ADR-0037 chose.
2. An experimental API is used knowingly, in as few places as possible, and its changes are noticed.

## Options considered

| Option | For | Against |
|---|---|---|
| **A — suppress the two ids in `YAF.Http` and `Http.Tests` only** (chosen) | The library and redaction mode the spec names; the pin decides when a changed API arrives | Experimental APIs in a shipped package; their shape may change on an update; the suppression covers the whole id in the whole project (Consequences) |
| B — HTTP logging on the shared framework's `IHttpLoggingInterceptor`, no package (ADR-0037 option B) | No experimental API | Logs the route template, not the mode rule 9 names; no per-request buffering; already rejected in ADR-0037 |
| C — defer T36 and T37 until the APIs are stable | Nothing experimental ships | `12` §2 rules 8 and 9 stay unbuilt for an unknown time |
| D — suppress the two ids at each call site, with `#pragma warning disable`/`restore` or `[SuppressMessage]` | A new call to an API with a suppressed id still fails the build | The suppressions are scattered through the code and the tests, more of them to maintain, and harder to check mechanically than one entry per project file |

## Decision

1. `EXTEXP0013` is suppressed with `<NoWarn>` in `src/Http/Http.csproj` and `tests/Http.Tests/Http.Tests.csproj` only, each with a comment naming the APIs that need it, the version and the owner's decision. T37 adds `EXTEXP0003` the same way if its build reports it. No other diagnostic id, no other project, no `#pragma` and no global suppression. `<NoWarn>` wins over option D by the owner's decision of 2026-12-05 (#1002, #1055): it is one place per project, which the repository test of issue #1062 checks mechanically. The cost remains: `<NoWarn>` silences the whole id for the whole project: any API carrying `EXTEXP0013` or `EXTEXP0003` then compiles there without a diagnostic, not only the ones named in the comment. A new call site inside those two projects compiles silently, and only review notices it.
2. The version stays pinned (ADR-0037 decision 4). A package update is the moment the experimental APIs may change: T36's and T37's tests decide whether it is taken.

## Consequences

**Positive**

- HTTP logging and buffering use the platform's redaction, as ADR-0037 intended.
- Every other experimental id still fails the build, also in `YAF.Http`.

**Negative / costs**

- `YAF.Http` ships code that calls experimental APIs; an app that configures the redaction options needs the same suppression in its own project.
- In `YAF.Http` and `Http.Tests` a new call to another API with `EXTEXP0013` or `EXTEXP0003` is not flagged by the build. Only review notices it.
- A package update may change or remove those APIs, and is taken only when the tests pass.

## Enforcement

| Mechanism | What it checks |
|---|---|
| The build (experimental diagnostics are errors) | Any experimental API outside the two suppressed ids fails, also in `YAF.Http` |
| `Directory.Packages.props` and the plan's `factory:delta` (ADR-0034) | The version changes only through a declared pin |
| `tests/Http.Tests`, `HttpLoggingTests` (T36) | Off by default, no bodies, allow-listed headers, route parameters redacted, no query string |
| `tests/Architecture.Tests/ExperimentalDiagnosticsTests.cs` (issue #1062, plan 0020): reads every `*.csproj` and `Directory.Build.*` and allows `EXTEXP` ids only in the two projects above | That the suppression does not spread to another project or another id |
| Review | Until that test exists, the projects and ids in `<NoWarn>`; always, a new call site of an API with a suppressed id in `YAF.Http` |

## Guidance for agents

- Do not add `EXTEXP0013` or `EXTEXP0003` to any other project, and do not add any other experimental id; stop and ask.
- When a new experimental diagnostic appears after a package update, stop and ask; do not widen the suppression.
- Before calling a new API in `YAF.Http`, check whether it is experimental: the build will not tell you for the suppressed ids. Name it in the `<NoWarn>` comment, or stop and ask.

## Related

- ADR-0037 — the middleware package in `YAF.Http`; its guidance on experimental diagnostics is superseded in part by this ADR
- ADR-0040 — the logging generator that the same package brings
- ADR-0003 — dependency policy; ADR-0016 — observability; ADR-0034 — declared guard changes
- `spec/12-observability.md` §2 rules 8, 9
- `specs/0020-configuration-observability/plan.md` (Q3, T36, T37), `specs/0020-configuration-observability/research.md` §5, §8
