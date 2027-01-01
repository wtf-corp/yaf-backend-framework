// Tests of keep-awake.mjs with a fake clock, fake process starts and a temporary folder of their own:
// no process is started and nobody waits. That Windows stays awake is checked by hand (plan 0042, checks A and B).
import { test } from 'node:test';
import assert from 'node:assert/strict';
import fs from 'node:fs';
import os from 'node:os';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { hold, holder, stop } from '../keep-awake.mjs';

const NOW = Date.parse('2027-01-01T20:00:00Z');
const SECOND = 1000;
const HOUR = 3600 * SECOND;

/** A temporary folder, a clock that only `sleep` moves, and the calls of `start`. `onSleep(n)` runs after the n-th sleep. */
function world(t, { onStart = () => {}, onSleep = () => {} } = {}) {
  const dir = fs.mkdtempSync(path.join(os.tmpdir(), 'keep-awake-test-'));
  t.after(() => fs.rmSync(dir, { recursive: true, force: true }));
  const w = {
    dir,
    platform: 'win32',
    time: NOW,
    starts: 0,
    sleeps: 0,
    output: '',
    now: () => w.time,
    sleep: async (ms) => {
      w.time += ms;
      onSleep(++w.sleeps, w);
    },
    start: () => {
      w.starts++;
      onStart(w);
    },
    print: (line) => (w.output += `${line}\n`),
    write: (name, value) => fs.writeFileSync(path.join(dir, name), String(value)),
    read: (name) => (fs.existsSync(path.join(dir, name)) ? fs.readFileSync(path.join(dir, name), 'utf8') : null),
  };
  return w;
}

const beatNow = (w) => w.write('beat', w.time);

/** The power request of a holder: held at once unless `held` is false; `end(reason)` ends it like a dead PowerShell. */
function fakeRequest({ held = true } = {}) {
  const request = { closed: 0, close: () => request.closed++ };
  request.held = held ? Promise.resolve() : new Promise(() => {});
  request.ended = new Promise((resolve) => (request.end = resolve));
  return request;
}

const runHolder = (w, request) => holder({ ...w, now: () => w.now(), request: () => request });

test('hold with no beat starts one holder and waits for its beat', async (t) => {
  const w = world(t, { onSleep: (n, self) => n === 3 && beatNow(self) });
  assert.equal(await hold(w), 0);
  assert.equal(w.starts, 1);
  assert.equal(w.sleeps, 3);
  assert.equal(Number(w.read('lease')), NOW + 2 * HOUR);
  assert.match(w.output, /^started.*2027-01-01T22:00:00/);
});

test('hold with a fresh beat renews the lease and starts none', async (t) => {
  const w = world(t);
  w.write('lease', NOW + HOUR);
  w.write('beat', NOW - 89 * SECOND);
  assert.equal(await hold(w), 0);
  assert.equal(w.starts, 0);
  assert.equal(Number(w.read('lease')), NOW + 2 * HOUR);
  assert.match(w.output, /^renewed.*2027-01-01T22:00:00/);
});

test('hold with a stale beat starts a holder', async (t) => {
  const w = world(t, { onStart: beatNow });
  w.write('beat', NOW - 90 * SECOND);
  assert.equal(await hold(w), 0);
  assert.equal(w.starts, 1);
});

test('hold without a beat in time exits 1 with the reason', async (t) => {
  const w = world(t, { onStart: (self) => self.write('log.txt', 'an old line\nPowerShell ended: blocked\n') });
  w.write('log.txt', 'an old line\n');
  assert.equal(await hold(w), 1);
  assert.equal(w.time, NOW + 15 * SECOND);
  assert.match(w.output, /not held.*15 s/);
  assert.match(w.output, /PowerShell ended: blocked/);
  assert.doesNotMatch(w.output, /an old line/);
});

test('hold on another platform starts nothing and exits 0', async (t) => {
  const w = world(t);
  w.platform = 'linux';
  assert.equal(await hold(w), 0);
  assert.equal(w.starts, 0);
  assert.deepEqual(fs.readdirSync(w.dir), []);
  assert.match(w.output, /linux/);
});

test('the holder ends when the lease has passed', async (t) => {
  const beats = [];
  const w = world(t, { onSleep: (n, self) => beats.push(self.read('beat')) });
  w.write('lease', NOW + 60 * SECOND);
  const request = fakeRequest();
  await runHolder(w, request);
  assert.equal(w.time, NOW + 60 * SECOND);
  assert.equal(Number(beats.at(-1)), NOW + 30 * SECOND);
  assert.equal(request.closed, 1);
  assert.equal(w.read('beat'), null);
  assert.equal(w.read('log.txt'), null);
});

test('the holder ends when stop removed the lease', async (t) => {
  const w = world(t, { onSleep: (n, self) => n === 3 && stop(self) });
  w.write('lease', NOW + 2 * HOUR);
  const request = fakeRequest();
  await runHolder(w, request);
  assert.equal(w.sleeps, 3);
  assert.equal(request.closed, 1);
  assert.equal(w.read('beat'), null);
});

test('the holder ends when its child ends', async (t) => {
  const request = fakeRequest({ held: false });
  const beats = [];
  const w = world(t, {
    onSleep: (n, self) => {
      beats.push(self.read('beat'));
      if (n === 3) request.end('exit code 1');
    },
  });
  w.write('lease', NOW + 2 * HOUR);
  await runHolder(w, request);
  assert.ok(w.sleeps <= 4);
  assert.deepEqual(new Set(beats), new Set([null]), 'no beat before the request is held');
  assert.match(w.read('log.txt'), /PowerShell ended: exit code 1/);
});

test('the holder logs a gap between two rounds', async (t) => {
  const w = world(t, { onSleep: (n, self) => n === 2 && (self.time += 3 * HOUR) });
  w.write('lease', NOW + 2 * HOUR); // the gap is longer than the lease: logged all the same
  await runHolder(w, fakeRequest());
  assert.equal(w.sleeps, 2);
  assert.equal(w.read('log.txt'), 'not running from 2027-01-01T20:00:30.000Z to 2027-01-01T23:01:00.000Z\n');
});

for (const [how, end] of [
  ['its lease passed', (self) => (self.time += 2 * HOUR)],
  ['stop', (self) => stop(self)],
  ['its child ended', (self, request) => request.end('exit code 1')],
]) {
  test(`hold right after the holder has ended by ${how} starts a new one`, async (t) => {
    const request = fakeRequest();
    const w = world(t, { onStart: beatNow, onSleep: (n, self) => n === 2 && end(self, request) });
    w.write('lease', NOW + 2 * HOUR);
    await runHolder(w, request);
    assert.equal(await hold(w), 0);
    assert.equal(w.starts, 1);
  });
}

test('hold right after stop starts a holder although the old one still runs', async (t) => {
  const w = world(t, { onStart: beatNow });
  w.write('lease', NOW + HOUR);
  beatNow(w);
  stop(w);
  assert.equal(await hold(w), 0);
  assert.equal(w.starts, 1);
});

test('a holder about to end goes on when hold renewed the lease on its still fresh beat', async (t) => {
  const beats = [];
  const w = world(t, { onSleep: (n, self) => beats.push(self.read('beat')) });
  w.write('lease', NOW + 60 * SECOND);
  let renewed = false;
  w.now = () => {
    // The holder has found the lease passed and removed its beat; hold had read that beat just before.
    if (w.sleeps === 2 && !renewed && w.read('beat') === null) {
      renewed = true;
      w.write('lease', w.time + 60 * SECOND);
    }
    return w.time;
  };
  await runHolder(w, fakeRequest());
  assert.ok(renewed);
  assert.notEqual(beats[1], null, 'the beat was there when the lease passed');
  assert.equal(w.time, NOW + 120 * SECOND);
  assert.equal(w.read('beat'), null);
});

test('factory-run pre-approves hold and stop for both shells, without a wildcard', () => {
  const file = fileURLToPath(new URL('../../../docs/spec/factory/.claude/commands/factory-run.md', import.meta.url));
  const [, frontMatter, body] = fs.readFileSync(file, 'utf8').replaceAll('\r\n', '\n').split(/^---\n/m);
  const entries = frontMatter.split('\n').filter((line) => line.includes('keep-awake'));
  assert.deepEqual(entries, [
    '  - Bash(node .github/scripts/keep-awake.mjs hold)',
    '  - Bash(node .github/scripts/keep-awake.mjs stop)',
    '  - PowerShell(node .github/scripts/keep-awake.mjs hold)',
    '  - PowerShell(node .github/scripts/keep-awake.mjs stop)',
  ]);
  assert.match(body, /`node \.github\/scripts\/keep-awake\.mjs hold`/);
  assert.match(body, /`node \.github\/scripts\/keep-awake\.mjs stop`/);
});
