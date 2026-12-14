# 0030 — Follow-ups of M7: research

Third-party behaviour that a verdict of [the plan](./plan.md) rests on, checked on 2026-12-14.

## 1. Concurrent publishes on one channel (RabbitMQ.Client 7.3.0)

Question (#1591, Q2): `RabbitMqPublisher.PublishBatchAsync` starts every `BasicPublishAsync` on one channel without awaiting the previous one. Is that safe?

Source read: `projects/RabbitMQ.Client/Impl/Channel.BasicPublish.cs` and `Channel.PublisherConfirms.cs` at tag `v7.3.0` of `rabbitmq/rabbitmq-dotnet-client`.

- `BasicPublishAsync` first awaits `MaybeAcquirePublisherConfirmationLockAsync`, which on a channel with publisher confirmations awaits `_confirmSemaphore.WaitAsync(cancellationToken)`.
- While it holds the lock it takes the sequence number (`MaybeStartPublisherConfirmationTracking`: `_nextPublishSeqNo`, then `_nextPublishSeqNo++`) and writes the frames (`ModelSendAsync`).
- It releases the lock in `finally` (`MaybeReleasePublisherConfirmationLock`: `_confirmSemaphore.Release()`).

So on a channel with confirmations, as every channel of `RabbitMqPublisher` is, two calls never interleave their sequence numbers or frames. The order in which waiting calls get the semaphore is not a documented promise, and nothing needs it: the relay publishes through `PublishAsync` only (`OutboxRelay.cs`), and the claim takes at most one row per tenant and key per batch. Verdict in the plan: item 47, dropped.

## 2. A publisher's nack from a full queue (RabbitMQ 4)

Question (#1591, Q1): how can a test make the broker refuse a publish, so that `PublishAsync` throws?

Source: <https://www.rabbitmq.com/docs/maxlength>. "If `overflow` is set to `reject-publish` or `reject-publish-dlx`, the most recently published messages will be discarded", and with publisher confirms "the publisher will be informed of the reject via a `basic.nack` message". The page does not say which queue types support it, so T12 uses a classic queue (`x-max-length` 1, `x-overflow` `reject-publish`) that the test declares and fills itself. Used by T12.

## 3. Blocked connections (RabbitMQ 4)

Question (#1590, Q1): is a "blocked" flag still true after the client recovers the connection?

Source: <https://www.rabbitmq.com/docs/connection-blocked>. "The broker sends a `connection.blocked` method when the connection is blocked" and "a `connection.unblocked` method when it is unblocked". A `connection.blocked` notification "is sent to publishing connections the first time RabbitMQ is low on a resource". The page does not say whether a connection made while an alarm is in effect is told at once.

What follows for T11: the flag `RabbitMqConnection` keeps belongs to the connection the broker blocked. After a recovery the client runs on a new connection, and an unblock sent to the old one may never arrive, so the flag can stay true for good and readiness stays unhealthy. T11 clears it on recovery. The cost, named in the plan's risks: a new connection that the broker blocks without telling it reads as healthy until its first publish waits.

## 4. The advisory on `Microsoft.Bcl.Cryptography` (T15)

Question (#1513; the owner's decision of 2026-12-14 on epic #1642): which package brings in `Microsoft.Bcl.Cryptography` 10.0.2, which version fixes GHSA-jhxf-6qff-p2jg, and what is the smallest change that clears NU1903? Checked on 2026-12-14, on `main` at 5090098, .NET SDK 11.0.101.

**The advisory.** Source: <https://github.com/advisories/GHSA-jhxf-6qff-p2jg>. Microsoft Security Advisory CVE-2026-128145, ".NET Denial of Service Vulnerability", high, CVSS 3.1 7.5 (CWE-407): validating crafted JSON or CBOR input can take excessive CPU. Published on 2026-12-08, in GitHub's database on 2026-12-10. Affected among others: `Microsoft.Bcl.Cryptography` >= 10.0.0, <= 10.0.15 and = 11.0.0. Patched: 10.0.16 for the .NET 10 packages, 11.0.1 for the .NET 11 packages. The .NET 11.0.0 runtime is affected as well; the SDK 11.0.101 that `global.json` rolls forward to carries runtime 11.0.1.

**Where it comes from.** `dotnet nuget why YAF.slnx Microsoft.Bcl.Cryptography` shows one path in each of 22 projects: `YAF.Http` → `Microsoft.AspNetCore.Authentication.JwtBearer` 11.0.0 → `Microsoft.IdentityModel.Protocols.OpenIdConnect` 8.19.2 → `Microsoft.IdentityModel.Protocols`, `System.IdentityModel.Tokens.Jwt`, `Microsoft.IdentityModel.JsonWebTokens` 8.19.2 → `Microsoft.IdentityModel.Tokens` 8.19.2 → `Microsoft.Bcl.Cryptography` 10.0.2. The projects: `YAF.Http`, `YAF.Http.MinimalApis`, `YAF.Testing.Integration`, `yaf-compliance` (`tools/Compliance`); `Http.Tests`, `Http.MinimalApis.Tests`, `Testing.Integration.Tests`, `Compliance.Tests`, `Analyzers.Tests`, `Architecture.Tests`, `Conformance.InMemory.Tests`, `Conformance.RabbitMq.Tests`, `Messaging.RabbitMq.Tests`, `Persistence.EfCore.PostgreSql.Tests`, `IntegrationTestApp`; the sample's `Catalog.Api`, `Registrations.Api`, `Conference.AppHost`, `Catalog.Api.IntegrationTests`, `Registrations.Api.IntegrationTests`, `Conference.Messaging.IntegrationTests`, `Conference.EndToEnd.Tests`. ADR-0035 already lists the package among those JwtBearer brings (verified there on 2026-12-02).

`dotnet list YAF.slnx package --vulnerable --include-transitive` lists 22 projects with a vulnerable package, each with `Microsoft.Bcl.Cryptography` 10.0.2, High, GHSA-jhxf-6qff-p2jg, and no other package.

**No parent fixes it.** From the nuspecs on nuget.org (`https://api.nuget.org/v3-flatcontainer/<id>/<version>/<id>.nuspec`), 2026-12-14:

| Package | Latest | What it asks for |
|---|---|---|
| `Microsoft.AspNetCore.Authentication.JwtBearer` | 11.0.1 | `Microsoft.IdentityModel.Protocols.OpenIdConnect` 8.19.2 for `net11.0`, as 11.0.0 does |
| `Microsoft.IdentityModel.Tokens` | 8.25.0 | `Microsoft.Bcl.Cryptography` 10.0.2 for `net10.0`, in every version from 8.19.2 to 8.25.0 |
| `Microsoft.Bcl.Cryptography` | 11.0.1 | MIT; groups `net10.0` and `net11.0` with no dependencies |
| `Microsoft.Bcl.Cryptography` | 10.0.16 (latest of 10.0) | groups up to `net10.0`; no `net11.0` group |

**The pin.** `Directory.Packages.props` sets `ManagePackageVersionsCentrally` and `CentralPackageTransitivePinningEnabled`; a `PackageVersion` for a transitive package then sets its version (ADR-0032 decisions 2 and 3). Source: <https://learn.microsoft.com/en-us/nuget/consume-packages/central-package-management>, "Transitive Pinning": it "promotes a transitive dependency to a top-level dependency implicitly"; a pin below the requested version is error NU1109; and under "Transitive Pinning and Pack", "NuGet will promote the transitively pinned dependencies to explicit dependencies in the nuspec". So the packed `YAF.Http` and the packages that reference it will name `Microsoft.Bcl.Cryptography` 11.0.1, which carries the fix to their users. No pin of this kind is in the file yet; ADR-0032 and ADR-0035 decision 4 provide for it.

**Not a new dependency.** The package is already restored and allowed (ADR-0035 decision 1, "the packages it brings"); the pin changes its version from 10.0.2 to 11.0.1. ADR-0003's rule that a new dependency needs an ADR does not apply.

`Directory.Build.props` treats warnings as errors but keeps NU1901–NU1904 as warnings, with `NuGetAudit` on, mode `all`, level `low`: that is why the build exits 0 and still breaks the zero-warnings bar.
