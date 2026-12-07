# 0022 — Follow-ups of M5 maintenance: research

What the plan relies on beyond the code of this repository, checked on 2026-12-07 against `main` at 8b66408. The shared framework is 11.0.0 (`global.json`, SDK 11.0.100), so `Microsoft.Extensions.Logging` was read at tag `v11.0.0` of `dotnet/runtime`. `Microsoft.Extensions.Telemetry` and `Microsoft.Extensions.Diagnostics.Testing` are pinned at 11.0.1 (`Directory.Packages.props`) and were read at tag `v11.0.1` of `dotnet/extensions`.

## §1 How `LoggerRuleSelector` picks a rule

`src/libraries/Microsoft.Extensions.Logging/src/LoggerRuleSelector.cs` (v11.0.0). For a provider type and a category, `Select` walks every rule in order and keeps a rule when `IsBetter(rule, current, providerType.FullName, category)` or, if the type has an alias, `IsBetter(rule, current, alias, category)` holds. `IsBetter`:

1. Skips a rule whose `ProviderName` is set and differs from the name it was called with (ordinal, case-sensitive).
2. Skips a rule whose category does not match. A category with two `*` throws `InvalidOperationException`. Otherwise the text before the `*` (the whole name without one) must be a prefix and the text after it a suffix of the category, both ignoring case. **Nothing checks that prefix and suffix do not overlap.** So `Microsoft.AspNetCore.Hosting.Diagnostics*s` matches the category `Microsoft.AspNetCore.Hosting.Diagnostics`: it starts with the whole name and ends with `s`.
3. A rule without a provider never replaces one with a provider; a rule with a provider replaces one without, whatever their categories.
4. Between rules of the same kind, a rule without a category never replaces one with a category, and a rule whose category is shorter never replaces a longer one. A rule of equal length does: **the last one wins a tie**.

The winning rule's `LogLevel` and `Filter` apply; with no rule, `MinLevel`.

What follows for a category `C` of length n:

- An app rule that matches `C` without a `*` is a prefix of `C`: at most n characters.
- An app rule with a `*` has a prefix of `C` before it and a suffix of `C` after it, so at most n + 1 + n characters. The longest is `C*C` itself.
- A rule `C*` (n + 1) is beaten by `C*s` (n + 2). A rule `C*C` (2n + 1) cannot be beaten, only tied, and a tie goes to the rule added last.
- `C*C` matches a category that starts and ends with `C`. Neither `Microsoft.AspNetCore.Hosting.Diagnostics` (40 characters) nor `Microsoft.AspNetCore.Routing.Matching.DfaMatcher` (48) has a proper prefix that is also a suffix, so any other category it matches is at least 2n characters long and holds `C` twice.

`Microsoft.Extensions.Telemetry` 11.0.1, which `AddYafHttpLogging` brings in through `AddPerIncomingRequestBuffer`, replaces the logger factory with `ExtendedLoggerFactory`. Its copy, `src/Libraries/Microsoft.Extensions.Telemetry/Logging/Import/LoggerRuleSelector.cs` (v11.0.1), has the same `Select` and `IsBetter`, line for line in the parts above.

## §2 Provider names and the filter function

- `src/libraries/Common/src/Extensions/ProviderAliasUtilities/ProviderAliasUtilities.cs` (v11.0.0): the alias is the first constructor argument of an attribute whose type's full name is `Microsoft.Extensions.Logging.ProviderAliasAttribute`, read with `CustomAttributeData.GetCustomAttributes(providerType)`, so on the type itself.
- `FakeLoggerProvider` (`Microsoft.Extensions.Diagnostics.Testing` 11.0.1) carries `[ProviderAlias("Fake")]`.
- `src/libraries/Microsoft.Extensions.Logging/src/LoggerInformation.cs` (v11.0.0): `MessageLogger.IsEnabled` returns false below `MinLevel` and otherwise calls `Filter(ProviderTypeFullName, Category, level)`.

So one provider is matched by rules written with either of two names, and a rule written with one name may beat a rule written with the other. `HostingLogFilters` sees only the names written in the rules, not which provider each names (#1125 item 2).

## §3 When the providers exist

- `src/libraries/Microsoft.Extensions.Logging/src/LoggerFactory.cs` (v11.0.0): the constructor `LoggerFactory(IEnumerable<ILoggerProvider> providers, IOptionsMonitor<LoggerFilterOptions> filterOption, IOptions<LoggerFactoryOptions>? options = null, IExternalScopeProvider? scopeProvider = null)` takes the providers first, registers each, then calls `filterOption.OnChange(RefreshFilters)` and `RefreshFilters(filterOption.CurrentValue)`. `AddProvider` adds a provider after construction and applies the same rules to it.
- `ExtendedLoggerFactory` (v11.0.1) also takes `IEnumerable<ILoggerProvider> providers` before `IOptionsMonitor<LoggerFilterOptions> filterOptions`.

The container resolves a constructor's parameters in order, so the registered providers are built before the filter options are first read by either factory. A post-configure step of `LoggerFilterOptions` that takes `IEnumerable<ILoggerProvider>` therefore gets the providers that already exist. It would form a cycle only with a provider that itself takes `IOptionsMonitor<LoggerFilterOptions>` or `ILoggerFactory`; this was not checked provider by provider, so T2 confirms it by running every host of the solution (V2: the tests of `Http.Tests`, the sample's integration tests, the template tests). A cycle fails when the first logger is created, at startup. A provider added later through `ILoggerFactory.AddProvider` is not in the container and is seen only by the names in the rules, as today.

## Sources

- https://github.com/dotnet/runtime/blob/v11.0.0/src/libraries/Microsoft.Extensions.Logging/src/LoggerRuleSelector.cs
- https://github.com/dotnet/runtime/blob/v11.0.0/src/libraries/Microsoft.Extensions.Logging/src/LoggerFactory.cs
- https://github.com/dotnet/runtime/blob/v11.0.0/src/libraries/Microsoft.Extensions.Logging/src/LoggerInformation.cs
- https://github.com/dotnet/runtime/blob/v11.0.0/src/libraries/Common/src/Extensions/ProviderAliasUtilities/ProviderAliasUtilities.cs
- https://github.com/dotnet/extensions/blob/v11.0.1/src/Libraries/Microsoft.Extensions.Telemetry/Logging/Import/LoggerRuleSelector.cs
- https://github.com/dotnet/extensions/blob/v11.0.1/src/Libraries/Microsoft.Extensions.Telemetry/Logging/ExtendedLoggerFactory.cs
- https://github.com/dotnet/extensions/blob/v11.0.1/src/Libraries/Microsoft.Extensions.Diagnostics.Testing/Logging/FakeLoggerProvider.cs

The tickets that rely on these (T1, T2) confirm the behaviour with their first tests on the pinned versions.
