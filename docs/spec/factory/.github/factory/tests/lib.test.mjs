import test from 'node:test';
import assert from 'node:assert/strict';
import { api, inProgressCheck, statusBody } from '../lib.mjs';

test('inProgressCheck builds a check run in progress without a conclusion', () => {
  const sha = 'a'.repeat(40);
  const body = inProgressCheck('factory/review', sha, 'the review is running');
  assert.deepEqual(body, {
    name: 'factory/review',
    head_sha: sha,
    status: 'in_progress',
    output: { title: 'the review is running', summary: 'the review is running' },
  });
  assert.equal('conclusion' in body, false);
  assert.equal('started_at' in body, false); // GitHub stamps the start, not the local clock
});

test('statusBody builds a commit status and cuts the description to 140 characters', () => {
  assert.deepEqual(statusBody('factory/tier', 'failure', 'x'.repeat(300), 'https://example.test/run'), {
    context: 'factory/tier',
    state: 'failure',
    description: 'x'.repeat(140),
    target_url: 'https://example.test/run',
  });
});

test('statusBody maps success through and leaves out target_url when the run is unknown', () => {
  const body = statusBody('factory/size', 'success', 'within the limit');
  assert.deepEqual(body, { context: 'factory/size', state: 'success', description: 'within the limit' });
  assert.equal('target_url' in body, false);
});

test('statusBody_Pending_IsAccepted', () => {
  assert.deepEqual(statusBody('factory/tier', 'pending', 'the gates are running'), { context: 'factory/tier', state: 'pending', description: 'the gates are running' });
});

// A fake `gh`: answers each call with the next outcome, a string (stdout) or an Error (thrown), and records the calls.
function fakeGh(...outcomes) {
  const calls = [];
  const run = (cmd, args) => {
    calls.push(args);
    const next = outcomes.shift();
    if (next instanceof Error) throw next;
    return next;
  };
  return { run, calls };
}
const failed = (stderr) => Object.assign(new Error(`Command failed: gh api\n${stderr}`), { stderr });
const noSleep = () => {};

test('api_ServerErrorOnce_Retries', () => {
  const gh = fakeGh(failed('gh: Server Error (HTTP 502)'), '{"id":1}');
  assert.deepEqual(api('repos/o/r/statuses/abc', { method: 'POST', body: {}, run: gh.run, sleep: noSleep }), { id: 1 });
  assert.equal(gh.calls.length, 2);
});

test('api_ServerErrorTwice_Throws', () => {
  const gh = fakeGh(failed('gh: Server Error (HTTP 500)'), failed('gh: Server Error (HTTP 503)'), '{"id":1}');
  assert.throws(() => api('repos/o/r/pulls/1', { run: gh.run, sleep: noSleep }), /HTTP 503/);
  assert.equal(gh.calls.length, 2);
});

test('api_EmptyOrInvalidJsonOnce_Retries', () => {
  const empty = fakeGh(failed('unexpected end of JSON input'), '{"id":2}');
  assert.deepEqual(api('repos/o/r/check-runs', { method: 'POST', body: {}, run: empty.run, sleep: noSleep }), { id: 2 });
  assert.equal(empty.calls.length, 2);
  const invalid = fakeGh('{"id":', '{"id":3}');
  assert.deepEqual(api('repos/o/r/pulls/1', { run: invalid.run, sleep: noSleep }), { id: 3 });
  assert.equal(invalid.calls.length, 2);
});

test('api_NotFound_DoesNotRetry', () => {
  const gh = fakeGh(failed('gh: Not Found (HTTP 404)'), '{"id":1}');
  assert.throws(() => api('repos/o/r/issues/9', { run: gh.run, sleep: noSleep }), /HTTP 404/);
  assert.equal(gh.calls.length, 1);
});
