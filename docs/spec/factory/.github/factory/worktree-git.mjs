// The orchestrator's two git actions on a ticket worktree, with checked arguments (#469 item 1). A permission
// wildcard on git would also match `-c …`, `--exec …` or `--receive-pack …`; this command takes none of them.
//   node .github/factory/worktree-git.mjs restack <worktree> <onto> <branch>
//     fetch origin main, then rebase --onto origin/main <onto> <branch>; on a conflict: abort, print the
//     conflicting files, exit 1
//   node .github/factory/worktree-git.mjs push <worktree> <branch>
//     push -u origin <branch>
// Run from the repository root, as the factory identity. Refused arguments exit 2 before git changes anything.
import { realpathSync } from 'node:fs';
import { spawnSync } from 'node:child_process';
import { parseWorktrees } from './inflight.mjs';

const TICKET_BRANCH = /^[a-z]+\/\d+-[a-z0-9][a-z0-9-]*$/; // <type>/<issue>-<slug>
const FORTY_HEX = /^[0-9a-f]{40}$/;
const USAGE = 'usage: worktree-git.mjs restack <worktree> <onto> <branch> | push <worktree> <branch>';

class Refused extends Error {}

const git = (dir, ...args) => spawnSync('git', ['-C', dir, ...args], { encoding: 'utf8' });
const same = (a, b) => (process.platform === 'win32' ? a.toLowerCase() === b.toLowerCase() : a === b);
const real = (p) => { try { return realpathSync.native(p); } catch { return null; } };

/** Checks the worktree and the branch; returns the worktree's path as git lists it. */
function check(worktree, branch) {
  if (!TICKET_BRANCH.test(branch)) throw new Refused(`${JSON.stringify(branch)} is not a ticket branch <type>/<issue>-<slug>`);
  const list = git('.', 'worktree', 'list', '--porcelain');
  if (list.status !== 0) throw new Refused(`git worktree list failed: ${list.stderr.trim()}`);
  const wanted = real(worktree);
  const listed = wanted && parseWorktrees(list.stdout).slice(1).find((w) => same(real(w.path) ?? '', wanted));
  if (!listed) throw new Refused(`${JSON.stringify(worktree)} is not a worktree of this repository`);
  if (listed.branch !== branch) throw new Refused(`the worktree is on ${listed.branch ?? 'a detached head'}, not ${branch}`);
  return listed.path;
}

/** Runs the action; returns the exit code. */
export function worktreeGit(args) {
  const [action, ...rest] = args;
  if (!((action === 'restack' && rest.length === 3) || (action === 'push' && rest.length === 2))) throw new Refused(USAGE);
  if (action === 'push') {
    const [worktree, branch] = rest;
    return git(check(worktree, branch), 'push', '-u', 'origin', branch).status === 0 ? 0 : 1;
  }
  const [worktree, onto, branch] = rest;
  if (!FORTY_HEX.test(onto)) throw new Refused(`onto must be a commit id of forty hex digits, not ${JSON.stringify(onto)}`);
  const dir = check(worktree, branch);
  const fetch = git(dir, 'fetch', 'origin', 'main');
  if (fetch.status !== 0) { process.stderr.write(fetch.stderr); return 1; }
  const rebase = git(dir, 'rebase', '--onto', 'origin/main', onto, branch);
  if (rebase.status === 0) return 0;
  const conflicts = git(dir, 'diff', '--name-only', '--diff-filter=U').stdout;
  git(dir, 'rebase', '--abort');
  process.stderr.write(rebase.stderr);
  process.stdout.write(conflicts);
  return 1;
}

if (process.argv[1]?.endsWith('worktree-git.mjs')) {
  try {
    process.exitCode = worktreeGit(process.argv.slice(2));
  } catch (error) {
    if (!(error instanceof Refused)) throw error;
    console.error(`refused: ${error.message}`);
    process.exitCode = 2;
  }
}
