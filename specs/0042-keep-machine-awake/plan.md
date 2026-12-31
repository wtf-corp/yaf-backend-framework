# 0042 — Keep the machine awake during a factory run: plan

**Spec** none: a change to the factory, asked for by the owner on 2026-12-31 (decision log) · **Status** Draft · **Model** Opus, by the owner's choice

## Approach

The owner asked that the factory keeps the computer up while it runs; the screen may dim. `AGENTS.md` ("Unattended runs", Limits) only says "The machine stays awake and the session open", and nothing sees to it.

**What the helper can and cannot do.** The power log of the owner's machine (research §1) corrects the first reading of the stall of 2026-12-31. The machine did not fall asleep by idling at 11:21. It was on mains then, and the factory went on working with the screen off. At 11:39:02 it was unplugged and at 11:39:04 its lid was closed; it slept until the lid was opened at 15:32. No program can prevent that sleep by asking (research §2).

| Situation (Windows, Modern Standby) | Without the helper, on this machine | With the helper |
|---|---|---|
| Mains, lid open, screen off | Sleeps after 4 h without input: all 36 idle periods that lasted longer, in six weeks | Stays awake as long as the run holds it |
| Battery, screen off | Sleeps after 7 to 10 min | At most 5 min longer (Windows ends the request) |
| Lid closed, power button, Sleep in the Start menu | Sleeps at once | The same |

So the helper is worth having for nights and long absences on mains. For the stall of 2026-12-31 only a rule for the person helps: plugged in, lid open. The ticket writes both into `AGENTS.md`. Q1 and Q2 put this to the owner.

**The helper** is `.github/scripts/keep-awake.mjs`, Node 22+, no dependency, like the scripts beside it. Two commands:

- `hold`: keep the machine awake for two hours from now. Every tick calls it, so each tick renews the hold. The longest planned wait between ticks is 60 minutes.
- `stop`: end the hold.

**How it works.** `hold` writes the end time to a file `lease` in the folder `yaf-keep-awake` of the system's temporary directory. If no holder is active it starts one and returns; it does not itself stay in the background. A finished background command would wake the session and start another tick.

The holder is the same script, started as a detached process with that folder as its working directory, so that it locks no worktree. It starts Windows PowerShell 5.1 (`powershell.exe`, part of Windows), which calls `PowerCreateRequest` and `PowerSetRequest` with `PowerRequestSystemRequired`, prints `held` and waits for the end of its input. Every 30 seconds the holder reads the lease and writes the time to a file `beat`. When the lease has passed or is gone, it closes the input and both processes end. If the holder dies, the input closes too. Windows drops a request when its process ends, so no request is left behind. A spike showed the detached start, the request and both endings (research §3).

**A second start** is avoided by the beat: when it is younger than 90 seconds, `hold` only renews the lease. Should two holders run anyway (two sessions, or a tick right after a sleep), nothing breaks: both end with the same lease.

**Failure is visible.** After a start, `hold` waits up to 15 seconds for the first beat, which the holder writes only after `held`. Without it, it prints the reason and exits 1. The tick goes on and names it in its report: a run without the helper is what we have today.

**The proof that it holds.** When two rounds of the holder are more than 90 seconds apart, it writes `not running from … to …` to `log.txt` in the same folder. Windows pauses desktop programs in standby, so a sleep shows as such a line. A missing standby event proves nothing: Windows logs event 506 whenever the screen goes off, also while everything runs (research §1).

**The command.** In `factory-run.md` step 1 runs `stop` when the factory is paused and `hold` otherwise. Step 4 runs `stop` before it ends the loop. Its `allowed-tools` get the two exact commands, for Bash and PowerShell, without a wildcard. Both run without the token helper, so the holder never has a token. After `Esc` or a closed session nothing calls `stop`: the hold ends by itself, at most two hours after the last tick.

**Windows only.** On another system `hold` starts nothing, says so and exits 0. macOS and Linux have a command that wraps the whole session, which needs no code: `caffeinate -i claude` and `systemd-inhibit --what=idle:sleep claude`. `AGENTS.md` names them, as not tried here (Q3).

**`AGENTS.md`**, "Unattended runs": "What runs without a prompt" names the helper, "Stop" says when the hold ends, and the first item of "Limits" says: plugged in and with the lid open; what the helper does and does not prevent, as in the table above; that it changes no power setting and leaves the screen alone; the two wrappers. The kit README gets one paragraph under "Running the orchestrator", with the place of `log.txt`.

**Out of scope.** Container timeouts of the same day also came with the machine awake, when two container-heavy test runs saturated the disk. This plan does not address them.

**Number.** `specs/` on `main` ends at 0038 and 0041; 0039 and 0040 are reserved for the rest of M9 (plan 0038, Q1). No file reserves 0042 and no remote branch names it. The two mentions of `specs/0042-outbox-parking` in the skills are examples.

**Files read:** `.github/scripts/factory-token.mjs` and its tests, `sync-references.mjs`, `docs/spec/factory/.claude/commands/factory-run.md`, `docs/spec/factory/.claude/settings.json`, `docs/spec/factory/README.md`, `policy.json`, `guards.mjs`, `.github/workflows/factory-gates.yml`, and the orchestrator's prototype.

### Alternatives rejected

| Alternative | Why not |
|---|---|
| The prototype as it is: PowerShell in the background, tied to the Claude Code process | It goes on after `Esc` while the session stays open. It finds its owner by walking up the parent processes. A script in PowerShell gets no test from the present CI step, `node --test` |
| Tie the hold to the process id in `CLAUDE_PID` | Set in the sessions seen here, but we found no documentation of it. The lease covers the closed session and `Esc` alike |
| Also request `PowerRequestExecutionRequired`, as the prototype does | It protects only the calling process from the management of Store apps. The factory's work is in other processes |
| `SetThreadExecutionState` | Bound to a thread. The documentation of `PowerSetRequest` is the one that states the rules for Modern Standby, and a request carries a reason that `powercfg /requests` shows |
| PowerToys Awake | One more program to install, to call the same kind of request |
| Set "Sleep after" to "Never" on mains, by hand | Works without code and is the fallback if the helper fails. But it holds always, not only during a run, and the owner asked for the factory to do it (Q2) |
| Let the factory change the lid action or the sleep timeout | A saved setting of the person's machine; a crashed run would leave it changed |

## Affected packages

| Layer | Package / area | Change |
|---|---|---|
| Core | — | none |
| Domain | — | none |
| Application | — | none |
| Infrastructure | — | none |
| Persistence | — | none |
| Http | — | none |
| Adapters | — | none |
| Testing (`Testing`, `Testing.Integration`) | — | none |
| Analyzers | — | none |
| Sample | — | none |
| Templates | — | none |
| Docs | — | none in `docs/`; the factory's own files: a new script with its tests, `factory-run.md` and its copy, `AGENTS.md`, the kit README |

## Public API, schema and error-code delta

- **Added** none.
- **Changed** none.
- **Removed** none.

Breaking: no.
New dependency: no. The script uses Node and what Windows contains.

**Guard files.** Every file of T1 is on a sensitive path (`.github/**`, `.claude/**`, `AGENTS.md`, `docs/spec/**`), so T1 is tier high and waits for the owner's approving review. None can be declared line by line (ADR-0034). T1 widens the pre-approved commands by two, `keep-awake.mjs hold` and `keep-awake.mjs stop`. It weakens no guard that `factory/guards` looks for, so it needs no `guard-change` label. It changes no workflow.

```factory:delta
{ "publicApi": [], "schema": [], "errorCodes": [], "contracts": [], "configuration": [], "telemetry": [], "dependencies": [], "editorconfig": [] }
```

## Schema and migration plan

none

## Test strategy

CI runs `node --test ".github/scripts/tests/*.test.mjs"` on Linux with Node 22 (`factory-gates.yml`). The tests pass a fake clock, a fake process start and a temporary folder, so they need neither Windows nor waiting. CI cannot show that Windows stays awake; checks A and B do.

| Scenario | Requirements | Ticket | Level | Test project | Notes |
|---|---|---|---|---|---|
| The first `hold` starts one holder; a second renews the lease and starts none; a stale beat starts one | Second start | T1 | unit | `.github/scripts/tests` | CI |
| The holder ends after the lease, after `stop`, and when its PowerShell ends | Ends with the run | T1 | unit | same | CI |
| No beat within the time limit gives exit 1 with the reason | Failure is visible | T1 | unit | same | CI |
| A gap between two rounds is logged | The proof | T1 | unit | same | CI |
| Another system starts nothing and exits 0 | Windows only | T1 | unit | same | CI |
| `factory-run.md` pre-approves exactly the two commands per shell | Guard files | T1 | unit | same | CI, reads the source file |
| **A.** `hold`, `hold`, `stop` on Windows | The request is real | T1 | by hand | — | The implementer, before the pull request; output on the ticket |
| **B.** The machine stays awake past its sleep timeout | The owner's request | T1 | by hand | — | The first run that leaves the machine alone on mains for more than 4 hours; see below |

**Check B.** On mains, lid open, no input for longer than the sleep timeout of the power plan (4 h on the owner's machine). It passes when `log.txt` has no `not running` line for that time and the next Kernel-Power event 507 has `SleepEntered` = `false` with a `ScreenOffDurationInUs` above the timeout. The control exists: without a hold, all 36 such periods show `SleepEntered` = `true` (research §1). The orchestrator reads both and posts the result on T1's issue. This comes after the merge. If the prototype runs through such a night first, event 507 gives the answer before it. If check B fails, the owner sets "Sleep after" to "Never" on mains, and the plan is updated.

## Risks and rollback

| Risk | Likelihood | Mitigation | Rollback |
|---|---|---|---|
| The owner relies on the helper with the lid closed or on battery, and the run stalls again | High without the text | "Limits" in `AGENTS.md` says it first; Q1 | — |
| The request does not hold on this machine although the documentation says so | Low | Check B, with a control | Set "Sleep after" by hand; revert T1 |
| The machine stays awake after the run | Low | The lease ends the hold at most two hours after the last tick; `stop` at the end and on pause | `node .github/scripts/keep-awake.mjs stop` |
| A single tick, or a wait for a writer, lasts longer than two hours | Low | The step's wake-up comes after 5 minutes while a writer runs. Sleep on mains needs four hours without input besides | Lengthen the lease |
| Claude Code ends detached processes in a later version | Low | The next tick finds no fresh beat and starts a new holder | — |
| Security software blocks `powershell.exe` compiling the call (`Add-Type`) | Low | Exit 1 with the reason; the run goes on | As above |

## Verification commands

    node --test ".github/scripts/tests/*.test.mjs"            # exit 0
    node .github/scripts/sync-references.mjs --check          # exit 0
    node .github/scripts/validate-instructions.mjs            # exit 0

    # check A, on Windows
    node .github/scripts/keep-awake.mjs hold                  # "started", with the end time; exit 0
    node .github/scripts/keep-awake.mjs hold                  # "renewed"; exit 0
    node .github/scripts/keep-awake.mjs stop                  # exit 0; the holder and its powershell.exe are gone within 60 s

In a terminal run as administrator, `powercfg /requests` shows `YAF factory run` under SYSTEM while the hold is active. That is optional and for the owner; no agent runs elevated.

## Research

[research.md](./research.md): §1 the power log of the owner's machine, §2 what the systems document, §3 the spike, §4 what is not verified.

## Open questions for the owner

An approving review of this plan accepts the recommendations, unless the review says otherwise.

| # | Question | Recommendation |
|---|---|---|
| Q1 | The stall of 2026-12-31 came from closing the lid on battery, which the helper cannot prevent. Is "plugged in, lid open" the rule for a run? | Yes. If you want to close the lid on mains, set "When I close the lid" to "Do nothing" for "Plugged in" yourself. The factory does not touch it, and we have not tried it. On battery let the machine sleep: a closed laptop working in a bag gets hot and empties the battery |
| Q2 | Build the helper, or set "Sleep after" on mains to "Never" by hand? On mains the helper gains only what comes after the first four hours | Build it. It is what you asked for, it needs no memory, and outside a run your power plan stays as it is. The setting is free and takes a minute, if you prefer it: then T1 shrinks to the text in `AGENTS.md` |
| Q3 | Windows only for now? | Yes. The run is on Windows, and code for macOS and Linux could not be checked. Each has a one-line wrapper |

## Decision log

| Date | Decision | Reason | By |
|---|---|---|---|
| 2026-12-31 | "yes, you can add an instruction to the factory tpo keep the computer up when factory is ruinning. although it cvan dim its screen" | A run stalled while the machine slept | Owner |
| 2026-12-31 | A planner on Opus | — | Owner |
| 2026-12-31 | A lease that each tick renews, in place of a process that follows the session | Ends after `Esc` too, needs no search for the session's process, can be tested on Linux | Planner |
| 2026-12-31 | Request the system only, not the execution of the calling process | Research §2 | Planner |

## Deviations from the specification

none

## Tickets

| Key | Title | Type | Area | Requirements | Depends on | Touches | Tier | Size | Failing test first | Verify |
|---|---|---|---|---|---|---|---|---|---|---|
| T1 | ci: keep the machine awake during an unattended run | chore | ci | The owner's request of 2026-12-31; Approach; Q1, Q2, Q3 | — | `.github/scripts/keep-awake.mjs`, `.github/scripts/tests/keep-awake.test.mjs`, `docs/spec/factory/.claude/commands/factory-run.md`, `.claude/commands/factory-run.md`, `AGENTS.md`, `docs/spec/factory/README.md` | high | 300 | In the new `.github/scripts/tests/keep-awake.test.mjs`, with a fake clock, a fake start and a temporary folder: `hold with no beat starts one holder and waits for its beat`; `hold with a fresh beat renews the lease and starts none`; `hold with a stale beat starts a holder`; `hold without a beat in time exits 1 with the reason`; `hold on another platform starts nothing and exits 0`; `the holder ends when the lease has passed`; `the holder ends when stop removed the lease`; `the holder ends when its child ends`; `the holder logs a gap between two rounds`; `factory-run pre-approves hold and stop for both shells, without a wildcard`. They fail: the script does not exist | `node --test ".github/scripts/tests/*.test.mjs"` passes; `node .github/scripts/sync-references.mjs --check` and `node .github/scripts/validate-instructions.mjs` exit 0; check A on Windows, its output on the ticket; check B after the merge |
