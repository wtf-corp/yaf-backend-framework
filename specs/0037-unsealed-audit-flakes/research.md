# 0037 — The flaky UnsealedAuditTests: research

Issue #2077, with the owner's triage of 2026-12-22. Checked against `origin/main` at a1f5e6f3, on Windows 11 with Docker 29.10.2 and 16 logical processors. Every change named below as forcing or prototype was made in the planner's worktree, run, and reverted. None is committed.

## 1. What failed

The issue says the logs of the two failed runs have expired. They have not: `gh run view --log` refuses them because they hold terminal escape sequences, but the jobs' logs are still served by the API:

```bash
gh api --allow-escape-sequences repos/wtf-corp/yaf-backend-framework/actions/jobs/156726263386/logs > job1.log   # run 50786637784, attempt 1, build-test
gh api --allow-escape-sequences repos/wtf-corp/yaf-backend-framework/actions/jobs/156770944821/logs > job2.log   # run 50799861044, attempt 1, build-test
```

| Test | Run, job | Duration | Line | Message |
|---|---|---|---|---|
| `Holder_BeatsTheHeartbeatOfTheWorkerHost` | 50786637784, 156726263386 | 3 s 021 ms | 130 | `Expected the enum to be HealthStatus.Healthy {value: 2}, but found HealthStatus.Unhealthy {value: 0}.` |
| `Holder_RunLongerThanThreeIntervals_StaysLive` | 50799861044, 156770944821 | 16 s 404 ms | 157 | `… but {HealthStatus.Healthy {value: 2}, HealthStatus.Unhealthy {value: 0}} differs at index 1.` |

`UnsealedAuditTests.cs`, `SingletonWorkerHost.cs` and `src/Infrastructure/Health/` have not changed since 2026-12-18 (09d9c956), so the line numbers are today's.

This corrects the issue on one point: `Holder_BeatsTheHeartbeatOfTheWorkerHost` did not time out on its 30 s wait. Both waits passed, and the liveness assertion after them failed after 3 s. Both tests failed in the same way: liveness read `Unhealthy` just after the test moved the clock by 15 s. The guess for the second test is confirmed: an assertion failed, with `Unhealthy` at index 1.

## 2. How the heartbeat meets the test clock

Files read: `UnsealedAuditTests.cs`; `src/Infrastructure/Workers/SingletonWorkerHost.cs`; `src/Infrastructure/Health/Heartbeat.cs`, `HeartbeatRegistry.cs`, `LivenessHealthCheck.cs`; `src/Persistence.EfCore/Audit/AuditSealerWorker.cs`, `AuditChainSealer.cs`, `UnsealedAuditMonitor.cs`; `src/Persistence.EfCore.PostgreSql/Audit/CommitSafeAuditRowSource.cs`; `src/Persistence.EfCore.PostgreSql/Workers/AdvisoryDistributedLock.cs`; `src/Application/Authorization/TenantElevation.cs`; `src/Testing/TestClock.cs`; `src/Testing.Integration/Eventually.cs`, `YafPostgreSqlFixture.cs`; `tests/Infrastructure.Tests/Workers/SingletonWorkerHostTests.cs`; `tests/Infrastructure.Tests/Health/LivenessTests.cs`; plan 0035 with its ticket #2036 and PR #2062.

- **Stall.** The worker host registers `yaf.singleton.yaf.audit-sealer` with a tick of 5 s (`s_tick`). `Heartbeat.IsStalled` is true once `now - lastBeat >= 3 × 5 s`. Both tests move the clock by exactly 15 s, so after the step liveness is healthy only if the host has beaten at the new time.
- **Beat, then wait.** While the run goes on, `BeatUntilEndAsync` beats and then waits with `work.WaitAsync(s_tick, _time, ct)`. The 5 s timer is set relative to the time when `WaitAsync` creates it, after the beat.
- **The test clock.** `FakeTimeProvider` 11.0.1 (`Directory.Packages.props`) updates the time under its lock in `Advance`, and then calls the due timers' callbacks itself, on the calling thread. Another thread already inside that loop takes them over. `GetUtcNow` runs the same loop. Source: [FakeTimeProvider.cs at v11.0.1](https://github.com/dotnet/extensions/blob/v11.0.1/src/Libraries/Microsoft.Extensions.TimeProvider.Testing/FakeTimeProvider.cs) (`Advance`, `WakeWaiters`, `GetUtcNow`). The host's continuation after the timer fires runs inline in that callback, so it beats before `Advance` returns: experiment D in §3.
- **The sealer's timer.** `AuditSealerWorker` waits on a `PeriodicTimer`. A tick that comes while nobody waits is kept and returned by the next `WaitForNextTickAsync` (`State.Signal` sets `_signaled`): [PeriodicTimer.cs](https://github.com/dotnet/runtime/blob/main/src/libraries/System.Private.CoreLib/src/System/Threading/PeriodicTimer.cs). Experiment B in §3 confirms this for 11.0.

**The window.** The host beats at time T and is about to set its timer. If the 15 s step comes in between, the timer is set at T + 15 s and is due at T + 20 s, but the clock does not move again. The last beat stays at T, and liveness reads `Unhealthy` at T + 15 s. The same holds if another thread runs the timer callbacks and has not beaten yet when the test reads liveness. Either way, the test reads liveness at the threshold before the host has beaten at the new time.

- **`Holder_RunLongerThanThreeIntervals_StaysLive`.** The step is in `SlowBatches`, on the sealer's thread, at the start of the run's first batch. The host enters `BeatUntilEndAsync` at the same moment, when the run first yields. The two threads race on every run, and the window is open from the first beat until the first timer is set.
- **`Holder_BeatsTheHeartbeatOfTheWorkerHost`.** The step is on the test's thread, after the first seal is visible, and the host normally waits on its timer by then. It fails only if the host's thread is held between its first beat and its timer from the run's start until the step, for example when it is descheduled on a loaded runner. That is rare, but it is the only path to `Unhealthy` at line 130 found in the code. Experiment F shows the symptom whenever the window is open.

**In the tests, not in `src/`.** With the system clock, time passes between the beat and the timer as the thread runs. A gap of 15 s there means the loop's thread did not run for 15 s: a stall, and reporting it is the job of liveness (`07` §4). Only the test clock's jump of 15 s, between two statements of a loop, turns a correct beat into a stale one.

## 3. Reproduction

Each run of the commands below used a Release build: `dotnet build tests/Persistence.EfCore.PostgreSql.Tests -c Release`, rebuilt after every forcing change and after every revert. Each run is one `dotnet test` process with Docker:

```bash
dotnet test --project tests/Persistence.EfCore.PostgreSql.Tests -c Release --no-build \
  --filter-method "*Holder_BeatsTheHeartbeatOfTheWorkerHost" --filter-method "*Holder_RunLongerThanThreeIntervals_StaysLive"
```

| # | Change (temporary) | Test | Runs | Result |
|---|---|---|---|---|
| A | none, with 32 threads of busy loops (`node` worker threads) on 16 logical processors | both | 15 | 15 × exit 0 |
| B | the issue's guess: `await Task.Delay(1000)` (real time) in `AuditSealerWorker` before each `WaitForNextTickAsync` | `Holder_BeatsTheHeartbeatOfTheWorkerHost` | 3 | 3 × exit 0: the kept tick starts the next pass |
| D | a busy spin of 300 ms after `work.WaitAsync` returns in `BeatUntilEndAsync`, before the next beat | each | 3 + 3 | 6 × exit 0: the beat after the step happens inside `Advance`, before the test goes on |
| F | **the window**: `await Task.Delay(200, CancellationToken.None)` (real time) between `_heartbeat.Beat()` and `work.WaitAsync` in `BeatUntilEndAsync` | `Holder_BeatsTheHeartbeatOfTheWorkerHost` | 10 | 10 × exit 2, line 130, `Expected live.Status to be HealthStatus.Healthy {value: 2}, but found HealthStatus.Unhealthy {value: 0}.` |
| F | the same | `Holder_RunLongerThanThreeIntervals_StaysLive` | 10 | 7 × exit 2, line 157, `{HealthStatus.Healthy, HealthStatus.Unhealthy} differs at index 1`; 3 × exit 0 |

F gives the same assertions and values as CI. In the three runs of the second test that pass under F, the sealer's step comes before the host's first beat, which then reads the new time. F is applied with one command, and the plan's exit check E3 uses the same one:

```bash
perl -0pi -e 's/(_heartbeat\.Beat\(\);(\r?\n)(\s*))(await work\.WaitAsync)/$1await Task.Delay(200, CancellationToken.None).ConfigureAwait(false);$2$3$4/' src/Infrastructure/Workers/SingletonWorkerHost.cs
```

It changes one line, the beat in `BeatUntilEndAsync`. The two beats in `PauseAsync` are not followed by `await work.WaitAsync`. Revert it with `git checkout -- src/Infrastructure/Workers/SingletonWorkerHost.cs` and rebuild.

A natural failure was not reproduced on this machine (A). CI failed twice on 2026-12-21, on runners that run the test projects in parallel.

## 4. Cause of each failure

| Test | Cause | Where | Confidence |
|---|---|---|---|
| `Holder_RunLongerThanThreeIntervals_StaysLive` | `SlowBatches` steps the clock by 15 s before the host has set the timer after its first beat, or before it has beaten at the new time | test | High: the CI message matches, F fails 7 in 10, and the race is open on every run |
| `Holder_BeatsTheHeartbeatOfTheWorkerHost` | the same step, at line 124 | test | Medium to high: the CI message and line match, F fails 10 in 10, and the code has no other path to `Unhealthy` there. A natural occurrence needs the host's thread held in the window, which was not observed here |

Neither is in the sealer's heartbeat hand-over. The fix changes the two tests only, and `src/` stays as it is.

## 5. A prototype of the fix (not committed)

To check the approach before planning it, the test class's clock was made a `FakeTimeProvider` subclass that counts the one-shot timers set since the last periodic timer. That subclass follows `SingletonWorkerHostTests.CountingClock`. It got a `StepAsync(by)` that waits until at least one one-shot timer has been set since the sealer's `PeriodicTimer`, which means the host waits on its run, then advances, then waits until the host has set its next timer, which means it has beaten at the new time. Line 124 and the step in `SlowBatches` called it. About 50 changed lines.

| Prototype | Runs | Result |
|---|---|---|
| with F | `Holder_BeatsTheHeartbeatOfTheWorkerHost` × 10 | 10 × exit 0 |
| with F | `Holder_RunLongerThanThreeIntervals_StaysLive` × 10 | 10 × exit 0 |
| with F | the whole class (8 tests) × 2 | 2 × exit 0 |
| without F | both tests × 5 | 5 × exit 0 |

Why the reset at the periodic timer: before the run, `BeatUntilEndAsync` of the lock request may also set a one-shot timer of 5 s. The sealer sets its `PeriodicTimer` inside the run before its first yield, since a system principal's elevation completes synchronously (`TenantElevation.CrossTenantAsync`). The host sets its run's timer only after that yield. So only a one-shot timer counted after the periodic timer shows that the host waits on its run.

## 6. The other tests of the file

The owner asked about the tests that move the clock once, outside a wait loop. None shares the race:

| Line | Test | Why it is safe |
|---|---|---|
| 66 | `OldestPastThreshold_DegradesReadinessAndRecordsSealLagOnce` | No worker host and no timer. The step comes before `MeasureAsync` and `AuditHealthAsync`, which the test awaits after it on its own thread, and the monitor reads the clock when it is read (`UnsealedAuditMonitor.Lag`) |
| 86, 88 | `SealLag_IsTheOldestRowsAgeInSeconds` | The same. The writer stamps each row when it saves, and both saves and steps are awaited in order |
| 102 | `UnderThreshold_IsHealthy` | The same as line 66 |
| 174 | `NotTheHolder_ReportsNoBacklog` | The step comes before the host starts, so no loop or heartbeat exists yet. The steps that wake the host are inside the `Eventually` loop (line 181), so a step that comes too early is made up by the next attempt. Liveness is not read |
| 208 | `HolderThatLosesTheLock_ReportsNoBacklogAnyMore` | The step comes before the host starts. Readiness turns `Healthy` when the run ends (`monitor.Reset`), which needs no clock. Liveness is not read |

They passed under F with the prototype in place (§5, the whole class twice).

Beyond the file, read and not in scope: `SingletonWorkerHostTests` already waits for the loops' timers before and after each step (`TickAsync`, `CountingClock`). `LivenessTests` beats its heartbeats itself, with no loop. `AuditSealerTests` and `AuditSealerSingletonTests` step by `Audit:SealInterval` and wait for seals, and the `PeriodicTimer` keeps that tick (B). They do not read liveness.

## 7. Noticed, not in scope

`Heartbeat` reads `GetUtcNow`, the wall clock, not `GetTimestamp`. A forward jump of the system clock by 15 s or more would therefore show every heartbeat as stalled until its next beat, at most one tick later. This is mentioned for the owner and is not part of this plan.
