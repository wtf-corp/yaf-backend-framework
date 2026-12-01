# 0016 — Maintenance of M3, before M4: research

This file holds the third-party behaviour that the plan's T9 and T31 rely on. Each item was checked on 2026-12-01 against the sources named below.

The versions it was checked for:

- **.NET.** The repository pins SDK 11.0.100 (`global.json`). `Microsoft.Extensions.Hosting` comes with the shared framework of `net11.0`.
- **Git.** The development machine runs git 2.55.0.windows.3.

## 1. The start order of `IHostedLifecycleService` (T9)

**Question.** T9 moves the startup checks into `IHostedLifecycleService.StartingAsync`. Does the host call `StartingAsync` on every lifecycle service before it calls `StartAsync` on any hosted service? And does an exception there stop the start?

**Sources.**

- API reference, `IHostedLifecycleService` (Microsoft.Extensions.Hosting.Abstractions v11.0.0, page moniker `net-11.0`): <https://learn.microsoft.com/en-us/dotnet/api/microsoft.extensions.hosting.ihostedlifecycleservice>. It says that `StartingAsync` is "Triggered before StartAsync(CancellationToken)".
- Conceptual docs, ".NET Generic Host", section `IHostApplicationLifetime`: <https://learn.microsoft.com/en-us/dotnet/core/extensions/generic-host>. It gives the order of the lifecycle events: 1. `StartingAsync`, 2. `StartAsync`, 3. `StartedAsync`, 4. `ApplicationStarted`. Its example shows this for a single service.
- Source, `Host.StartAsync`, at <https://github.com/dotnet/runtime/blob/release/10.0/src/libraries/Microsoft.Extensions.Hosting/src/Internal/Host.cs> and the same file on `release/11.0`. The order across services is set here:

  ```csharp
  // Call StartingAsync().
  if (_hostedLifecycleServices is not null)
  {
      await ForeachService(_hostedLifecycleServices, cancellationToken, concurrent, abortOnFirstException, exceptions,
          (service, token) => service.StartingAsync(token)).ConfigureAwait(false);

      // Exceptions in StartingAsync cause startup to be aborted.
      LogAndRethrow();
  }

  // Call StartAsync().
  await ForeachService(_hostedServices, cancellationToken, concurrent, abortOnFirstException, exceptions, ...
  ```

**Findings.**

- The whole `StartingAsync` pass over the lifecycle services is awaited before the `StartAsync` pass begins. `_hostedLifecycleServices` holds the registered hosted services that implement `IHostedLifecycleService`.
- An exception from `StartingAsync` goes into the host's exception list, and `LogAndRethrow()` throws it before any `StartAsync` runs.
- In sequential start (the default), the first exception stops the pass. With `ServicesStartConcurrently`, the exceptions are collected. Either way the host throws before any `StartAsync` runs: one exception is rethrown as it is, several as an `AggregateException`.
- The `ASP.NET Core` `WebApplication` runs on this generic host, so the same order holds for a web service.

**Consequence for T9.** The design holds. A check in `StartingAsync` fails the start before the `StartAsync` of any hosted service, wherever that service was registered.

One limit is left. Another library's `IHostedLifecycleService` that is registered earlier still runs its own `StartingAsync` before YAF's checks. That is acceptable: the checks only read registrations, and the failure still comes before any service's `StartAsync`.

T9's test registers a plain `IHostedService` before `AddYafApplication`.

## 2. Git's URL-scoped credential helper (T31)

**Question.** T31 replaces the token helper's unscoped `credential.helper` (an empty reset plus the helper, passed as `GIT_CONFIG_KEY_0`/`_1`) with `credential.https://github.com.helper`. Is a URL-scoped helper consulted only for matching URLs? Does an empty value still reset the list for that context? Does the environment configuration win over the user's files? And how is the result checked?

**Sources.**

- `gitcredentials(7)`, last updated in git 2.51.1, with no changes listed for 2.51.2 to 2.56.1: <https://git-scm.com/docs/gitcredentials>.
  - On credential contexts: Git "will consider the two a match if the context is a more-specific subset of the pattern in the config file". Protocols and hostnames are compared exactly: `https://example.com` matches neither `https://kernel.org`, `foo.example.com` nor `http://example.com`.
  - On helpers: "If `credential.helper` is configured to the empty string, this resets the helper list to empty (so you may override a helper set by a lower-priority config file by configuring the empty-string helper, followed by whatever set of helpers you would like)".
- `git-config(1)`, last updated in git 2.56.1: <https://git-scm.com/docs/git-config>.
  - On `GIT_CONFIG_COUNT`, `GIT_CONFIG_KEY_<n>` and `GIT_CONFIG_VALUE_<n>`: these "will override values in configuration files, but will be overridden by any explicit options passed via `git -c`". They are command-scope configuration.
  - The mode `--get-urlmatch <name> <URL>` is listed under DEPRECATED MODES: "Replaced by `git config get --url=<URL> <name>`".

**Findings.**

- A helper configured as `credential.https://github.com.helper` is consulted only for contexts on `https://github.com`. A request for any other host does not see it, so the app token is not offered there.
- The empty-string entry resets the helper list for the contexts it matches. Scoped to github.com, it clears the user's own helpers for github.com only, and leaves their helpers for other hosts in place.
- Because the pair comes from `GIT_CONFIG_*`, it overrides the user's configuration files. The gap that `AGENTS.md` lists remains: a `git -c` on the command line could override it.

**Consequence for T31.** The design holds, with one change. The check uses `git config get --all --url=<URL> credential.helper` instead of the deprecated `--get-urlmatch`. Under the helper's environment, the expected output is:

- `https://example.com`: none of the helper's entries;
- `https://github.com`: the empty reset and the token helper.

The implementer runs this check on the machine's git (2.55 here) and puts the output in the pull request.
