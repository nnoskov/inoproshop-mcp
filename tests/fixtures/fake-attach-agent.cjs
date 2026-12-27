#!/usr/bin/env node
/*
 * Test double for InoProShopAttachAgent.exe. It never opens an IDE or UI.
 * Behaviour is selected by <sessionDir>/fake-agent-behavior.json:
 *   success (default) | fail | result-only | silent | hang
 * The fake watcher handshake uses the parent process PID so attach() sees a
 * genuinely live process while the test server or test runner is running.
 */
'use strict';
const fs = require('fs');
const path = require('path');

function arg(name) {
  const i = process.argv.indexOf(name);
  return i >= 0 ? process.argv[i + 1] : undefined;
}
function readJson(file) {
  try { return JSON.parse(fs.readFileSync(file, 'utf8')); } catch { return null; }
}
function writeAtomic(file, value) {
  const tmp = file + '.tmp-' + process.pid;
  fs.writeFileSync(tmp, JSON.stringify(value, null, 2), 'utf8');
  try { fs.renameSync(tmp, file); } catch { try { fs.rmSync(file, {force: true}); } catch {} fs.renameSync(tmp, file); }
}

const sessionDir = arg('--session-dir');
if (!sessionDir) process.exit(2);
const request = readJson(path.join(sessionDir, 'auto-attach.request.json'));
if (!request) process.exit(3);
const attachment = readJson(path.join(sessionDir, 'attachment.json'));
const behavior = readJson(path.join(sessionDir, 'fake-agent-behavior.json')) || {mode: 'success'};
fs.writeFileSync(path.join(sessionDir, 'fake-agent-args.json'), JSON.stringify({args: process.argv.slice(2), ppid: process.ppid, pid: process.pid}, null, 2));
const startedAt = Date.now();
if (behavior.mode === 'silent') process.exit(0);
if (behavior.mode === 'hang') {
  setTimeout(() => process.exit(0), Number(behavior.ms) || 60000);
  return;
}
const result = {
  protocol: 1,
  requestId: request.requestId,
  status: behavior.mode === 'fail' ? 'failed' : 'attached',
  code: behavior.mode === 'fail' ? (behavior.code || 'elevation_required') : 'attached',
  message: behavior.mode === 'fail' ? (behavior.message || 'fake agent failure') : 'fake agent attached',
  agentPid: process.pid,
  targetPid: process.ppid,
  elevated: false,
  startedAt,
  finishedAt: Date.now(),
  durationMs: Date.now() - startedAt,
};
if (behavior.mode !== 'fail' && behavior.mode !== 'result-only' && attachment) {
  const pid = process.ppid;
  writeAtomic(path.join(sessionDir, 'session.json'), {...attachment, pid, attached: true, startedAt});
  writeAtomic(path.join(sessionDir, 'ready.signal'), {pid, version: attachment.version, sessionToken: attachment.token});
}
writeAtomic(path.join(sessionDir, 'auto-attach.result.json'), result);
fs.rmSync(path.join(sessionDir, 'auto-attach.request.json'), {force: true});
