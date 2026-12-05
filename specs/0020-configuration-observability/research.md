# 0020 — Configuration and observability (M5): research

What the plan relies on that was looked up, with sources and versions. Checked on 2026-12-04 against `main` at 01bda92, on Windows 11 with the .NET SDK 11.0.100 (`global.json`), the reference packs `Microsoft.NETCore.App.Ref` and `Microsoft.AspNetCore.App.Ref` 11.0.0, and the NuGet feed (`api.nuget.org`, flat container and `.nuspec` files). The XML documentation files of the packages in the local NuGet cache were read for type and member names; nothing below was taken from memory.

## 1. What the shared frameworks hold

`C:/Program Files/dotnet/shared/Microsoft.NETCore.App/11.0.0/` holds, of `Microsoft.Extensions.*`: `Caching.Abstractions`, `Configuration.Abstractions`, `DependencyInjection.Abstractions`, `Diagnostics.Abstractions`, `FileProviders.Abstractions`, `Hosting.Abstractions`, `Logging.Abstractions`, `Options`, `Primitives` (as plan 0013's research §3 found). Its reference pack ships two source generators under `analyzers/dotnet/cs/`: `Microsoft.Extensions.Logging.Generators.dll` (`[LoggerMessage]`) and `Microsoft.Extensions.Options.SourceGeneration.dll` (`[OptionsValidator]`).

Not in `Microsoft.NETCore.App`: `Microsoft.Extensions.Configuration.Binder`, `Microsoft.Extensions.Options.ConfigurationExtensions` (`BindConfiguration`), `Microsoft.Extensions.Diagnostics.HealthChecks`, `Microsoft.Extensions.Hosting`. They are in `Microsoft.AspNetCore.App/11.0.0/`, which `YAF.Http` references and `YAF.Application`, `YAF.Infrastructure` and `YAF.Persistence.EfCore` do not. The ASP.NET Core reference pack also ships `Microsoft.Extensions.Configuration.Binder.SourceGeneration.dll`.

Consequence: `AddYafOptions` in `YAF.Application` needs a package for binding (§3), and the health checks of `YAF.Infrastructure` need one (§6).

`Microsoft.Extensions.Options` 11.0 declares `IAsyncStartupValidator` with `ValidateAsync(CancellationToken)` next to `IStartupValidator` (`packs/Microsoft.NETCore.App.Ref/11.0.0/ref/net11.0/Microsoft.Extensions.Options.xml`).

## 2. Packages: versions, licences, dependencies

Latest stable versions on 2026-12-04, licence and `net11.0` dependencies from each `.nuspec`.

| Package | Version | Licence | Dependencies (net11.0 group, or net10.0 where none) | For |
|---|---|---|---|---|
| `Microsoft.Extensions.Options.ConfigurationExtensions` | 11.0.0 | MIT | `Microsoft.Extensions.Configuration.Binder` 11.0.0 (which needs `Microsoft.Extensions.Configuration` 11.0.0) | `BindConfiguration` in `AddYafOptions` (`YAF.Application`) |
| `Microsoft.Extensions.Compliance.Redaction` | 11.0.1 | MIT | `Compliance.Abstractions` 11.0.1, `Options.ConfigurationExtensions` 11.0.0 | `AddRedaction`, `HmacRedactor`, `ErasingRedactor` (`YAF.Infrastructure`) |
| `Microsoft.Extensions.Telemetry` | 11.0.1 | MIT | `AmbientMetadata.Application`, `DependencyInjection.AutoActivation`, `Telemetry.Abstractions` (11.0.1), `Logging.Configuration`, `ObjectPool` (11.0.0) | `EnableRedaction`, `EnableEnrichment`, `AddTraceBasedSampler`, `AddServiceLogEnricher` (`YAF.Infrastructure`) |
| `Microsoft.Extensions.Telemetry.Abstractions` | 11.0.1 | MIT | `Compliance.Abstractions` 11.0.1, `ObjectPool` 11.0.0 | `ILogEnricher`, `AddLogEnricher`, `LogPropertiesAttribute` (`YAF.Application`; analyzer tests) |
| `Microsoft.Extensions.Diagnostics.Testing` | 11.0.1 | MIT | `Telemetry.Abstractions` 11.0.1, `Logging` 11.0.0, `Options.ConfigurationExtensions` 11.0.0 | `FakeLogCollector`, `MetricCollector<T>` (`YAF.Testing`, named in `15` §3) |
| `Microsoft.Extensions.Diagnostics.HealthChecks` | 11.0.0 | MIT | `Diagnostics.HealthChecks.Abstractions` 11.0.0 | `IHealthCheck`, `AddHealthChecks()` with tags and timeouts (`YAF.Infrastructure`) |
| `Microsoft.AspNetCore.Diagnostics.Middleware` | 11.0.1 | MIT | framework reference `Microsoft.AspNetCore.App`; `Compliance.Abstractions`, `Compliance.Redaction`, `DependencyInjection.AutoActivation`, `Telemetry.Abstractions`, `Telemetry` (11.0.1) | HTTP logging redaction and per-request log buffering (`YAF.Http`, Q3) |

All are Microsoft packages under MIT. The first six match the allow-list row of ADR-0003 for `YAF.Application`, `YAF.Infrastructure` (`Microsoft.Extensions.*`, `Microsoft.Extensions.Compliance.*`, `Microsoft.Extensions.Telemetry.Abstractions`) and `YAF.Testing` (ADR-0003 row and `15` §3, which names `Microsoft.Extensions.Diagnostics.Testing`). The last one is not on the row for `YAF.Http` ("The ASP.NET Core shared framework, `Microsoft.AspNetCore.OpenApi`"), so it needs an ADR (Q3), as `Microsoft.AspNetCore.Authentication.JwtBearer` needed ADR-0035.

## 3. Binding inside a generic helper

The configuration binding source generator works by C# interceptors at each call site of `Bind`, `Get`, `BindConfiguration` and the like, and needs the target type at that site ([configuration generator](https://learn.microsoft.com/dotnet/core/extensions/configuration-generator)). Inside `AddYafOptions<TOptions>(section)` the type is a type parameter. Diagnostic SYSLIB1104 is "The generator cannot determine the target configuration type" ([SYSLIB1100–1118](https://learn.microsoft.com/dotnet/fundamentals/syslib-diagnostics/syslib1100-1118)). So a one-argument `AddYafOptions<TOptions>(section)` binds with the run-time binder, and `10` §1 rule 8 ("configuration binding … source generated") cannot hold with the spec's call shape. Q4.

`[OptionsValidator]` (`OptionsValidatorAttribute`) carries `[AttributeUsage(AttributeTargets.Class | AttributeTargets.Struct)]` and no `[Conditional]` ([source](https://source.dot.net/Microsoft.Extensions.Options/OptionsValidatorAttribute.cs.html)), so it stays in metadata and `AddYafOptions<TOptions>` can find the one validator marked with it in the options type's assembly.

## 4. How the host runs startup validation (.NET 11)

From `Microsoft.Extensions.Hosting/Internal/Host.cs` ([source](https://source.dot.net/Microsoft.Extensions.Hosting/Internal/Host.cs.html)), `StartAsync`:

1. Startup validation runs before any hosted service is resolved. The host resolves `IStartupValidator` and every `IAsyncStartupValidator`. A registered `IStartupValidator` that is **not** also an `IAsyncStartupValidator` is run alone, synchronously; otherwise every `IAsyncStartupValidator` is awaited, and the built-in instance is not validated twice when it is resolved as both.
2. Each `OptionsValidationException` is collected, aggregated failures are flattened; one failure is rethrown as is, several as an `AggregateException`.
3. Then `StartingAsync` of each `IHostedLifecycleService`, `StartAsync`, `StartedAsync`. With `ServicesStartConcurrently` false (the default) the first exception stops the loop (`abortOnFirstException = !concurrent`).

Consequences for the plan:

- The four checks that M3 and M4 run in `StartingAsync` (`HandlerStartupCheck`, `MarkupStartupCheck`, `ErrorCatalogStartupCheck`, `SecurityEventStartupCheck`) stop at the first failure and run only after options validation succeeded. They do not report together with options failures, as `10` §1 rule 3 requires.
- An `IAsyncStartupValidator` runs at the same point as options validation, before any hosted service. That is where YAF's runner belongs. Whether the built-in options validator of 11.0.0 is also an `IAsyncStartupValidator` decides whether YAF's runner is reached at all when an option fails; the first test of the runner's ticket proves the behaviour with one invalid section and one failed check, and the implementer stops if the host does not run both (Risks).

## 5. Redaction and telemetry types

From the XML documentation of the 11.0.1 packages:

- `Microsoft.Extensions.Compliance.Abstractions`: `IRedactorProvider`, `Redactor`, `NullRedactor`, `NullRedactorProvider`, `IRedactionBuilder` (`SetRedactor<T>(params DataClassificationSet[])`, `SetFallbackRedactor<T>()`), `DataClassification`, `DataClassificationSet`. No erasing redactor: `YAF.Application`'s fallback for hosts without `AddYafRedaction` derives its own from `Redactor`.
- `Microsoft.Extensions.Compliance.Redaction`: `ErasingRedactor`, `HmacRedactor`, `HmacRedactorOptions` (`KeyId`, `Key`), `RedactionExtensions.SetHmacRedactor(builder, Action<HmacRedactorOptions>, params DataClassificationSet[])` and an overload taking an `IConfigurationSection`, `RedactionServiceCollectionExtensions.AddRedaction(services[, configure])`. No masking redactor: the `***` of `11` §3 is YAF's own. The 11.0.1 assembly carries no `EXTEXP0002` (the experimental id the HMAC redactor had in early versions).
- `Microsoft.Extensions.Telemetry`: `LoggingRedactionExtensions.EnableRedaction`, `LoggingEnrichmentExtensions.EnableEnrichment`, `SamplingLoggerBuilderExtensions.AddTraceBasedSampler`, `AddRandomProbabilisticSampler`, `AddSampler<T>`, `GlobalBufferLoggingBuilderExtensions.AddGlobalBuffer`, `ApplicationEnricherServiceCollectionExtensions.AddServiceLogEnricher`. The assembly mentions `EXTEXP0003` (an experimental API somewhere in it); the ticket that uses the package names any experimental API it calls, and does not suppress the diagnostic (Risks).
- `Microsoft.Extensions.Telemetry.Abstractions`: `ILogEnricher`, `IStaticLogEnricher`, `IEnrichmentTagCollector`, `EnrichmentServiceCollectionExtensions.AddLogEnricher<T>`, `LogPropertiesAttribute`, `LogPropertyIgnoreAttribute`, `TagProviderAttribute`, `GlobalLogBuffer`, `PerRequestLogBuffer`. Its analyzers folder holds `Microsoft.Gen.Logging.dll`, the logging generator that understands `[LogProperties]` and classified parameters.
- Per-request buffering (`AddPerIncomingRequestBuffer`) is in `Microsoft.AspNetCore.Diagnostics.Middleware`, not in `Microsoft.Extensions.Telemetry` ([log buffering](https://learn.microsoft.com/dotnet/core/extensions/log-buffering), [source](https://source.dot.net/Microsoft.AspNetCore.Diagnostics.Middleware/Buffering/PerIncomingRequestLoggingBuilderExtensions.cs.html)), and so is `RequestPathParameterRedactionMode`, which `12` §2 rule 9 names. Trace-based sampling is `builder.Logging.AddTraceBasedSampler()` ([log sampling](https://learn.microsoft.com/dotnet/core/extensions/log-sampling)).
- `Microsoft.Extensions.Diagnostics.Testing`: `FakeLogCollector`, `FakeLogRecord`, `FakeLogger`, `FakeLoggerProvider`, `AddFakeLogging`, `MetricCollector<T>`, `CollectedMeasurement<T>`.

Checked in the 11.0.1 packages in the local NuGet cache, for ADR-0039 and ADR-0040:

- `Microsoft.AspNetCore.Diagnostics.Middleware` 11.0.1, `lib/net11.0/Microsoft.AspNetCore.Diagnostics.Middleware.dll`: both overloads of `HttpLoggingServiceCollectionExtensions.AddHttpLoggingRedaction` and the type `LoggingRedactionOptions` carry `[Experimental("EXTEXP0013")]`. Read from the assembly's metadata with `System.Reflection.Metadata`; the XML documentation does not mention it.
- Same assembly, same check (the assembly, its types, methods, properties, fields and events): `[Experimental("EXTEXP0003")]` is on the property `PerRequestLogBufferingOptions.IncludeScopes`, and on no other member of the assembly.
- `Microsoft.Extensions.Telemetry.Abstractions` 11.0.1, `buildTransitive/net8.0/Microsoft.Extensions.Telemetry.Abstractions.props` (the same in `net6.0`): sets `DisableMicrosoftExtensionsLoggingSourceGenerator` to `true`.
- Same package, `buildTransitive/net8.0/Microsoft.Extensions.Telemetry.Abstractions.targets` (the same in `net6.0`; `net462` has a targets file only): when that property is `true`, a target running after `ResolveReferences` removes every analyzer whose assembly is `Microsoft.Extensions.Logging.Generators` or whose package is `Microsoft.Extensions.Logging.Abstractions`.
- Same file: its comment says that when the runtime's generator is not removed, the build fails with error CS0757.
- Same package, `analyzers/dotnet/cs/Microsoft.Gen.Logging.dll`: the generator that takes over.

## 6. Activity sources, meters and health checks

- `System.Diagnostics.ActivitySourceOptions` (`Name`, `Version`, `Tags`, `TelemetrySchemaUrl`) and `System.Diagnostics.Metrics.MeterOptions` (`Name`, `Version`, `Tags`, `Scope`, `TelemetrySchemaUrl`) are in the 11.0 reference pack (`System.Diagnostics.DiagnosticSource.xml`), so each package's source and meter can carry the schema URL that `12` §4 asks for.
- `IHealthCheck`, `HealthCheckResult` and `HealthCheckRegistration` are in `Microsoft.Extensions.Diagnostics.HealthChecks.Abstractions`; `AddHealthChecks()` with `AddCheck(name, …, tags, timeout)` and `HealthCheckService` are in `Microsoft.Extensions.Diagnostics.HealthChecks` (11.0.0, §2). The tests run `HealthCheckService.CheckHealthAsync` with a tag predicate; mapping `/health/*` is the app's (`12` §6).

## 7. Spans and metrics in the test host without OpenTelemetry

`15` §3.2 asks for "in-memory telemetry exporters exposed as `Logs`, `Spans`, `Metrics`". ADR-0003's row for `YAF.Testing.Integration` allows the test framework, Testcontainers and the ASP.NET Core test host, not the OpenTelemetry SDK. `System.Diagnostics.ActivityListener` and `MeterListener` (BCL) and `MetricCollector<T>` (§2) collect the same data in memory; the plan uses them and adds no OpenTelemetry package (decision log).

## 8. What was not checked, and where it is checked

| What | Checked by |
|---|---|
| Whether YAF's `IAsyncStartupValidator` runs when a `ValidateOnStart` option fails (§4) | The first test of T6 |
| Whether the execution context's values reach a record that the per-request buffer flushes (the enricher of T15 is there for that) | The first test of T37 |
| Which members of `Microsoft.Extensions.Telemetry` 11.0.1 are experimental (§5) | The build of T25, T56, T36 and T37 (an experimental call is a build error; no suppression without the owner) |
| The exact output of `RequestPathParameterRedactionMode.Strict` for a route parameter | The first test of T36 |
