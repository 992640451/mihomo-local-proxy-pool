import test from 'node:test';
import assert from 'node:assert/strict';
import { releaseState, successNoticeRemaining, supersededUpdate } from '../src/updateStatus.js';

const installed = { currentVersion: '1.6.2', latestVersion: '1.6.1', hasUpdate: false };
const oldJob = { state: 'succeeded', previousVersion: '1.5.0', targetVersion: '1.5.1', updatedAt: 1000 };

test('distinguishes local builds ahead of the release from matching and available releases', () => {
  assert.equal(releaseState(installed), 'ahead');
  assert.equal(releaseState({ ...installed, latestVersion: '1.6.2' }), 'current');
  assert.equal(releaseState({ ...installed, latestVersion: '1.10.0', hasUpdate: true }), 'available');
});

test('a failed or missing version check cannot confirm the local build is ahead', () => {
  assert.equal(releaseState(null), 'unknown');
  assert.equal(releaseState({ ...installed, latestVersion: null }), 'unknown');
  assert.equal(releaseState({ ...installed, warning: 'offline' }), 'unknown');
  assert.equal(releaseState({ ...installed, hasUpdate: undefined }), 'unknown');
});

test('success notices only apply to a recent update of the currently running version', () => {
  assert.equal(successNoticeRemaining(oldJob, installed.currentVersion, 1001), 0);
  assert.equal(successNoticeRemaining(oldJob, oldJob.targetVersion, 1001), 599999);
  assert.equal(successNoticeRemaining(oldJob, oldJob.targetVersion, 601000), 0);
  assert.equal(successNoticeRemaining({ ...oldJob, updatedAt: undefined }, oldJob.targetVersion, 1001), 0);
});

test('a pending success from a replaced installation can be forgotten without interrupting a restart', () => {
  assert.equal(supersededUpdate(oldJob, installed.currentVersion), true);
  assert.equal(supersededUpdate(oldJob, oldJob.previousVersion), false);
  assert.equal(supersededUpdate(oldJob, oldJob.targetVersion), false);
  assert.equal(supersededUpdate(oldJob, undefined), false);
  for (const state of ['installing', 'failed', 'recovery_required', 'rolled_back']) {
    assert.equal(supersededUpdate({ ...oldJob, state }, installed.currentVersion), false);
  }
});
