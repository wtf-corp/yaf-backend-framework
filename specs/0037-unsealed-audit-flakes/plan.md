# 0037 — The flaky UnsealedAuditTests: plan

**Spec** `specs/0000-framework/` (here `docs/spec/`): `07` §4 (heartbeats of hosted loops), `12` §6 (liveness), `15` §3 (time and background work in tests). Source: issue #2077 with the owner's triage of 2026-12-22. No `spec.md`: this fixes tests of the initial build (`specs/AGENTS.md` rule 2) · **Status** Draft · **Model** Opus, by the owner's choice

## Approach

Two tests of `tests/Persistence.EfCore.PostgreSql.Tests/Audit/UnsealedAuditTests.cs` failed in CI on 2026-12-21. The logs of both runs can still be read (research §1). Both failed in the same way: liveness read `Unhealthy` right after the test moved the clock by 15 s. `Holder_BeatsTheHeartbeatOfTheWorkerHost` failed at line 130 after 3 s, so it did not time out on its 30 s wait as the issue says. `Holder_RunLongerThanThreeIntervals_StaysLive` failed at line 157 with `{Healthy, Unhealthy}`.

**The cause is in the tests** (research §2, §4). While the sealer's run goes on, the worker host beats its heartbeat and then sets a timer of one tick (5 s). Liveness reads `Unhealthy` once three ticks (15 s) have passed since the last beat. Both tests move the clock by exactly 15 s in one step. If the step comes between the beat and the timer, the timer is due 5 s after the step and the clock never moves again, so the last beat stays 15 s old. If the step comes before the host has beaten at the new time, the result is the same. With the system clock, a 15 s gap between those two statements means the loop's thread did not run for 15 s, which is a real stall, so `src/` is right. Forcing that window (a temporary delay of 200 ms between the beat and the timer) makes the first test fail 10 times in 10 and the second 7 in 10, with the same assertions and values as in CI (research §3). The issue's guess, a worker that does not yet wait on its own timer, is not the cause: the sealer's `PeriodicTimer` keeps a tick that comes early (research §3, B).

**The fix** (T1) changes only the test file. The class's test clock becomes a `FakeTimeProvider` that counts the timers set on it, as `SingletonWorkerHostTests.CountingClock` does. A step that the heartbeat has to survive then goes in three parts: wait until the worker host waits on its run's timer, move the clock, and wait until the host has set its next timer, which it does only after it has beaten at the new time. Line 124 and the step in `SlowBatches` use it. Each wait is bounded at 30 s real time and fails with a message, so a host that stops beating still fails the test, now with a reason. No assertion, timeout, category or `src/` file changes. A prototype passed 10 times in 10 for each test with the window forced, and the whole class passed twice that way (research §5).

**The other tests of the file** that move the clock once (lines 66, 86–88, 102, and also 174 and 208) are safe. Lines 66, 86–88 and 102 start no worker host and set no timer. The test awaits its reading after the step, on its own thread. Lines 174 and 208 step before the host starts, and neither test reads liveness (research §6). T1 leaves them as they are, except for the clock's type.

**Files read to decide:** listed in research §2.

### Alternatives rejected

| Alternative | Why not |
|---|---|
| Poll liveness with `Eventually` after the step | It does not close the window. A timer set after the step is due 5 s later, and the clock does not move again |
| Step the clock 5 s at a time | The host can stay in the window across all three steps, which follow each other at once on one thread |
| Set the timer before the beat in `SingletonWorkerHost` (`src/`) | `src/` is right with the system clock. The change would bend production code to a test clock and make the ticket tier high. The owner's triage: a cause in the test changes the test only |
| A real-time pause before the step | Forbidden (`yaf-testing` rule 7), and it only makes the race rarer |
| Move the counting clock into `YAF.Testing` | It would be new public API, and two private copies in two test projects are cheaper than that in this plan |
| A longer timeout, a retry or a skip | Excluded by the triage and hard rule 1. None of them touches the cause |

## Affected packages

| Layer | Package / area | Change |
|---|---|---|
| Core | — | none |
| Domain | — | none |
| Application | — | none |
| Infrastructure | — | none |
| Persistence | — | none; only its test project `tests/Persistence.EfCore.PostgreSql.Tests` changes, in one file |
| Http | — | none |
| Adapters | — | none |
| Testing (`Testing`, `Testing.Integration`) | — | none |
| Analyzers | — | none |
| Sample | — | none |
| Templates | — | none |
| Docs | — | none |

## Public API, schema and error-code delta

- **Added** none.
- **Changed** none.
- **Removed** none.

Breaking: no.
New dependency: no.

```factory:delta
{ "publicApi": [], "schema": [], "errorCodes": [], "contracts": [], "configuration": [], "telemetry": [], "dependencies": [], "editorconfig": [] }
```

## Schema and migration plan

none

## Test strategy

| Scenario | Requirements | Ticket | Level | Test project | Notes |
|---|---|---|---|---|---|
| The holder beats the heartbeat after a step of three ticks, also when the step meets the window between beat and timer | #2077; `07` §4; `12` §6 | T1 | integration (PostgreSQL) | `Persistence.EfCore.PostgreSql.Tests` | `Holder_BeatsTheHeartbeatOfTheWorkerHost`; the window forced as in research §3 |
| A run that lasts longer than three ticks stays live, also when a step meets the window | #2077; `07` §4; `12` §6 | T1 | integration (PostgreSQL) | `Persistence.EfCore.PostgreSql.Tests` | `Holder_RunLongerThanThreeIntervals_StaysLive`; the same forcing |
| The other tests of the class are unchanged in what they assert | #2077, triage | T1 | integration (PostgreSQL) | `Persistence.EfCore.PostgreSql.Tests` | Research §6: no race. Only the clock's type changes |
| `src/` does not change | triage | T1 | — | — | `git diff --exit-code` on `src` |

## Risks and rollback

| Risk | Likelihood | Mitigation | Rollback |
|---|---|---|---|
| The wait counts a timer that is not the host's, such as the lock request's timer before the run | Low | Count one-shot timers only after the sealer's periodic timer (research §5). A wrong count shows as a failure under the forcing, which E3 runs 20 times | Revert the pull request |
| A later change to how the host or the sealer waits breaks the counting | Low | The bounded wait fails with "the worker host waits on the clock" and does not hang or flake | Adjust the clock in the test |
| E3 changes `src/` while it runs | Certain, by design | It changes one line, fails with exit 3 when the line is not found, so it never passes without the forcing, and a trap reverts the file and rebuilds on every exit | `git checkout -- src/Infrastructure/Workers/SingletonWorkerHost.cs`, then build |

## Verification commands

    dotnet build YAF.slnx -c Release                                   # zero warnings
    dotnet test --project tests/Persistence.EfCore.PostgreSql.Tests -c Release --no-build   # Docker; exit 0
    git diff --exit-code origin/main...HEAD -- src                     # exit 0

The two tests 20 times in a row, as they are (E1) and with the window forced (E3), as in the block below.

```factory:exit
{
  "criteria": [
    {"text":"Holder_BeatsTheHeartbeatOfTheWorkerHost and Holder_RunLongerThanThreeIntervals_StaysLive pass 20 times in a row, as they are and with the window between beat and timer forced as in research §3 (T1)","checks":["E1","E3"]},
    {"text":"Persistence.EfCore.PostgreSql.Tests passes as a whole (T1)","checks":["E2"]},
    {"text":"The solution builds with zero warnings","checks":["V1"]},
    {"text":"This plan still passes the plan gate's checks","checks":["PC"]}
  ],
  "checks": [
    {"id":"V1","title":"restore and build","run":"dotnet restore YAF.slnx && dotnet build YAF.slnx -c Release --no-restore","expect":0},
    {"id":"E1","title":"the two heartbeat tests, 20 times","run":"for i in $(seq 20); do dotnet test --project tests/Persistence.EfCore.PostgreSql.Tests -c Release --no-build --filter-method \"*Holder_BeatsTheHeartbeatOfTheWorkerHost\" --filter-method \"*Holder_RunLongerThanThreeIntervals_StaysLive\" || exit 1; done","expect":0},
    {"id":"E2","title":"Persistence.EfCore.PostgreSql.Tests, with Docker","run":"dotnet test --project tests/Persistence.EfCore.PostgreSql.Tests -c Release --no-build","expect":0},
    {"id":"E3","title":"the two heartbeat tests, 20 times, with the window forced","run":"f=src/Infrastructure/Workers/SingletonWorkerHost.cs; trap 'git checkout -- \"$f\"; dotnet build tests/Persistence.EfCore.PostgreSql.Tests -c Release > /dev/null' EXIT; perl -0pi -e 's/(_heartbeat\\.Beat\\(\\);(\\r?\\n)(\\s*))(await work\\.WaitAsync)/$1await Task.Delay(200, CancellationToken.None).ConfigureAwait(false);$2$3$4/' \"$f\" || exit 3; git diff --quiet -- \"$f\" && exit 3; dotnet build tests/Persistence.EfCore.PostgreSql.Tests -c Release || exit 3; for i in $(seq 20); do dotnet test --project tests/Persistence.EfCore.PostgreSql.Tests -c Release --no-build --filter-method \"*Holder_BeatsTheHeartbeatOfTheWorkerHost\" --filter-method \"*Holder_RunLongerThanThreeIntervals_StaysLive\" || exit 1; done","expect":0},
    {"id":"PC","title":"plan-check of this plan","run":"node docs/spec/factory/.github/factory/plan-check.mjs specs/0037-unsealed-audit-flakes/plan.md --base HEAD","expect":0}
  ]
}
```

E3 runs last, since it changes and rebuilds the test project. On `main` before T1 it exits 1 (research §3, F).

## Research

[research.md](./research.md): §1 the CI logs, §2 the heartbeat and the test clock, §3 the reproduction, §4 the cause of each failure, §5 the prototype, §6 the other tests of the file, §7 an observation outside the scope.

## Decision log

| Date | Decision | Reason | By |
|---|---|---|---|
| 2026-12-22 | Plan 0037 covers #2077. Both tests are fixed in it, and the other tests of the file that step the clock once are looked at. The planner runs on Opus | Triage of #2077 | Owner, 2026-12-22 |
| 2026-12-22 | The fix changes the test file only | The cause is in the tests (research §4), and the triage limits a cause in the test to the test | Planner, per the triage |
| 2026-12-22 | One ticket for both tests | One cause, one file and one helper. Two tickets would touch the same lines one after the other | Planner |
| 2026-12-22 | The counting clock stays private to the test class | Moving it into `YAF.Testing` would be public API for two uses | Planner |

## Deviations from the specification

none

## Tickets

| Key | Title | Type | Area | Requirements | Depends on | Touches | Tier | Size | Failing test first | Verify |
|---|---|---|---|---|---|---|---|---|---|---|
| T1 | test(persistence): step the clock only while the worker host waits in UnsealedAuditTests | test | persistence | #2077; `07` §4; `12` §6; `15` §3 | — | `tests/Persistence.EfCore.PostgreSql.Tests/Audit/UnsealedAuditTests.cs` | low | 70 | Check first, with no test changed: force the window with the `perl` command of research §3, rebuild, and run the two tests 10 times each. `Holder_BeatsTheHeartbeatOfTheWorkerHost` fails at line 130 and `Holder_RunLongerThanThreeIntervals_StaysLive` at line 157 with `Unhealthy`. Post the counts on the ticket, then revert. Then the class's clock becomes a `FakeTimeProvider` that counts one-shot timers since the last periodic timer, after the model of `SingletonWorkerHostTests.CountingClock`, with a step that waits until the host waits, advances, and waits until the host has set its next timer. Each wait is bounded at 30 s and fails with a message. Line 124 and the step in `SlowBatches` use the step. No assertion, timeout or other test changes, apart from the clock's type | Under the forcing and without it: `for i in $(seq 20); do dotnet test --project tests/Persistence.EfCore.PostgreSql.Tests -c Release --no-build --filter-method "*Holder_BeatsTheHeartbeatOfTheWorkerHost" --filter-method "*Holder_RunLongerThanThreeIntervals_StaysLive" \|\| exit 1; done` exits 0; `dotnet test --project tests/Persistence.EfCore.PostgreSql.Tests -c Release --no-build` exits 0; `git diff --exit-code origin/main...HEAD -- src` exits 0; `dotnet build YAF.slnx -c Release` with zero warnings |
