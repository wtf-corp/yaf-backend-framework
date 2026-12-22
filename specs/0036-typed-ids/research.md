# 0036 — Typed ids in jobs, and none in contracts: research

## 1. The advisory on `YamlDotNet` (T13)

Question (#2110; the owner's decision of 2026-12-22 on epic #2081): which package brings in `YamlDotNet` 18.1.0, which version fixes GHSA-r5w3-c3gf-w53h, and what is the smallest change that clears NU1903? Checked by the orchestrator on 2026-12-22, on `main` at 8d8df89c.

**The advisory.** Source: <https://github.com/advisories/GHSA-r5w3-c3gf-w53h>. "YamlDotNet: recursive node hashing can cause stack exhaustion", high, published 2026-12-02. Vulnerable: every version below 18.1.2. First patched: 18.1.2.

**Where it comes from.** `dotnet nuget why tests/Architecture.Tests YamlDotNet` shows `YAF.Aspire.Hosting` → `Aspire.Hosting` 17.0.1 → `YamlDotNet` 18.1.0 (`Aspire.Hosting` asks for >= 18.1.0), and `KubernetesClient` 19.0.2, which `Aspire.Hosting` brings, asks for >= 16.3.0. `Aspire.Hosting.RabbitMQ` 17.0.1 adds the same paths. The Release build of `YAF.slnx` has 10 NU1903 warnings for it. ADR-0045 decision 5 lists `YamlDotNet` 18.1.0 among the packages the Aspire packages bring.

**No parent fixes it.** The latest `Aspire.Hosting` on nuget.org is 17.0.2, and its nuspec still asks for `YamlDotNet` 18.1.0. `KubernetesClient`'s lower bound, 16.3.0, is already below what `Aspire.Hosting` asks for.

**The pin.** `YamlDotNet` 18.1.2 is licensed MIT (nuspec). `Directory.Packages.props` sets `ManagePackageVersionsCentrally` and `CentralPackageTransitivePinningEnabled`, so a `PackageVersion` for a transitive package sets its version and is promoted to an explicit dependency in the packed nuspec (ADR-0032 decision 3; ADR-0045 decision 4, "Transitive packages are not pinned unless a security fix needs it"; plan 0030's research §4, which cites <https://learn.microsoft.com/en-us/nuget/consume-packages/central-package-management>, "Transitive Pinning"). The `Microsoft.Bcl.Cryptography` pin of plan 0030's T15 is the precedent.

**Not a new dependency.** The package is already restored and listed in ADR-0045; the pin changes its version from 18.1.0 to 18.1.2. ADR-0003's rule that a new dependency needs an ADR does not apply.

**The change, as built in #2111.** One `PackageVersion` entry with its comment. After it the Release build has 0 warnings, `Architecture.Tests` passes 58 tests and `Aspire.Hosting.Tests` 4, and every path of `dotnet nuget why tests/Architecture.Tests YamlDotNet` resolves to 18.1.2.

**A check that fails on the advisory.** `Directory.Build.props` keeps NU1901 to NU1904 in `WarningsNotAsErrors` unless `AuditPipeline` is `true`, so a build or test run exits 0 with the advisory present. `dotnet restore YAF.slnx --force -p:AuditPipeline=true` turns them into errors: run on 2026-12-22, it exits 1 on `main` at 8d8df89c (NU1903, `YamlDotNet` 18.1.0) and 0 with the `Directory.Packages.props` of #2111. It is the plan's exit check `A1`.
