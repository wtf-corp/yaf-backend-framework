import test from 'node:test';
import assert from 'node:assert/strict';
import { setRefusal } from '../status.mjs';

test('setRefusal_ClosedIssueInProgress_Refuses', () => {
  // The status race of #673: a late `set` moved closed #637 back to In progress.
  const refusal = setRefusal({ number: 637, state: 'closed' }, 'In progress');
  assert.match(refusal, /#637/);
  assert.match(refusal, /closed/);
  assert.match(refusal, /In progress/);
});

test('setRefusal_ClosedIssueDone_IsAllowed', () => {
  assert.equal(setRefusal({ number: 637, state: 'closed' }, 'Done'), null);
});

test('setRefusal_OpenIssue_IsAllowed', () => {
  assert.equal(setRefusal({ number: 637, state: 'open' }, 'In progress'), null);
});
