import test from 'node:test';
import assert from 'node:assert/strict';
import { mkdtempSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import path from 'node:path';
import { execFileSync, spawnSync } from 'node:child_process';
import { fileURLToPath } from 'node:url';
import { worktreeGit } from '../worktree-git.mjs';

const script = path.join(path.dirname(fileURLToPath(import.meta.url)), '..', 'worktree-git.mjs');
const root = mkdtempSync(path.join(tmpdir(), 'worktree-git-'));
writeFileSync(path.join(root, 'gitconfig'), '');
// Temporary repositories only, isolated from the user's git configuration, also for the in-process runs. Nothing is pushed.
const env = Object.assign(process.env, {
  GIT_CONFIG_NOSYSTEM: '1', GIT_CONFIG_GLOBAL: path.join(root, 'gitconfig'),
  GIT_AUTHOR_NAME: 't', GIT_AUTHOR_EMAIL: 't@example.invalid', GIT_COMMITTER_NAME: 't', GIT_COMMITTER_EMAIL: 't@example.invalid',
});
const git = (dir, ...args) => execFileSync('git', ['-C', dir, ...args], { encoding: 'utf8', env }).trim();
const commit = (dir, file, text) => { writeFileSync(path.join(dir, file), text); git(dir, 'add', file); git(dir, 'commit', '-qm', `${file}: ${text}`); return git(dir, 'rev-parse', 'HEAD'); };

let count = 0;
/**
 * An upstream with main, a clone of it (the repository root) and a worktree of the clone on a ticket branch
 * stacked on a dependency's commit `onto`. With conflict, upstream main then changes the ticket's line too.
 */
function setup({ conflict = false } = {}) {
  const dir = path.join(root, String(++count));
  const [upstream, repo, worktree] = ['upstream', 'repo', 'wt'].map((name) => path.join(dir, name));
  execFileSync('git', ['init', '-q', '-b', 'main', upstream], { env });
  commit(upstream, 'a.txt', 'base\n');
  execFileSync('git', ['clone', '-q', upstream, repo], { env });
  git(repo, 'worktree', 'add', '-q', '-b', 'feat/7-thing', worktree, 'origin/main');
  const onto = commit(worktree, 'd.txt', 'dependency\n');
  commit(worktree, 'a.txt', 'ticket\n');
  commit(upstream, conflict ? 'a.txt' : 'b.txt', 'main\n');
  return { repo, worktree, onto, branch: 'feat/7-thing' };
}

const runScript = (cwd, ...args) => spawnSync(process.execPath, [script, ...args], { cwd, encoding: 'utf8', env });

test('restack_WorktreeNotListed_Refuses', () => {
  const { repo, onto, branch } = setup();
  const other = mkdtempSync(path.join(root, 'not-a-worktree-'));
  const result = runScript(repo, 'restack', other, onto, branch);
  assert.equal(result.status, 2, result.stderr);
  assert.match(result.stderr, /not a worktree/);
});

test('restack_OntoNotFortyHex_Refuses', () => {
  const { repo, worktree, onto, branch } = setup();
  for (const bad of [onto.slice(0, 39), `${onto}0`, 'HEAD~1', `--exec=${onto}`]) {
    const result = runScript(repo, 'restack', worktree, bad, branch);
    assert.equal(result.status, 2, `${bad}: ${result.stderr}`);
    assert.match(result.stderr, /forty hex/);
  }
});

test('restack_BranchNotATicketBranch_Refuses', () => {
  const { repo, worktree, onto } = setup();
  for (const bad of ['main', 'feat/thing', '-c', 'feat/7-thing;x', 'feat/8-other']) {
    const result = runScript(repo, 'restack', worktree, onto, bad);
    assert.equal(result.status, 2, `${bad}: ${result.stderr}`);
    assert.match(result.stderr, /ticket branch|is on/);
  }
});

// The origin of these is a local path, which the HTTPS check refuses: they run in-process with the check allowing it.
const local = (cwd, args) => { let out = ''; const code = worktreeGit(args, { cwd, allowUrl: () => true, print: (text) => { out += text; } }); return { code, out }; };

test('restack_Clean_RebasesOntoOriginMain', () => {
  const { repo, worktree, onto, branch } = setup();
  assert.equal(local(repo, ['restack', worktree, onto, branch]).code, 0);
  assert.equal(git(worktree, 'rev-parse', 'HEAD~1'), git(worktree, 'rev-parse', 'origin/main'));
});

test('restack_Conflict_AbortsAndExits1', () => {
  const { repo, worktree, onto, branch } = setup({ conflict: true });
  const head = git(worktree, 'rev-parse', 'HEAD');
  const { code, out } = local(repo, ['restack', worktree, onto, branch]);
  assert.equal(code, 1);
  assert.match(out, /^a\.txt$/m);
  assert.equal(git(worktree, 'rev-parse', 'HEAD'), head);
  assert.equal(git(worktree, 'status', '--porcelain'), '');
});

test('restack_FetchFails_Exits3', () => {
  const { repo, worktree, onto, branch } = setup();
  git(repo, 'remote', 'set-url', 'origin', path.join(root, 'missing'));
  assert.equal(local(repo, ['restack', worktree, onto, branch]).code, 3);
});

test('restack_SshOrigin_Refuses', () => {
  const { repo, worktree, onto, branch } = setup();
  git(repo, 'remote', 'set-url', 'origin', 'git@github.com:o/n.git');
  const result = runScript(repo, 'restack', worktree, onto, branch);
  assert.equal(result.status, 2, result.stderr);
  assert.match(result.stderr, /not HTTPS/);
});

test('push_NonHttpsPushUrl_Refuses', () => {
  const { repo, worktree, branch } = setup();
  git(repo, 'remote', 'set-url', 'origin', 'https://github.com/o/n.git');
  git(repo, 'remote', 'set-url', '--push', 'origin', 'ssh://git@github.com/o/n.git');
  const result = runScript(repo, 'push', worktree, branch);
  assert.equal(result.status, 2, result.stderr);
  assert.match(result.stderr, /not HTTPS/);
});

test('push_ExtraArgument_Refuses', () => {
  const { repo, worktree, branch } = setup();
  for (const extra of [['-c', 'core.sshCommand=x'], ['--receive-pack=x'], ['--force']]) {
    const result = runScript(repo, 'push', worktree, branch, ...extra);
    assert.equal(result.status, 2, `${extra}: ${result.stderr}`);
    assert.match(result.stderr, /usage/);
  }
});
