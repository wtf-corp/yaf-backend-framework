# 0021 — Maintenance of M5: research

What the plan relies on beyond the code of this repository, checked on 2026-12-06 against `main` at 0b84454.

## §1 The two flaky `TelemetryMiddlewareTests`

**Reported.** #1096 lists `TelemetryMiddlewareTests.Invoke_Exception_SetsErrorStatusAndRethrows` (2 failures in 3 runs on a branch of plan 0020) and `RequestSpan_WithoutContext_CarriesNeither` (one CI failure on #1085, two spans found). Both assert on the spans that `TelemetryCapture` (`tests/Application.Tests/Pipeline/TelemetryFixtures.cs`) collects.

**Cause and fix.** The capture listened to the static activity source `YAF.Application`, so it also recorded the spans of tests running in parallel, such as those of `LogPayloadTests`. #1088 (1dcc91f, on `main` before 0b84454) records only the activities that stop in the async flow that created the capture (an `AsyncLocal<bool>` set in its constructor). Both tests use that capture (`TelemetryMiddlewareTests`, line 16).

**Check.** On 0b84454, in this planner's worktree: `dotnet build tests/Application.Tests -c Release`, then `dotnet test --project tests/Application.Tests -c Release --no-build` five times at once, four rounds. 20 of 20 runs: 313 tests, `failed: 0`. The exit check of plan 0020 on #964 (0b84454) passed X2 and X3 as well. Verdict: fixed. Check E1 of this plan repeats the load run at the end.

## §2 Health checks in `Microsoft.Extensions.Diagnostics.HealthChecks`

Pinned at 11.0.0 (`Directory.Packages.props`). Read in the source on `dotnet/aspnetcore` `main`, 2026-12-06:

- `src/HealthChecks/HealthChecks/src/DefaultHealthCheckService.cs`. The constructor calls `ValidateRegistrations`, which throws `ArgumentException` "Duplicate health checks were registered with the name(s): …". In `RunCheckAsync`, `catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)` turns the check's own timeout into an entry with the registration's failure status, the description "A timeout occurred while running check." and the exception. A cancellation by the caller is not caught there and propagates.
- `src/HealthChecks/HealthChecks/src/DependencyInjection/HealthCheckServiceCollectionExtensions.cs`. `AddHealthChecks` registers `DefaultHealthCheckService` as `HealthCheckService` and `HealthCheckPublisherHostedService` as an `IHostedService`.
- `src/HealthChecks/HealthChecks/src/HealthCheckPublisherHostedService.cs`. Its constructor takes `HealthCheckService`. Hosted services are created when the host starts, so the duplicate-name check runs at startup.

What follows for #1081 ("Where each item goes", item 11):

- Two contexts with the same simple name give two checks named `yaf.database.<Name>`. The host then fails at startup with that `ArgumentException`, naming the duplicate. Nothing collides silently.
- YAF's two checks catch `OperationCanceledException` whenever their token is cancelled, so a caller's cancellation also gives the failure status. The check gets only the linked token and cannot tell the caller from the timeout. Letting the service handle the timeout instead would add its description and exception to the entry, which `docs/articles/persistence.md` (line 150) rules out. The report of a cancelled call goes back only to the caller that cancelled it.

## §3 How `Microsoft.Extensions.Logging` picks a filter rule

Read in `src/libraries/Microsoft.Extensions.Logging/src/LoggerRuleSelector.cs` on `dotnet/runtime` `main`, 2026-12-06 (the shared framework 11.0 of `global.json`):

- For each provider and category, one rule wins: the rules of that provider (by full type name or alias) before rules without a provider, then the longest matching category, then the last one. Its `LogLevel` and its `Filter` apply. Without a rule, `MinLevel` applies.
- A category may hold one `*`: the text before it must be a prefix and the text after it a suffix of the category, both compared ignoring case. A second `*` throws `InvalidOperationException`.

`HostingLogFilters` (`src/Http/Logging/HostingLogFilters.cs`) adds, for each provider, one rule per category with the exact category name. That rule is longer than any app rule that matches, so it wins. Its level is the maximum over the app's rules with an exact prefix, but it skips rules whose category contains `*`, and it sets no filter. So an app's rule `Microsoft.AspNetCore.*` at `None`, or a rule with a filter function, no longer applies to hosting's category. That is the defect T10 fixes: the level floor and the filter come from the rule the selector would have chosen without YAF's rule.

## Sources

- https://github.com/dotnet/aspnetcore/blob/main/src/HealthChecks/HealthChecks/src/DefaultHealthCheckService.cs
- https://github.com/dotnet/aspnetcore/blob/main/src/HealthChecks/HealthChecks/src/DependencyInjection/HealthCheckServiceCollectionExtensions.cs
- https://github.com/dotnet/aspnetcore/blob/main/src/HealthChecks/HealthChecks/src/HealthCheckPublisherHostedService.cs
- https://github.com/dotnet/runtime/blob/main/src/libraries/Microsoft.Extensions.Logging/src/LoggerRuleSelector.cs

The sources were read on `main`, not on the 11.0 release tags. The tickets that rely on them (T10) confirm the behaviour with their first test on the pinned versions.
