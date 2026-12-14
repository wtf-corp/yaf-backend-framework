# Configuration

A YAF service reads its settings through typed options classes, and nothing else. Every options class is bound from one section of the host's configuration and validated before the host starts. Checks that need I/O run at the same moment. When anything is wrong, the service does not start: it reports every failure together, each with the configuration key to change, and never with the value. The same checks run without starting the service, with `--yaf-check`.

The types live in `YAF.Application`, in the namespace `YAF.Application.Configuration`. The startup dump of the effective options is in `YAF.Infrastructure`. Every key the YAF packages read is listed in the generated [configuration reference](../reference/configuration-reference.md).

Not built yet: feature flags (`IFeatureFlags`, `Features:<name>`), the other providers chosen by configuration as keyed services (`Storage:Provider`, `Encryption:KeyProvider`), the analyzer that makes every `string` member of an options class carry a classification, and the template test that finds a secret in a committed `appsettings*.json`.

The message transport is chosen by configuration: `Messaging:Transport` names the keyed transport the host uses, `InMemory` or `RabbitMq` (see [messaging](messaging.md) and [the RabbitMQ transport](transport-rabbitmq.md)). Beside the connection string `ConnectionStrings:<name>` of a database, `AddYafPostgres` reads `ConnectionStrings:<name>-direct`, which wakes the outbox relays of other instances (see [Waking the other instances](messaging.md#waking-the-other-instances)), and `ConnectionStrings:<name>-maintenance` (see [Persistence](persistence.md)). Connection strings are not options: they have no line in the configuration reference.

## Options classes and `AddYafOptions`

An options class is a plain class with settable properties, one per feature. It is registered with `AddYafOptions<TOptions>(section)` on the service collection, as YAF registers its own:

`services.AddYafOptions<TOptions>("Section")`:

- binds `TOptions` from `Section` with the configuration binder, once at startup;
- adds the class's generated validator;
- validates the class when the host starts, together with every other class registered this way and every startup check;
- records a <xref:YAF.Application.Configuration.YafOptionsSection>, which the startup dump and the generated reference read.

Calling it again for the same class registers nothing twice. Without a registered `IConfiguration` nothing is bound and the class's defaults stand. The binding is not source generated: the binder cannot intercept a call inside the generic `AddYafOptions<T>`, so it binds at run time, once at startup (ADR-0038).

The service then injects `IOptions<TOptions>`, or `IOptionsMonitor<TOptions>` for a reloadable class. `IConfiguration` is read only in a composition root and in `Add*` extensions:

- Analyzer `YAF10001` reports a public or internal constructor that takes `IConfiguration` or a type that implements it, such as `IConfigurationSection`.
- `Environment.GetEnvironmentVariable` is a banned API; its message points to `AddYafOptions<T>`.

### The validator

Every class registered with `AddYafOptions` has a validator generated from its data annotations: a `partial` class in the same assembly, marked `[OptionsValidator]`, that implements `IValidateOptions<TOptions>`. `[ValidateObjectMembers]` and `[ValidateEnumeratedItems]` reach into nested objects and lists. `AddYafOptions` finds the validator itself. When the assembly has none, or more than one for the class, it throws an `InvalidOperationException` that names the class, and the service does not start.

The sample's Catalog service registers its Development grants this way. The options class implements `IValidatableObject`, and its validator is the whole file:

[!code-csharp[](../../samples/conference/src/Services/Catalog/Infrastructure/Authorization/DevelopmentPrivilegesOptionsValidator.cs)]

A rule that compares two members is added on the options builder that `AddYafOptions` returns, with `.Validate(predicate, message)`. Its message names the full key, because only the failures of the generated validator are led by the section. `AddYafApplication` checks the privilege cache this way, for example with the message `Authorization:PrivilegeCache:Lifetime must be a positive time span, such as 00:01:00.`

## Startup checks

What a validator cannot judge without I/O, such as whether a system is reachable or a key is usable, is an <xref:YAF.Application.Configuration.IStartupCheck>. A check has a `Name`, such as `venue-reachable`, and `RunAsync(ct)` returns a <xref:YAF.Application.Configuration.StartupCheckResult>:

- `StartupCheckResult.Ok()` when it passed;
- `StartupCheckResult.Failed(message, configurationKey)` when it failed. The message says what is wrong and what to do; it becomes part of the start's exception, so it must quote no configuration value. The key, if one applies, is logged with the failure.

Register a check with `services.AddSingleton<IStartupCheck, MyCheck>()`.

### When they run

The options of every class registered with `AddYafOptions` are validated, and then every startup check runs, after the container is built and before any hosted service starts, so before the server listens. Every failure is collected; none stops the others:

- A failure of the generated validator is reported as `<section>:<member>: <message>`, such as `Http:ValidationStatusCode: …`.
- A value the binder cannot convert is reported as `<key>: the value does not convert to <type>.` The binder's own message quotes the value, so it is not used.
- A failed check is reported as `<name>: <message>`. A check that throws counts as failed.

When there is at least one failure, the start ends with one `OptionsValidationException` that lists them all. Each failure is also logged at `Error`, as `OptionsInvalid` with the options class and the key, or `StartupCheckFailed` with the check's name and key. No value is logged. There is no degraded start.

### `--yaf-check`

`RunYafChecksAndExitAsync` on a built host runs the same validation without starting it: every options class registered with `AddYafOptions`, every startup check and every option registered with a plain `ValidateOnStart()`. No hosted service starts and nothing listens. It logs each failure as the start would, and returns `0` when everything passed and `1` when anything failed. The app returns that code from `Main`. The Catalog API's host:

[!code-csharp[](../../samples/conference/src/Services/Catalog/Api/Program.cs#host)]

So `dotnet run -- --yaf-check` checks the configuration that ships. The secrets a deployment supplies must be given too, for example as further command-line arguments. Put `--yaf-check` last: the command-line configuration takes the argument after a key without a value as that key's value.

## Reloadable options

Options are fixed for the process. A class whose settings may change while the process runs is registered with `AddYafOptions<TOptions>(section, reloadable: true)`, and its consumers inject `IOptionsMonitor<TOptions>`:

- Each time the configuration reloads, the monitor builds the value again and validates it.
- A reloaded value that fails validation, or that the binder cannot convert, is rejected. The previous value stays, and the rejection is logged at `Error` as `OptionsReloadRejected`, with the key of each failing member, or the section when no member is named. The value is not logged.
- The monitor is created while the host starts, after the startup checks, so no reload is missed. A value that is invalid at start is reported once, by the startup checks.

No option of the YAF packages is reloadable yet. The column "Reloadable" of the [configuration reference](../reference/configuration-reference.md) says which are.

## Unsafe switches

Some settings weaken a control. Such a switch is a boolean named `Allow…` or `Disable…` in the last segment of its key, `false` by default. The package that reads it registers it with `services.AddYafUnsafeOption(key, reason)`, which adds it to the <xref:YAF.Application.Configuration.UnsafeOptionsRegistry> and adds the startup check `unsafe-options`. A key not named this way throws an `ArgumentException`. The switches of the YAF packages are listed, with what each weakens, on the generated [unsafe options](../compliance/unsafe-options.md) page, for example `Persistence:DisableRowLevelSecurity`, which `AddYafDbContext` registers (see [Persistence](persistence.md)).

The check reads each registered key as a boolean; unset is `false`:

| Value | Development | Any other environment |
|---|---|---|
| `false` or unset | passes | passes |
| `true`, key listed in `Security:AcknowledgedUnsafe` | warning, event | warning, event |
| `true`, key not listed | warning, event | fails, naming the key and `Security:AcknowledgedUnsafe` |
| not `true` or `false` | fails | fails |

The warning is the log record `UnsafeOptionActive` with the key. The event is the security event `config.insecure_flag`, with the key as its resource. It needs an `ISecurityEventRecorder`: outside Development a host with a switch on and no recorder does not start, and the failure names `AddYafApplication()`; in Development the warning stands alone. A host without an `IHostEnvironment` counts as outside Development.

Acknowledging a switch is a list of keys in <xref:YAF.Application.Configuration.SecurityOptions>:

```
Security:AcknowledgedUnsafe:0 = Persistence:DisableRowLevelSecurity
```

A listed key that names no registered switch acknowledges nothing.

## The startup dump

`AddYafInfrastructure` registers a hosted service that writes two records once, at `Information`, when the host starts. `AddYafDbContext` and `AddYafPostgres` call `AddYafInfrastructure`, so a service with a database has them. When `Information` is not enabled, nothing is written.

- `ConfigurationFingerprint`: a SHA-256, in lower-case hex, of the versions of the YAF assemblies and of the effective options. In it, every value classified other than public or internal is replaced by one constant. So the fingerprint changes when a public, internal or unclassified value changes, and not when a secret or personal value, or the redaction key, changes. Feature flags are not part of it yet.
- `EffectiveOptions`: a JSON object with the effective value of each section registered with `AddYafOptions`, written by the same redacting formatter as the logs. A member marked <xref:YAF.Core.Classification.SecretDataAttribute> is written as `***`, a personal one is redacted, and an unclassified string is erased; numbers, booleans, dates, enums and typed ids are kept. A section bound by two classes appears once per class, its name followed by the class's.

The validation has run before any hosted service, so the dump shows options that passed.

## Rules

1. Read settings through an options class registered with `AddYafOptions<T>(section)`; inject `IOptions<T>`, or `IOptionsMonitor<T>` when it is reloadable. Read `IConfiguration` only in a composition root or an `Add*` extension (`YAF10001`).
2. Give every options class one `[OptionsValidator]` validator in its assembly. Put each cross-field rule on the builder `AddYafOptions` returns, with a message that names the key.
3. Make a check that needs I/O an `IStartupCheck`, never a validator. Its message names the key and quotes no value.
4. Mark a member that holds a secret `[SecretData]`, give it no default, and keep its value out of committed files: user secrets in Development, environment variables or a vault elsewhere.
5. Name a switch that weakens a control `Allow…` or `Disable…`, default it to `false`, and register it with `AddYafUnsafeOption`.
6. Options are fixed for the process unless documented as reloadable. A reloadable class is registered with `reloadable: true` and read through `IOptionsMonitor<T>`.
7. Return `RunYafChecksAndExitAsync()` from `Main` for `--yaf-check`, before the app is started.
8. A configuration key is a public contract. Renaming or removing one is a breaking change; a new or changed key updates its XML documentation and the generated reference.
9. Select the environment with `DOTNET_ENVIRONMENT` or `ASPNETCORE_ENVIRONMENT` only.

## Configuration

The host's configuration has the precedence of the .NET host: `appsettings.json`, then `appsettings.{Environment}.json`, user secrets in Development, environment variables, and the command line, each overriding the one before. YAF adds no source.

| Key | Default | Meaning |
|---|---|---|
| `Security:AcknowledgedUnsafe` | none | The keys of the unsafe switches that may be on outside Development. Bound only when a package registers a switch. |

The other keys belong to the package that reads them; its article and the generated [configuration reference](../reference/configuration-reference.md) list them with their type, default, whether they are required, secret or reloadable, and their description. The reference is generated from the options classes with `dotnet run --project tools/Compliance -- generate`, and the test `ConfigurationReferenceTests.CommittedFile_MatchesTheOptions` in `tests/Compliance.Tests` fails when the committed file differs.

## Testing it

- Test an options class without a host: `new MyOptionsValidator().Validate(null, options)` returns the failures of the generated validator. Test that the defaults are valid, or invalid until configured on purpose, and test each rule.
- Test the start with a host: `Host.CreateEmptyApplicationBuilder`, values in `AddInMemoryCollection`, then `host.StartAsync` throws one `OptionsValidationException` whose `Failures` name every key that is wrong. Several invalid sections give one exception.
- Test `--yaf-check` by its exit code. The sample's `samples/conference/tests/Catalog/Api.IntegrationTests/Configuration/YafCheckTests.cs` runs the API's entry point with the committed settings and the secrets a deployment supplies, expects `0`, and expects `1` with an invalid `Http:ValidationStatusCode`.
- Test that no value reaches the logs: collect the logs with `GetFakeLogCollector()` and call `LogAssert.ContainsNo(logs, value)` from `YAF.Testing`. Use it for a rejected reload and for the startup dump of a secret.
- Test a reload by changing the configuration and reloading it: the monitor keeps the previous value and `OptionsReloadRejected` is logged once.
- The startup guard suite, <xref:YAF.Testing.Integration.Security.StartupGuards%602>, starts the app in Production with each registered unsafe switch on and expects a failure that names its key; with every switch acknowledged, it expects none that names one. A test class inherits it and names the app and its context.
