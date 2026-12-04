# 0019 — Maintenance of M4: research

What the plan relies on that was looked up or measured, with sources. Everything was checked against `main` at e6835c6 on 2026-12-04, on Windows 11 with the .NET SDK 11.0.100.

## 1. The flaky `ErrorCatalogStartupTests` (T1)

### What fails

Three tests of `tests/Application.Tests/Errors/ErrorCatalogStartupTests.cs` fail now and then in a full run of `YAF.slnx`, and pass when `tests/Application.Tests` runs alone. The batch of plan 0018 recorded them on every ticket that ran the full solution:

| Where | Failed |
|---|---|
| #743 (T33), evidence of 2026-12-03 | `Startup_AttributeNamesNoRegistry_FailsNamingTheAssembly` |
| #744 (T34), evidence of 2026-12-03 | three tests of the class |
| #745 (T75), evidence of 2026-12-03 | `Startup_TwoAssembliesShareACode_FailsNamingBothTypes` |
| #778 (T65), evidence of 2026-12-04 | `Startup_TwoAssembliesShareACode_FailsNamingBothTypes`, `Startup_UniqueCodes_Starts` |
| #822 (T11), body | one test, "at an `IsCollected(...)` assertion that waits on the garbage collector" |
| #704, exit check at e6835c6 | V2 and V3: `Application.Tests` "failed with 3 error(s) [+231/x3/?0]" |

### Reproduced

A full-solution run starts every test assembly as a process of its own, at the same time, so the machine is busy while `Application.Tests` runs. Six copies of `tests/Application.Tests` started at once give the same load:

    dotnet build tests/Application.Tests -c Release
    for i in 1 2 3 4 5 6; do dotnet test --project tests/Application.Tests -c Release --no-build > run$i.log 2>&1 & done; wait

| Run | Result |
|---|---|
| The project alone, three times in a row | 234 passed, 0 failed, each time |
| Six at once, twice (12 runs) | 6 of 12 runs failed: 1 or 2 tests each |
| Six at once, twice more (12 runs) | 2 of 12 runs failed |
| The same 12 runs with `DOTNET_TieredCompilation=0` | 0 of 12 failed |
| 18 runs, six at once, with the wait of T1 (below) | 0 of 18 failed |

The messages:

- `Expected IsCollected(context) to be True, but found False.` at `Startup_TwoAssembliesShareACode_FailsNamingBothTypes` (line 27), and the same for `IsCollected(assembly)` at `Startup_AttributeNamesNoRegistry_FailsNamingTheAssembly` (line 55).
- `Startup_UniqueCodes_Starts`: `Did not expect any exception, but found System.InvalidOperationException: The error registry System.Object named by assembly BadRegistry does not implement IErrorRegistry.`, thrown by `ErrorCatalogProvider.Read` (`src/Application/Errors/ErrorCatalogProvider.cs`, line 29).

### Cause

The class loads the fixtures `ErrorsAlpha.dll` and `ErrorsBeta.dll` into a collectible `AssemblyLoadContext`, and defines the collectible dynamic assembly `BadRegistry`. After each test it calls `Unload()` and checks with `IsCollected` that the context or the assembly is gone. `IsCollected` runs at most ten rounds of `GC.Collect()` and `GC.WaitForPendingFinalizers()`, back to back, with no pause between them.

Unloading is cooperative and finishes only once nothing holds the context any more, including threads with methods of its assemblies on their stacks (source 1). Ten immediate rounds take a few milliseconds. On a busy machine that is not always long enough: the work that still holds the context has not run yet. Turning tiered compilation off removed every failure, which points to the background compilation thread of the JIT as that work. It is a likely reason, not a proven one, and T1 does not depend on it.

The first failure then makes the next test fail. `LoadedAssemblySource` gives the catalogue `AppDomain.CurrentDomain.GetAssemblies()` (`src/Application/Errors/IErrorCatalogAssemblySource.cs`), which still lists an assembly that has not been unloaded. `Startup_UniqueCodes_Starts` builds a host over that default source, so it reads the duplicate fixtures or `BadRegistry` and fails to start. The comment on the class already says so: "Until their load context has unloaded, every catalogue read over the default source lists the duplicate fixtures".

The class is a collection with `DisableParallelization = true`, so no other test runs beside it. The failures do not come from a test running in parallel.

### The fix (T1)

`IsCollected` keeps its question: the context or the assembly must be collected, and the tests still fail when it is not. Only the waiting changes. Instead of ten immediate rounds, it collects, waits for pending finalizers and sleeps briefly between rounds, until the reference is dead or a time limit has passed. The trial used rounds 20 ms apart and a limit of 10 s. Over 18 loaded runs, every check passed after one to three rounds, so after 60 ms at most:

| Rounds needed | Checks |
|---|---|
| 1 | 15 |
| 2 | 38 |
| 3 | 1 |

The trial edit was reverted before this plan was committed. The time limit keeps a real leak from hanging the run: the assertion still fails after it.

Rejected:

- **Skipping or deleting the tests, or removing `IsCollected`.** That weakens a guard (hard rule 1). The checks prove that the startup check keeps no reference to an app's assemblies.
- **More immediate rounds, such as 100.** That does not wait for time to pass, and the failures need time, not more collections.
- **Running `Startup_UniqueCodes_Starts` over a fixed source.** It would no longer test the default source, which is its point, and the other two failures would remain.
- **Turning tiered compilation off for the test project.** That changes the runtime under test for every test in the project and hides the cause.

### Sources

1. Microsoft Learn, "How to use and debug assembly unloadability in .NET" (<https://learn.microsoft.com/en-us/dotnet/standard/assembly/unloadability>, page dated 2026-03-18, read on 2026-12-04): "With `AssemblyLoadContext`, the unload is 'cooperative'. Calling the `AssemblyLoadContext.Unload` method just initiates the unloading. The unloading finishes after: No threads have methods from the assemblies loaded into the `AssemblyLoadContext` on their call stacks. None of the types from the assemblies … are referenced by references outside of the `AssemblyLoadContext`, except for weak references …". And: "the unload doesn't complete immediately. … it relies on the garbage collector". The page's loop is the one the tests use (`i < 10`). It says that one pass is usually enough and that more may be needed, and it says nothing about waiting time.
2. The runs above, on the maintainer's machine, 2026-12-04, while this plan was written.

## 2. P5 of plan 0018's exit check (T19)

The exit check of plan 0018 on #704 (2026-12-04, at e6835c6) ran P5:

    dotnet tool restore && dotnet ef migrations has-pending-model-changes --project samples/conference/src/Services/Catalog/Infrastructure && dotnet ef migrations has-pending-model-changes --project tests/Persistence.EfCore.PostgreSql.Tests && dotnet ef migrations has-pending-model-changes --project tests/Fixtures/IntegrationTestApp

It exited with 1. The sample passed ("No changes have been made to the model since the last migration."). The second command ended with:

    More than one DbContext was found. Specify which one to use. Use the '-Context' parameter for PowerShell commands and the '--context' parameter for dotnet commands.

The lines before it, `error: unknown option: --applicationName` and "The entry point exited without ever building an IHost", come from the test project's own entry point, which EF Core's tools try first. The tools then go on without the host.

`tests/Persistence.EfCore.PostgreSql.Tests` declares these contexts on e6835c6: `CourseContext` (`Fixtures/CourseContext.cs`, with the migrations in `Fixtures/Migrations/` and the design-time factory `Fixtures/CourseContextFactory.cs`), and the private test contexts `SessionContext` (`AddYafPostgresTests.cs`), `NoteContext` (`MigrationHistoryTableTests.cs` and `Tenancy/TransactionScopeHost.cs`) and `ShelfContext` (`Migrator/RoleGrantTests.cs`). Only `CourseContext` has migrations. With `--context CourseContext` the command exits with 0: #744's evidence ran `dotnet ef migrations has-pending-model-changes --project tests/Persistence.EfCore.PostgreSql.Tests --context CourseContext` with exit 0 on 2026-12-03, and #734 records the same. `tests/Fixtures/IntegrationTestApp` declares one context, `TestAppContext`.

**Where the fix belongs: plan 0018's command, by a plan update.** `exit-check.mjs` runs each command of a plan's `factory:exit` block as written. The owner approved those commands with the plan, and the plan gate flags any plan with the block so that the owner approves every command before it can run (`yaf-writing-plans`, "Initial build"). The script knows nothing of EF Core, and nothing it could do would choose the right context. The command was wrong, not the runner. A plan update passes the plan gate again, so the owner sees and approves the changed command, as for the first one. Teaching the script to add `--context` would put tool knowledge into the kit and change a command the owner approved without the owner seeing it.

## 3. The in-flight list and a failed `build-test` (T20)

Pull request #882 (T35), head c85895d. Its check runs, read with `gh api "repos/wtf-corp/yaf-backend-framework/commits/c85895d73f2b3b96a638ef52c7e805d3d76b590c/check-runs?filter=all"` on 2026-12-04:

| Name | Started | Conclusion |
|---|---|---|
| `build-test` | 2026-12-03 21:57:01 | failure |
| `build-test` (re-run, same check suite) | 2026-12-04 05:04:32 | success |
| `references`, `factory-self-test`, `factory/test-evidence`, `gates` | 2026-12-03 21:57 | success |
| `factory/review`, `factory/doc-review` (reviewer app) | 2026-12-03 22:02 | success |

Between 21:59 and 05:04 the newest `build-test` had failed. `inflight.mjs` reads the newest check run per name (`newestChecks`), and `nextAction` judges only the names in `GATES` (`factory/tier`, `factory/ticket`, `factory/size`, `factory/delta`, `factory/guards`), `JOBS` (`references`, `factory-self-test`, `factory/test-evidence`), the two reviews, `factory/human-approval` and `factory/plan-gate` (`docs/spec/factory/.github/factory/inflight.mjs`, lines 11–13 and 31–80). A failed `build-test`, `pr-title`, `security` or `process`, the four jobs of `ci.yml` that the ruleset requires (`docs/maintainers/factory-setup.md`, "Required checks"), is read by nothing, so the last row returned "the checks are green: GitHub merges".

`newestChecks` already keeps only the runs of the app the ruleset accepts them from (the gates bot, `github-actions[bot]`, except for the two reviews), so a failed run from anybody else is not read. `gates.mjs` exits with 0 whatever the gates decide (line 63) and reports them as statuses, so a failed run of the `gates` job is a crash, not a red gate. A failed `factory/human-approval` is the normal state of a tier-high pull request that waits for the owner, and it already has a row of its own.
