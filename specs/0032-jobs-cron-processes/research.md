# 0032 — Jobs, cron and process managers (M8, first part): research

What the plan relies on and where it was checked. Dates are the day of the check.

## 1. Cronos 0.13.0 (nuget.org and the repository's README, 2026-12-15)

- **Version.** `https://api.nuget.org/v3-flatcontainer/cronos/index.json` lists 0.13.0 as the newest version. It is not pinned in `Directory.Packages.props` yet.
- **Licence and dependencies.** The package's nuspec (`…/cronos/0.13.0/cronos.nuspec`): licence expression `MIT`; dependency groups for .NET Framework 4.0 and 4.5, .NET Standard 1.0 and 2.0 and `net6.0`; the `net6.0` group, which `net11.0` resolves, is empty. Owner HangfireIO, project `https://github.com/HangfireIO/Cronos`. This is what ADR-0003 and ADR-0013 say of it.
- **API** (README of the `main` branch, which the 0.13.0 package ships as its readme):
  - `CronExpression.Parse("* * * * *")` parses five fields; `CronExpression.Parse("*/30 * * * * *", CronFormat.IncludeSeconds)` parses six, with seconds first. The format is an argument: the library does not tell the two apart by itself, so `CronSchedule` counts the fields (T17).
  - `GetNextOccurrence(DateTimeOffset from, TimeZoneInfo zone)` returns `DateTimeOffset?`: the next occurrence **after** `from`, with the zone's offset at that instant, or `null` when there is none. An overload takes `DateTime` of kind UTC. `GetOccurrences(from, to, zone, …)` enumerates a range, `from` included and `to` excluded by default.
  - 0.13.0 added `GetPreviousOccurrence` and `GetOccurrencesDescending`; 0.12.0 added the jitter character `H`, which takes a seed argument of `Parse`. Macros (`@hourly`, …) are accepted by `Parse`.
- **Characters.** `*`, `,`, `-`, `/` in every field; `L`, `W`, `?` in day of month; `L`, `#`, `?` in day of week; day of week 0–6 with 7 also Sunday, or `SUN`–`SAT`. `07` §3 names these and not `H` or the macros, so `CronSchedule` refuses an expression with `H` or a leading `@` (decision log).
- **Daylight saving** (README, "Daylight Saving Time"). Spring forward: an occurrence in the missing hour is moved to the next valid time, not skipped (`30 02 * * *` runs at 03:00 on that day). Fall back: an interval expression (a `*`, a range or a step in the second, minute or hour field) occurs in both passes of the repeated hour; any other expression occurs once, in the first pass. T17's table of expected instants is written from these rules, for `Europe/Warsaw` on 2027-03-28 and 2027-10-31.

## 2. Npgsql EF Core provider (npgsql.org/efcore/modeling/indexes.html, 2026-12-15; pinned 11.0.0)

- "Treating nulls as non-distinct": `HasIndex(…).IsUnique().AreNullsDistinct(false)` makes PostgreSQL treat nulls as equal in a unique index (`NULLS NOT DISTINCT`, PostgreSQL 15 and later; the test image is `postgres:19`, `src/Testing.Integration/YafPostgreSqlFixture.cs`). The method is the provider's, so the deduplication index of jobs without a tenant is completed where the provider is known (T38, T39).

## 3. PostgreSQL

- `FOR UPDATE SKIP LOCKED` in the sub-select of one `UPDATE … RETURNING`: as plan 0027's research §3 records it for the outbox; `SkipLockedOutboxClaims` on `main` is the working form T42 follows.
- `LISTEN`/`NOTIFY` on a connection of its own, and what Npgsql 11.0.0 offers for waiting on a notification: plan 0028's research §5; `OutboxListener` and `OutboxNotifier` on `main` are the working form that T45 generalises and T46 uses.
- Session advisory locks (PostgreSQL documentation, "Advisory Lock Functions"): `pg_try_advisory_lock(key bigint)` returns at once with `true` or `false`; the lock belongs to the session and is released by `pg_advisory_unlock` or when the session ends, also when the connection breaks. A transaction-mode pooler gives a statement no session of its own, which is why the lock is taken on the direct connection only (ADR-0047, T2). `hashtextextended(text, 0)` gives a `bigint` from a name.
- `SELECT … FOR UPDATE` locks the selected row until the transaction ends; a second transaction that selects the same row `FOR UPDATE` waits. EF Core has no operator for it, so the read is raw SQL in the PostgreSQL package (T51).

## 4. This repository at bac9ab9

- `src/Application/Pipeline/EntryPointPipeline.cs` and `UnitOfWork/UnitOfWorkScope.cs`: the reduced pipeline of entry points exists, internal, with the limit taken from the handler type's `[Timeout]` or `Pipeline:DefaultTimeout`. A job's `JobOptions.Timeout` needs a limit passed in (T22).
- `src/Infrastructure/Messaging/Outbox/OutboxRelay.cs`, `IOutboxStore.cs`, `src/Persistence.EfCore/Messaging/EfOutboxStore.cs`, `src/Persistence.EfCore.PostgreSql/Messaging/SkipLockedOutboxClaims.cs`, `OutboxListener.cs`, `OutboxNotifier.cs`: the pattern of a claiming loop with one standing scope and elevation, a public store port, the store over the unit-of-work context, the provider's claim, and the wake-up on the direct connection.
- `src/Persistence.EfCore.PostgreSql/Tenancy/RowLevelSecurityMigrationExtensions.cs`: the policy `yaf_tenant` compares `tenant_id` with the tenants of the scope, or lets every row through inside an elevation. A row whose `tenant_id` is null matches no tenant, so it is read and written only inside an elevation, with no change to the policy.
- `src/Application/Registration/IHandlerRegistry.cs`, `IntegrationEventHandlerRegistration.cs`, `src/Analyzers/Handlers/HandlerRegistryGenerator.cs`: handlers are listed by the generator with typed invokers; nothing is found by reflection.
- `src/Application/Context/ExecutionContextSeed.cs`: a seed takes no empty tenant id; "no tenant" is `null`.
- `tests/Architecture.Tests/DependencyTests.cs` line 313–315 already admits Cronos for `YAF.Infrastructure` (ADR-0003's row).
- `src/Persistence.EfCore/Audit/AuditSealerService.cs`: the sealer runs on every instance, each batch under an advisory transaction lock; `IReEncryption` and `IAuditChainVerifier` are services with one entry each (plan 0023, Q2).
- Both samples' `errors.approved.txt` list the `core.*` codes, so a ticket that adds one changes both files.
- `Directory.Packages.props` has no pin for Cronos; `.editorconfig` holds per-file sections for marker interfaces (`ICapabilityCatalog.cs`, CA1040).

## 5. The registry mirror of CI (2026-12-16)

For T70. The pages were read on 2026-12-16.

- **Docker, `registry-mirrors`** (`https://docs.docker.com/docker-hub/image-library/mirror/`). The key goes into `/etc/docker/daemon.json`. "Only the central Hub can be mirrored": images of other registries are not affected. The page does not say what the daemon does when a mirror lacks an image; Google's page does (next item).
- **Docker, `docker info`** (`https://docs.docker.com/reference/cli/docker/system/info/`). The output lists the daemon's configured mirrors under "Registry Mirrors". It shows the configuration, not which registry served an image.
- **Google, mirror.gcr.io** (`https://docs.cloud.google.com/artifact-registry/docs/pull-cached-dockerhub-images`, last updated 2026-12-10).
  - What it caches: "frequently-accessed public Docker Hub images". Images no longer requested are removed periodically, and there is "no guarantee that a particular image will remain cached for an extended period of time".
  - Fallback: the daemon checks the cache first; if the image is not found, it "fetches the image from the canonical repository on Docker Hub". "Pulling cached images does not count against Docker Hub rate limits."
  - Freshness: cached images are "kept in sync with Docker Hub". No interval is given, so that a tag may for a time give an older image is our inference, not Google's statement. An image deleted from Docker Hub may stay in the cache "for up to several days".
  - Google "doesn't validate, scan, or repair vulnerabilities" in the cached images.
- **Ryuk in Testcontainers for .NET 4.17.0**, the version the two `Testcontainers.*` pins of `Directory.Packages.props` bring. Tag `4.17.0` (commit 5edbe99a), `https://github.com/testcontainers/testcontainers-dotnet/blob/4.17.0/src/Testcontainers/Containers/ResourceReaper.cs#L41`: `new DockerImage("testcontainers/ryuk:0.14.0@sha256:7c1a8a9a47c780ed0f983770a662f80deb115d95cce3e2daa3d12115b8cd28f0")`. A setting of Testcontainers can replace the image (line 142); this repository does not set it. A pull by digest guarantees that the image is always the same (`https://docs.docker.com/reference/cli/docker/image/pull/`, "Pull an image by digest"). A new version of Testcontainers may bring another image.
- **Digests compared on 2026-12-16, by the orchestrator.** The mirror's: a `HEAD` request for `https://mirror.gcr.io/v2/<repository>/manifests/<tag>`, header `Docker-Content-Digest`. Docker Hub's: `docker buildx imagetools inspect <image>`. Equal for all four, on that day:

  | Image | Digest on both |
  |---|---|
  | `testcontainers/ryuk:0.14.0` | `sha256:7c1a8a9a47c780ed0f983770a662f80deb115d95cce3e2daa3d12115b8cd28f0` |
  | `postgres:19` | `sha256:ffa9a6909478743bc0d0ad74a0540bba05b2986730665aa4ad8b092ec0422553` |
  | `postgres:18.6` | `sha256:e3d24f6906d0760bf4da0dae872415391ededefad23fd471c47dc53b0ddf3c42` |
  | `rabbitmq:4.4` | `sha256:adbc4978c0a963c7318bae4ba862473c9ed50d0383c647d27ee22de5af5e13e8` |

- **CI run 49912027987** of pull request #1833 (head d83d1cc5). The step's log shows `Registry mirrors: ["https://mirror.gcr.io/"]` in `build-test` and in both `sample-transports` jobs; all three passed, and their logs hold no 429 from Docker Hub. This does not prove which registry served an image.
