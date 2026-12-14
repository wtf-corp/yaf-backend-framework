# ADR-0045 — Test brokers from Testcontainers, Aspire for the sample's AppHost

> **Status** Proposed
> **Date** 2026-12
> **Deciders** maintainers

## Context

Plan 0028 brings the first real broker, RabbitMQ (ADR-0043, ADR-0044). Its tests need a running broker: the adapter's tests, the transport conformance run (`spec/06-messaging.md` §8 item 5) and the sample's in-process tests across both services. The sample also needs its AppHost (ADR-0019 decisions 1–3, `spec/14-dev-host-and-templates.md` §1) and the end-to-end tests over it (ADR-0019 decision 7, `spec/15-testing.md` §2).

The plan first took every test broker from one Aspire fixture in a third test package, `YAF.Testing.Aspire`. On 2026-12-12 the owner amended it (plan 0028, decision log, "Owner's amendment"; Q2–Q4): "testability of rabbit mq under aspire is more like being able to spin up the test solution in aspire with rabbit mq as a transport in order to test the entire example manually and with some e2e tests; testing rabbitmq with test containers may be more reasonable with standard unit tests". This ADR records that split and the packages it needs. Hard rule 4 of `AGENTS.md` and ADR-0003 ask for an ADR for each new dependency.

Facts of Aspire 17.0.1 that shape the placement (`specs/0028-messaging-rabbitmq/research.md` §3, checked in the published packages):

- A project that references `Aspire.Hosting.AppHost` directly becomes an AppHost: the package's `build/` props set `IsAspireHost`, `IsPackable=false`, `IsPublishable=false` and `AspireUseCliBundle=true`. The package has no `buildTransitive/`, so this does not flow through a dependency or a project reference.
- `Aspire.Hosting.Testing` depends on `Aspire.Hosting.AppHost` with `exclude="Build,Analyzers"`. A test project that references it, and the AppHost project, stays a library and starts the AppHost through `CreateAsync(typeof(<entry point>))`.
- A C# AppHost needs the Aspire CLI bundle at build (`ASPIRE013` otherwise). With no `AspireCliInvocationMode` set, the targets use an `aspire` command on `PATH`, and otherwise run `dnx aspire.cli@<the AppHost package's version>` from the .NET SDK (`Aspire.Hosting.AppHost.targets` 17.0.1, `_AspireCliDnxPackageReference`).

## Drivers

1. Tests of framework code run on a real broker with no account and no AppHost (ADR-0018, "Brokers in tests"; `spec/15-testing.md` §3).
2. The sample can be run and tested whole under Aspire, as an app built on YAF would be (ADR-0019 decisions 1 and 7).
3. No package under `src/` becomes an AppHost, and no production assembly of the framework or of an app restores Aspire.
4. Permissive licences only, for every package restored (ADR-0003, licence policy).
5. Few new packages, each in the fewest projects.

## Options considered

| Option | For | Against |
|---|---|---|
| **A — Testcontainers for every test that needs a broker; Aspire only for the sample's AppHost and its end-to-end tests** (chosen) | The owner's amendment. `Testcontainers.RabbitMq` sits beside `Testcontainers.PostgreSql` in `YAF.Testing.Integration` and adds no transitive package. Test projects stay libraries. Aspire is used where ADR-0019 puts it | Two ways to start a broker: a fixture for tests, an AppHost resource for the sample. The broker image tag is fixed in both (`4.4`, plan 0028, decision log) |
| B — one Aspire fixture for every test that needs a broker, in a new `YAF.Testing.Aspire` | One way to start a broker; the same resource in tests and in the sample | `DistributedApplicationTestingBuilder.Create()` without an entry point needs the calling project to be an AppHost (research §3), so every such test project would reference `Aspire.Hosting.AppHost` and the CLI bundle. About 90 Aspire packages in every broker test. A third test package against ADR-0018's two. Rejected by the owner's amendment |
| C — Testcontainers everywhere, no Aspire in this plan | Fewest packages | Leaves ADR-0019 decisions 1 and 7 and the exit criterion of M7 as the owner amended it ("the sample run under Aspire with RabbitMQ, with its end-to-end tests") unmet |

## Decision

1. **Every test that needs a broker takes it from Testcontainers.** `Testcontainers.RabbitMq` 4.17.0 (MIT) is a dependency of `YAF.Testing.Integration`, for `YafRabbitMqFixture` (plan 0028, T12). It is within ADR-0003's row for that package ("Testcontainers"), so the allow-list is unchanged. The adapter's tests, `Conformance.RabbitMq.Tests` and the sample's in-process tests use it; none starts an AppHost.
2. **The Aspire packages, at 17.0.1, may be referenced only where this table says:**

   | Package (licence, nuspec) | May be referenced by | Ticket |
   |---|---|---|
   | `Aspire.Hosting` (MIT), `Aspire.Hosting.RabbitMQ` (MIT) | `YAF.Aspire.Hosting` (`src/Aspire.Hosting`) | T11 |
   | `Aspire.Hosting.AppHost` (MIT), `Aspire.Hosting.PostgreSQL` (MIT), `Aspire.Hosting.Dotnet` (MIT) | The sample's AppHost (`samples/conference/src/AppHost`) and, later, the AppHost a template generates (`spec/14-dev-host-and-templates.md` §3) only | T27 |
   | `Aspire.Hosting.Testing` (MIT) | The sample's end-to-end tests (`samples/conference/tests/EndToEnd`) only | T28 |

   No package under `src/` and no project under `tests/` references `Aspire.Hosting.AppHost`. `YAF.Aspire.Hosting` is a development-time package for an app's AppHost, not a core package; ADR-0003's allow-list is unchanged.

   *Amendment, 2026-12-13:* `Aspire.Hosting.Dotnet` joins the sample's AppHost row. In `Aspire.Hosting` 17.0.1 every `AddProject` overload is `[Obsolete]` ("Use AddDotnetProject(name, path) from the Aspire.Hosting.Dotnet package instead"), which is error CS0618 under warnings-as-errors, and the 17.0.1 `aspire-apphost` template references `Aspire.Hosting.Dotnet` next to `Aspire.Hosting.AppHost`. The owner chose to add the package rather than suppress the warning or start the projects as executables (plan 0028, decision log, 2026-12-13; #1601). Checked on nuget.org on 2026-12-13: its nuspec licence is MIT, and its dependencies at 17.0.1 are `Aspire.Hosting` 17.0.1 and the same 30 packages, at the same versions, that `Aspire.Hosting` 17.0.1 itself depends on, so it adds no transitive package to decision 5.
3. **The Aspire CLI bundle comes at build through `dnx`.** The sample's AppHost needs no global install: without an `aspire` command on `PATH`, the .NET SDK's `dnx` fetches the tool `Aspire.Cli` 17.0.1 (MIT) and its platform package `Aspire.Cli.<rid>` (MIT; checked for `win-x64`, `linux-x64`, `osx-arm64`). It is no package reference. An `aspire` on `PATH` is used instead, whatever its version.
4. **Pins.** Each version is pinned once in `Directory.Packages.props`, by the ticket that first references it, as plan 0028's `factory:delta` declares. The Aspire packages move together in one pull request (ADR-0019 decision 8). Transitive packages are not pinned unless a security fix needs it (ADR-0032).
5. **Transitive packages and their licences.** Each was resolved on 2026-12-12 with `dotnet list package --include-transitive` in throwaway `net11.0` projects outside the repository, one per placement, using this repository's `Directory.Packages.props` with the pins above added, and SDK 11.0.100. Each licence is the one in the package's nuspec. Every one is permissive. Placement: **T** `YAF.Testing.Integration` (`Testcontainers.RabbitMq`), **H** `YAF.Aspire.Hosting`, **A** the sample's AppHost, **E** the sample's end-to-end tests. The packages of decision 2 also appear transitively (`Aspire.Hosting` in A and E, `Aspire.Hosting.AppHost` in E); their licences are in that table.

   | Package | Version (placement) | Licence |
   |---|---|---|
   | `AspNetCore.HealthChecks.NpgSql` | 9.0.0 (A) | Apache-2.0 |
   | `AspNetCore.HealthChecks.Rabbitmq` | 9.0.0 (H) | Apache-2.0 |
   | `AspNetCore.HealthChecks.Uris` | 9.0.0 (H, A, E) | Apache-2.0 |
   | `BouncyCastle.Cryptography` | 2.7.0 (T) | MIT |
   | `Docker.DotNet.Enhanced` | 4.3.3 (T) | MIT |
   | `Docker.DotNet.Enhanced.Handler.Abstractions` | 4.3.3 (T) | MIT |
   | `Docker.DotNet.Enhanced.LegacyHttp` | 4.3.3 (T) | MIT |
   | `Docker.DotNet.Enhanced.NativeHttp` | 4.3.3 (T) | MIT |
   | `Docker.DotNet.Enhanced.NPipe` | 4.3.3 (T) | MIT |
   | `Docker.DotNet.Enhanced.Unix` | 4.3.3 (T) | MIT |
   | `Docker.DotNet.Enhanced.X509` | 4.3.3 (T) | MIT |
   | `Fractions` | 7.3.0 (H, A, E) | BSD-2-Clause (licence file in the package; the nuspec names the file) |
   | `Google.Protobuf` | 3.36.1 (H, A, E) | BSD-3-Clause |
   | `Grpc.AspNetCore` | 2.83.0 (H, A, E) | Apache-2.0 |
   | `Grpc.AspNetCore.Server` | 2.83.0 (H, A, E) | Apache-2.0 |
   | `Grpc.AspNetCore.Server.ClientFactory` | 2.83.0 (H, A, E) | Apache-2.0 |
   | `Grpc.Core.Api` | 2.83.0 (H, A, E) | Apache-2.0 |
   | `Grpc.Net.Client` | 2.83.0 (H, A, E) | Apache-2.0 |
   | `Grpc.Net.ClientFactory` | 2.83.0 (H, A, E) | Apache-2.0 |
   | `Grpc.Net.Common` | 2.83.0 (H, A, E) | Apache-2.0 |
   | `Grpc.Tools` | 2.83.0 (H, A, E) | Apache-2.0 |
   | `Hex1b` | 0.173.0 (H, A, E) | MIT |
   | `KubernetesClient` | 19.0.2 (H, A, E) | Apache-2.0 |
   | `MessagePack` | 2.5.307 (H, A, E) | MIT |
   | `MessagePack.Annotations` | 2.5.307 (H, A, E) | MIT |
   | `Microsoft.Extensions.AI.Abstractions` | 10.5.2 (H, A, E) | MIT |
   | `Microsoft.Extensions.AmbientMetadata.Application` | 11.0.1 (E) | MIT |
   | `Microsoft.Extensions.Compliance.Abstractions` | 11.0.1 (E) | MIT |
   | `Microsoft.Extensions.Configuration` | 11.0.0 (H, A, E) | MIT |
   | `Microsoft.Extensions.Configuration.Binder` | 11.0.0 (H, A, E) | MIT |
   | `Microsoft.Extensions.Configuration.CommandLine` | 10.0.15 (H); 11.0.0 (A, E) | MIT |
   | `Microsoft.Extensions.Configuration.EnvironmentVariables` | 10.0.15 (H); 11.0.0 (A, E) | MIT |
   | `Microsoft.Extensions.Configuration.FileExtensions` | 10.0.15 (H); 11.0.0 (A, E) | MIT |
   | `Microsoft.Extensions.Configuration.Json` | 10.0.15 (H); 11.0.0 (A, E) | MIT |
   | `Microsoft.Extensions.Configuration.UserSecrets` | 10.0.15 (H); 11.0.0 (A, E) | MIT |
   | `Microsoft.Extensions.DependencyInjection` | 10.0.15 (H); 11.0.0 (A, E) | MIT |
   | `Microsoft.Extensions.DependencyInjection.AutoActivation` | 11.0.1 (E) | MIT |
   | `Microsoft.Extensions.Diagnostics` | 10.0.15 (H); 11.0.0 (A, E) | MIT |
   | `Microsoft.Extensions.Diagnostics.ExceptionSummarization` | 10.10.0 (E) | MIT |
   | `Microsoft.Extensions.Diagnostics.HealthChecks` | 11.0.0 (H, A, E) | MIT |
   | `Microsoft.Extensions.Diagnostics.HealthChecks.Abstractions` | 11.0.0 (H, A, E) | MIT |
   | `Microsoft.Extensions.FileProviders.Physical` | 10.0.15 (H); 11.0.0 (A, E) | MIT |
   | `Microsoft.Extensions.FileSystemGlobbing` | 10.0.15 (H); 11.0.0 (A, E) | MIT |
   | `Microsoft.Extensions.Hosting` | 10.0.15 (H); 11.0.0 (A, E) | MIT |
   | `Microsoft.Extensions.Http` | 10.0.15 (H); 11.0.0 (A, E) | MIT |
   | `Microsoft.Extensions.Http.Diagnostics` | 10.10.0 (E) | MIT |
   | `Microsoft.Extensions.Http.Resilience` | 10.10.0 (E) | MIT |
   | `Microsoft.Extensions.Logging` | 10.0.15 (H); 11.0.0 (A, E) | MIT |
   | `Microsoft.Extensions.Logging.Configuration` | 10.0.15 (H); 11.0.0 (A, E) | MIT |
   | `Microsoft.Extensions.Logging.Console` | 10.0.15 (H); 11.0.0 (A, E) | MIT |
   | `Microsoft.Extensions.Logging.Debug` | 10.0.15 (H); 11.0.0 (A, E) | MIT |
   | `Microsoft.Extensions.Logging.EventLog` | 10.0.15 (H); 11.0.0 (A, E) | MIT |
   | `Microsoft.Extensions.Logging.EventSource` | 10.0.15 (H); 11.0.0 (A, E) | MIT |
   | `Microsoft.Extensions.ObjectPool` | 11.0.0 (E) | MIT |
   | `Microsoft.Extensions.Options.ConfigurationExtensions` | 11.0.0 (H, A, E) | MIT |
   | `Microsoft.Extensions.Resilience` | 10.10.0 (E) | MIT |
   | `Microsoft.Extensions.Telemetry` | 11.0.1 (E) | MIT |
   | `Microsoft.Extensions.Telemetry.Abstractions` | 11.0.1 (E) | MIT |
   | `Microsoft.NET.StringTools` | 18.4.0 (H, A, E) | MIT |
   | `Microsoft.VisualStudio.Threading.Only` | 17.14.15 (H, A, E) | MIT |
   | `Microsoft.VisualStudio.Validation` | 17.13.22 (H, A, E) | MIT |
   | `Microsoft.Win32.SystemEvents` | 6.0.0 (H, A, E) | MIT |
   | `ModelContextProtocol` | 1.4.1 (H, A, E) | Apache-2.0 |
   | `ModelContextProtocol.Core` | 1.4.1 (H, A, E) | Apache-2.0 |
   | `Nerdbank.MessagePack` | 1.2.4 (H, A, E) | MIT |
   | `Nerdbank.Streams` | 2.13.16 (H, A, E) | MIT |
   | `Newtonsoft.Json` | 13.0.4 (H, A, E) | MIT |
   | `Npgsql` | 8.0.3 (A) | PostgreSQL |
   | `OpenTelemetry` | 1.18.0 (H, A, E) | Apache-2.0 |
   | `OpenTelemetry.Api` | 1.18.0 (H, A, E) | Apache-2.0 |
   | `OpenTelemetry.Api.ProviderBuilderExtensions` | 1.18.0 (H, A, E) | Apache-2.0 |
   | `OpenTelemetry.Exporter.OpenTelemetryProtocol` | 1.18.0 (H, A, E) | Apache-2.0 |
   | `OpenTelemetry.Extensions.Hosting` | 1.18.0 (H, A, E) | Apache-2.0 |
   | `Polly.Core` | 8.7.0 (H, A, E) | BSD-3-Clause |
   | `Polly.Extensions` | 8.7.0 (E) | BSD-3-Clause |
   | `Polly.RateLimiting` | 8.4.2 (E) | BSD-3-Clause |
   | `PolyType` | 1.3.1 (H, A, E) | MIT |
   | `QRCoder` | 1.8.0 (H, A, E) | MIT |
   | `RabbitMQ.Client` | 7.3.0 (H) | Apache-2.0 OR MPL-2.0 (ADR-0044) |
   | `Semver` | 3.0.0 (H, A, E) | MIT |
   | `SharpZipLib` | 1.4.2 (T) | MIT |
   | `SSH.NET` | 2026.0.0 (T) | MIT |
   | `StreamJsonRpc` | 2.25.29 (H, A, E) | MIT |
   | `System.Diagnostics.EventLog` | 10.0.15 (H); 11.0.0 (A, E) | MIT |
   | `System.Drawing.Common` | 6.0.0 (H, A, E) | MIT |
   | `System.IO.Hashing` | 10.0.15 (H); 11.0.0 (A, E) | MIT |
   | `System.Threading.RateLimiting` | 8.0.0 (H, E) | MIT |
   | `Testcontainers` | 4.17.0 (T) | MIT |
   | `YamlDotNet` | 18.1.0 (H, A, E) | MIT |

   The T set is exactly what `Testcontainers.PostgreSql` 4.17.0 already brings to `YAF.Testing.Integration` (compared in the same way): `Testcontainers.RabbitMq` adds no transitive package. A restore of each placement with NuGet audit on reported no advisory.
6. This ADR supersedes nothing. ADR-0018's two test packages and ADR-0019's decisions stand; this ADR says where the packages they imply may be referenced.

## Consequences

**Positive**

- Broker tests start one container and stay fast libraries; they need Docker but no Aspire, no CLI bundle and no account.
- The sample runs under Aspire as ADR-0019 describes, by hand and in its end-to-end tests, with the same AppHost.
- Aspire's roughly ninety transitive packages reach only `YAF.Aspire.Hosting`, the sample's AppHost and its end-to-end tests. No core package and no app's production assembly restores them.

**Negative / costs**

- Two ways to get a broker: `YafRabbitMqFixture` in tests, `AddYafRabbitMq` in the AppHost. They must start the same broker version (both fix `4.4`).
- The first build of the sample's AppHost on a machine downloads `Aspire.Cli` through `dnx`; CI pays that time (T27 records it). A developer's own `aspire` on `PATH` is used instead and may differ in version.
- An app's AppHost that references `YAF.Aspire.Hosting` restores the H set, with gRPC, the Kubernetes client, MCP and MessagePack among it. It is development-time only, but it is there.
- The list in decision 5 is a snapshot. A real project may resolve other versions: the sample's AppHost references project resources, and transitive pinning follows `Directory.Packages.props` as it is then (for example `Npgsql` 8.0.3 in A comes from `AspNetCore.HealthChecks.NpgSql`). Every Aspire upgrade repeats the check.
- The CI licence check that ADR-0003's "Enforcement" names does not exist yet; no workflow runs one. Until it exists, licences are checked by hand, here and in the ticket that pins a package.

## Enforcement

| Mechanism | What it checks |
|---|---|
| `tests/Architecture.Tests`, `DependencyTests.TestingIntegration_ReferencesOnlyAllowList` | `YAF.Testing.Integration` references only its row, which admits `Testcontainers` and `Testcontainers.*` (research §7) |
| `DependencyTests.AspireHosting_IsReferencedOnlyByItsPackages` (T11) | Among the packages under `src/`, only `YAF.Aspire.Hosting` references Aspire |
| `Directory.Packages.props` and plan 0028's `factory:delta` `dependencies` | Each pin is a declared one; another package or version is an undeclared delta (ADR-0034) |
| The pack of `YAF.Aspire.Hosting` (plan 0028, V6) | It stays packable, so it is no AppHost |
| NuGet audit and `dependency-review` (ADR-0020, ADR-0032) | Known vulnerabilities of these packages and their transitive packages |
| CI licence check (ADR-0003, "Enforcement") | Not built yet. Until it exists, the ticket that pins or upgrades one of these packages re-runs `dotnet list package --include-transitive` on its project and compares with decision 5, by hand |
| Review | That no project outside decision 2's table references an Aspire package. No test checks the projects under `samples/` and `tests/` for it |

## Guidance for agents

- Need a broker in a test? Use `YafRabbitMqFixture` from `YAF.Testing.Integration`. Do not start an AppHost or reference an Aspire package from a test project, except the sample's end-to-end tests.
- Reference `Aspire.Hosting.AppHost` only from the sample's AppHost (and, later, the AppHost a template generates). Never from a package under `src/` or a project under `tests/`: it makes the project an AppHost that cannot be packed.
- Do not install the Aspire CLI globally in CI or add it as a package; `dnx` fetches the version that matches the AppHost package.
- Upgrade the Aspire packages together, run the end-to-end tests, and re-check the transitive packages and their licences against decision 5. A package whose licence is not permissive, or cannot be established from its nuspec, is a stop: the owner decides.
- Do not add a third test package for Aspire; ADR-0018's two stand.

## Related

- ADR-0003 — dependency policy, licence policy; ADR-0006 — packaging
- ADR-0018 — testing strategy, two test packages; ADR-0019 — development host, decisions 7 and 8
- ADR-0020 — supply chain; ADR-0032 — restore without lock files; ADR-0034 — declared guard changes
- ADR-0043 — RabbitMQ as the first release's broker; ADR-0044 — `RabbitMQ.Client` in the adapter
- `spec/14-dev-host-and-templates.md` §1; `spec/15-testing.md` §2, §3, §6
- `specs/0028-messaging-rabbitmq/plan.md` (decision log, the owner's amendment; Q2–Q4; T3, T11, T12, T27, T28), `specs/0028-messaging-rabbitmq/research.md` §1, §3, §7
