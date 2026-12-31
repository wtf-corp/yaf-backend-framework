# 0042 — research

All of it from 2026-12-31. The machine: a laptop with Windows 11 Pro, build 26300, Modern Standby (`powercfg /a`: S0 Low Power Idle, no S3), Node 24.21.0, Windows PowerShell 5.1, Claude Code 2.1.358. Times are local (UTC+1).

## 1. The power log

Read with `Get-WinEvent` (log `System`, provider `Microsoft-Windows-Kernel-Power`): 506 entering and 507 leaving Modern Standby, 105 change of power source. Event 507 also says whether the machine really slept (`SleepEntered`) and how long only the screen was off (`ScreenOffDurationInUs`).

**The day of the stall.**

| Time | Event |
|---|---|
| 10:39:27 to 11:16:28 | "Modern Standby", reason Idle Timeout, on mains, `SleepEntered` = false. The factory worked: comments by its apps at 10:46, 10:48, 10:52 and 10:54, a merge at 11:00 and one at 11:03 |
| 11:21:31 to 11:38:28 | The same, `SleepEntered` = false. A merge at 11:29 |
| 11:39:02 | Unplugged |
| 11:39:04 | 506, reason Lid, lid closed |
| 12:04:54 | 507 and 506 in the same second, reason 55 (battery drain budget exceeded). `SleepEntered` = true, screen-off part 0 min |
| 15:32:07 | 507, reason Lid, lid open, on battery. `SleepEntered` = true |

So the 506 of 11:21:31 and the 507 of 15:32:07 do not belong together, and a 506 alone does not mean that work stopped.

**Six weeks,** 2026-11-18 to 2026-12-31, the periods that began with reason Idle Timeout:

| Power | Periods | Slept | When |
|---|---|---|---|
| Mains | 619 | 36 | All 36 that lasted longer than 240 min, after 236 to 242 min with the screen off. The longest without sleep lasted 235 min |
| Battery | 135 | 38 | 33 of them after 7 to 10 min; 5 at once |

This matches the power plan (`powercfg /q`): screen off after 3 min, sleep after 4 h on mains and 10 min on battery. Lid close action: sleep, on both.

## 2. What the systems document

- **`PowerSetRequest`** (page updated 2025-07-01): `PowerRequestSystemRequired`: "The system continues to run instead of entering sleep after a period of user inactivity." "On Modern Standby systems on DC power, system and execution required power requests are terminated 5 minutes after the system sleep timeout has expired." "power requests are terminated upon user-initiated system sleep entry (power button, lid close or selecting Sleep from the Start menu)". `PowerRequestExecutionRequired`: "The calling process continues to run instead of being suspended or terminated by process lifetime management mechanisms." From Windows 7. <https://learn.microsoft.com/en-us/windows/win32/api/winbase/nf-winbase-powersetrequest>
- **Prepare software for modern standby** (2024-06-25): a system enters modern standby when the display turns off. In the first phase it waits for the sleep timeout and for power requests: "Power requests will block the NoCS phase indefinitely on AC power, and for up to 5 minutes on DC power." Desktop programs are paused only in a later phase (Desktop Activity Moderator). So a system request holds with the display off, on mains. <https://learn.microsoft.com/en-us/windows-hardware/design/device-experiences/prepare-software-for-modern-standby>
- **Modern Standby states** (2021-03-03) and **SleepStudy** (2025-01-13): the states Screen Off and Sleep, and the reason codes. <https://learn.microsoft.com/en-us/windows-hardware/design/device-experiences/modern-standby-states>, <https://learn.microsoft.com/en-us/windows-hardware/design/device-experiences/modern-standby-sleepstudy>
- **PowerToys Awake** (2026-11-17): the same approach as an installed program; changes no power plan. <https://learn.microsoft.com/en-us/windows/powertoys/awake>
- **Claude Code, background commands**: "Background tasks are automatically cleaned up when Claude Code exits." Detached processes are named for macOS and Linux only. <https://code.claude.com/docs/en/interactive-mode>
- **macOS `caffeinate`**: `-i` prevents idle sleep; `-s` works on mains only. Read on a third-party copy of the manual, not on a Mac. <https://ss64.com/mac/caffeinate.html>
- **`systemd-inhibit`** (systemd 263): `--what=idle:sleep`, mode `block` by default. The lid switch ignores such locks by default (`LidSwitchIgnoreInhibited=yes`). <https://www.freedesktop.org/software/systemd/man/latest/systemd-inhibit.html>, <https://www.freedesktop.org/software/systemd/man/latest/logind.conf.html>

## 3. The spike

A Node script, called in the foreground from Git Bash in a Claude Code agent session, started itself again with `detached: true`, `stdio: 'ignore'` and `windowsHide: true`, and returned at once. The detached process started `powershell.exe -NoProfile -NonInteractive -EncodedCommand …` with piped streams. The PowerShell part declared the two functions with `Add-Type`, created a request, set type 1 (system required), printed `held` and read a line from its input.

- The detached process went on after the call had returned. `held` came 0.7 s after the start.
- Closing the input ended PowerShell with exit 0.
- When the detached process ended without closing anything, PowerShell was gone 5 s later.
- PowerShell wrote progress records to its error stream although nothing failed. The holder must not take output there for a failure (`$ProgressPreference = 'SilentlyContinue'`, and judge by `held` and the exit code).

## 4. Not verified

- That the request keeps this machine awake beyond four hours: neither the spike nor the prototype has been through such a period. Check B of the plan is for that.
- That Windows lists the request: `powercfg /requests` needs an administrator.
- What a closed lid does with the action "Do nothing".
- `caffeinate` and `systemd-inhibit` in use.
- Whether the detached process outlives the Claude Code session on Windows. The plan does not depend on it.
