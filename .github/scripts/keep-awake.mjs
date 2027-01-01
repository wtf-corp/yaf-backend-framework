// Keeps a Windows machine on mains awake during an unattended factory run (plan 0042). The screen may go dark,
// and no power setting changes. It cannot prevent the sleep of a closed lid, the power button or the Start menu,
// and on battery Windows ends the request after minutes.
//
//   node .github/scripts/keep-awake.mjs hold    keep awake for two hours from now; each tick calls it again
//   node .github/scripts/keep-awake.mjs stop    end the hold, within 30 seconds
//
// Exit codes: 0 done, or not Windows; 1 the machine is not held, with the reason; 2 wrong usage.
//
// Files in the folder yaf-keep-awake of the system's temporary directory:
//   lease     when the hold ends (ms since 1970): written by `hold`, removed by `stop`
//   beat      when the holder last ran: the holder removes it when it ends
//   log.txt   the times in which the holder did not run, so the machine slept, and why PowerShell ended
// Node 22+, no dependencies.
import { spawn } from 'node:child_process';
import fs from 'node:fs';
import os from 'node:os';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

const LEASE_MS = 2 * 60 * 60 * 1000;
const ROUND_MS = 30 * 1000;
const STALE_MS = 90 * 1000;
const START_MS = 15 * 1000;
const POLL_MS = 250;

const DIR = path.join(os.tmpdir(), 'yaf-keep-awake');
const iso = (ms) => new Date(ms).toISOString();

function read(dir, name) {
  try {
    return fs.readFileSync(path.join(dir, name), 'utf8');
  } catch (error) {
    if (error.code === 'ENOENT') return '';
    throw error;
  }
}

const remove = (dir, name) => fs.rmSync(path.join(dir, name), { force: true });

/** Renews the lease and, without a fresh beat, starts a holder and waits for its beat. Returns the exit code. */
export async function hold({ dir, platform, now, sleep, start, print }) {
  if (platform !== 'win32') {
    print(`nothing started: on ${platform} wrap the session instead, see "Unattended runs" in AGENTS.md`);
    return 0;
  }
  fs.mkdirSync(dir, { recursive: true });
  const end = now() + LEASE_MS;
  // Renamed into place, so that the holder never reads half a lease. Before the beat is read: see `holder`.
  const draft = path.join(dir, `lease.${process.pid}`);
  fs.writeFileSync(draft, String(end));
  fs.renameSync(draft, path.join(dir, 'lease'));

  const beating = () => Math.abs(now() - Number(read(dir, 'beat'))) < STALE_MS;
  if (beating()) {
    print(`renewed: held until ${iso(end)}`);
    return 0;
  }
  const logged = read(dir, 'log.txt').length;
  const deadline = now() + START_MS;
  start();
  while (now() < deadline) {
    await sleep(POLL_MS);
    if (beating()) {
      print(`started: held until ${iso(end)}`);
      return 0;
    }
  }
  const reason = read(dir, 'log.txt').slice(logged).trim() || 'the holder gave no reason';
  print(`not held: no beat within ${START_MS / 1000} s: ${reason}`);
  return 1;
}

/** Ends the hold: the holder sees the missing lease in its next round. */
export function stop({ dir, print }) {
  remove(dir, 'lease');
  remove(dir, 'beat');
  print('stopped: the holder ends within 30 s');
  return 0;
}

/** Holds the power request while the lease runs. `request()` gives `held` and `ended` (promises) and `close()`. */
export async function holder({ dir, now, sleep, request }) {
  const log = (line) => fs.appendFileSync(path.join(dir, 'log.txt'), `${line}\n`);
  const leased = () => now() < Number(read(dir, 'lease'));
  const power = request();
  let held = false;
  let ended = null;
  const settled = [power.held.then(() => (held = true)), power.ended.then((reason) => (ended = reason))];
  let last = now();
  try {
    for (;;) {
      // First of all, also when the lease passed meanwhile: a sleep is most often longer than the lease.
      const time = now();
      if (time - last > STALE_MS) log(`not running from ${iso(last)} to ${iso(time)}`);
      last = time;
      if (ended !== null) return log(`PowerShell ended: ${ended}`);
      if (!leased()) {
        // `hold` writes the lease, then reads the beat; here the beat goes, then the lease is read again.
        // So either `hold` finds no beat and starts a holder, or this one sees the new lease and goes on.
        remove(dir, 'beat');
        if (!leased()) return;
      }
      if (held) fs.writeFileSync(path.join(dir, 'beat'), String(now()));
      await Promise.race([sleep(ROUND_MS), settled[1], ...(held ? [] : [settled[0]])]);
    }
  } finally {
    remove(dir, 'beat');
    power.close();
  }
}

// PowerCreateRequest with a reason text, then PowerSetRequest with PowerRequestSystemRequired (1).
// Windows drops the request when the process ends; the process ends when its input closes.
const POWERSHELL = `
$ProgressPreference = 'SilentlyContinue'
$ErrorActionPreference = 'Stop'
try {
  Add-Type -Namespace Yaf -Name Power -MemberDefinition @'
[StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
public struct ReasonContext { public uint Version; public uint Flags; public string Reason; }
[DllImport("kernel32.dll", SetLastError = true)]
public static extern IntPtr PowerCreateRequest(ref ReasonContext context);
[DllImport("kernel32.dll", SetLastError = true)]
public static extern bool PowerSetRequest(IntPtr request, int type);
'@
  $context = New-Object 'Yaf.Power+ReasonContext'
  $context.Flags = 1
  $context.Reason = 'YAF factory run'
  $request = [Yaf.Power]::PowerCreateRequest([ref]$context)
  if ($request -eq [IntPtr](-1)) { throw 'PowerCreateRequest failed' }
  if (-not [Yaf.Power]::PowerSetRequest($request, 1)) { throw 'PowerSetRequest failed' }
  [Console]::Out.WriteLine('held')
  [void][Console]::In.ReadLine()
} catch {
  [Console]::Out.WriteLine($_.Exception.Message)
  exit 1
}`;

/** The request, held by Windows PowerShell 5.1. */
function powerRequest() {
  const exe = path.join(process.env.SystemRoot ?? 'C:\\Windows', 'System32', 'WindowsPowerShell', 'v1.0', 'powershell.exe');
  // The module path of a PowerShell 7 session would keep Windows PowerShell from loading Add-Type.
  const env = Object.fromEntries(Object.entries(process.env).filter(([name]) => name.toLowerCase() !== 'psmodulepath'));
  const args = ['-NoProfile', '-NonInteractive', '-EncodedCommand', Buffer.from(POWERSHELL, 'utf16le').toString('base64')];
  const child = spawn(exe, args, { env, stdio: ['pipe', 'pipe', 'ignore'], windowsHide: true });
  let output = '';
  const held = new Promise((resolve) => {
    child.stdout.setEncoding('utf8').on('data', (text) => {
      output += text;
      if (/^held\r?$/m.test(output)) resolve();
    });
  });
  const ended = new Promise((resolve) => {
    child.on('error', (error) => resolve(error.message));
    child.on('close', (code) => resolve(`exit code ${code} ${output.trim()}`.trim()));
  });
  return { held, ended, close: () => child.stdin.end() };
}

/** Starts this script as the holder, detached and in `DIR`, so that it locks no worktree. */
function startHolder() {
  const script = fileURLToPath(import.meta.url);
  spawn(process.execPath, [script, 'holder'], { cwd: DIR, detached: true, stdio: 'ignore', windowsHide: true }).unref();
}

async function main(args) {
  const sleep = (ms) => new Promise((resolve) => setTimeout(resolve, ms));
  const common = { dir: DIR, now: Date.now, sleep, print: console.log };
  try {
    if (args.length === 1 && args[0] === 'hold') return await hold({ ...common, platform: process.platform, start: startHolder });
    if (args.length === 1 && args[0] === 'stop') return stop(common);
    if (args.length === 1 && args[0] === 'holder') return (await holder({ ...common, request: powerRequest })) ?? 0; // started by `hold`
  } catch (error) {
    console.error(`failed: ${error.message}`);
    return 1;
  }
  console.error('usage: node .github/scripts/keep-awake.mjs hold | stop');
  return 2;
}

if (process.argv[1]?.endsWith('keep-awake.mjs')) process.exit(await main(process.argv.slice(2)));
