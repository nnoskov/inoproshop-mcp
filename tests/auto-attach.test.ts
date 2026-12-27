import {afterEach, describe, expect, it} from 'vitest';
import * as fs from 'fs';
import * as os from 'os';
import * as path from 'path';
import {CodesysLauncher} from '../src/launcher';
import {
  AUTO_ATTACH_CLAIM_FILE,
  AUTO_ATTACH_PROTOCOL,
  AUTO_ATTACH_REQUEST_FILE,
  autoAttachDir,
  autoAttachHeartbeatPath,
  readResidentAgent,
  runAutoAttach,
  writeAutoAttachRequest,
  type AutoAttachRequest,
} from '../src/auto-attach';

const FIXTURE = path.resolve('tests/fixtures/fake-attach-agent.cjs');
const launchers: CodesysLauncher[] = [];
const roots: string[] = [];
const oldSessionRoot = process.env.INOPROSHOP_MCP_SESSION_ROOT;

afterEach(() => {
  for (const launcher of launchers.splice(0)) launcher.detach();
  for (const root of roots.splice(0)) {
    try { fs.rmSync(root, {recursive: true, force: true}); } catch { /* child may still be exiting */ }
  }
  if (oldSessionRoot === undefined) delete process.env.INOPROSHOP_MCP_SESSION_ROOT;
  else process.env.INOPROSHOP_MCP_SESSION_ROOT = oldSessionRoot;
});

function setup(overrides: Record<string, unknown> = {}) {
  const base = fs.mkdtempSync(path.join(os.tmpdir(), 'mcp-auto-attach-'));
  roots.push(base);
  const workspace = path.join(base, 'ws');
  fs.mkdirSync(workspace);
  const project = path.join(workspace, '中文 проект.project');
  fs.writeFileSync(project, 'unchanged');
  const sessionRoot = path.join(base, 'sessions');
  fs.mkdirSync(sessionRoot);
  process.env.INOPROSHOP_MCP_SESSION_ROOT = sessionRoot;
  const config = {
    codesysPath: process.execPath,
    profileName: 'TEST-AUTO-' + path.basename(base),
    workspaceDir: workspace,
    timeoutMs: 100,
    autoAttach: true,
    attachAgentPath: FIXTURE,
    autoAttachTimeoutMs: 300,
    ...overrides,
  };
  const launcher = new CodesysLauncher(config);
  launchers.push(launcher);
  return {base, workspace, project, sessionRoot, config, launcher, ipc: launcher.getStatus().ipcDir!};
}

function behavior(ipc: string, mode: string, extra: Record<string, unknown> = {}) {
  fs.mkdirSync(ipc, {recursive: true});
  fs.writeFileSync(path.join(ipc, 'fake-agent-behavior.json'), JSON.stringify({mode, ...extra}), 'utf8');
}

function requestFor(ipc: string, sessionId: string, project: string, timeoutMs = 300): AutoAttachRequest {
  const now = Date.now();
  return {
    protocol: AUTO_ATTACH_PROTOCOL,
    requestId: '00000000-0000-4000-8000-' + Date.now().toString().padStart(12, '0').slice(-12),
    sessionId,
    ipcDir: ipc,
    projectFilePath: path.resolve(project),
    codesysPath: path.resolve(process.execPath),
    profileName: 'TEST-RESIDENT',
    scriptPath: path.join(ipc, 'attach-watcher.py'),
    createdAt: now,
    deadline: now + timeoutMs + 5000,
  };
}

function writeHeartbeat(sessionRoot: string, overrides: Record<string, unknown> = {}) {
  fs.mkdirSync(autoAttachDir(sessionRoot), {recursive: true});
  fs.writeFileSync(autoAttachHeartbeatPath(sessionRoot), JSON.stringify({
    protocol: AUTO_ATTACH_PROTOCOL,
    version: '1.0.0',
    pid: process.pid,
    startedAt: Date.now(),
    heartbeatAt: Date.now(),
    sessionRoot,
    elevated: true,
    ...overrides,
  }), 'utf8');
}

describe('zero-click auto-attach coordination', () => {
  it('prepares a verified bootstrap and connects when the one-shot agent reports attached', async () => {
    const x = setup();
    const prepared = await x.launcher.prepareExisting(x.project);
    expect(prepared.reused).toBe(false);
    expect(prepared.autoAttach).toMatchObject({status: 'attached', code: 'attached', mode: 'oneshot'});
    expect(fs.readFileSync(x.project, 'utf8')).toBe('unchanged');
    const args = JSON.parse(fs.readFileSync(path.join(x.ipc, 'fake-agent-args.json'), 'utf8')).args as string[];
    expect(args).toEqual(expect.arrayContaining(['handle', '--session-root', x.sessionRoot, '--session-dir', x.ipc, '--timeout', '300']));
    expect(fs.existsSync(path.join(x.ipc, AUTO_ATTACH_REQUEST_FILE))).toBe(false);
    expect(fs.existsSync(path.join(x.ipc, 'auto-attach.result.json'))).toBe(true);
    await x.launcher.attach();
    expect(x.launcher.getStatus()).toMatchObject({state: 'ready', pid: process.pid, sessionId: prepared.sessionId});
  });

  it('reports an agent failure without claiming a connection and permits a later retry', async () => {
    const x = setup();
    behavior(x.ipc, 'fail', {code: 'elevation_required', message: 'run as administrator'});
    const failed = await x.launcher.prepareExisting(x.project);
    expect(failed.autoAttach).toMatchObject({status: 'failed', code: 'elevation_required', mode: 'oneshot'});
    expect(failed.autoAttach?.message).toContain('administrator');
    expect(fs.existsSync(path.join(x.ipc, 'session.json'))).toBe(false);
    await expect(x.launcher.attach()).rejects.toThrow('not ready');
    fs.writeFileSync(path.join(x.ipc, 'fake-agent-behavior.json'), JSON.stringify({mode: 'success'}), 'utf8');
    const retried = await x.launcher.prepareExisting(x.project);
    expect(retried.reused).toBe(true);
    expect(retried.autoAttach).toMatchObject({status: 'attached', code: 'attached'});
    await x.launcher.attach();
    expect(x.launcher.getStatus().state).toBe('ready');
  });

  it('does not mistakenly report success when the agent writes a result but no watcher handshake exists', async () => {
    const x = setup({autoAttachTimeoutMs: 250});
    behavior(x.ipc, 'result-only');
    const prepared = await x.launcher.prepareExisting(x.project);
    expect(prepared.autoAttach).toMatchObject({status: 'failed', code: 'ready_not_observed'});
    expect(prepared.autoAttach?.message).toContain('readiness was not observed');
    expect(fs.existsSync(path.join(x.ipc, 'ready.signal'))).toBe(false);
    await expect(x.launcher.attach()).rejects.toThrow('not ready');
  });

  it('reports missing agent, early exit and a busy session truthfully', async () => {
    const missing = setup({attachAgentPath: path.join(os.tmpdir(), 'definitely-missing-attach-agent.exe')});
    const missingResult = await missing.launcher.prepareExisting(missing.project);
    expect(missingResult.autoAttach).toMatchObject({status: 'failed', code: 'agent_not_found', mode: 'none'});
    expect(fs.existsSync(path.join(missing.ipc, AUTO_ATTACH_REQUEST_FILE))).toBe(false);

    const silent = setup();
    behavior(silent.ipc, 'silent');
    const exited = await silent.launcher.prepareExisting(silent.project);
    expect(exited.autoAttach).toMatchObject({status: 'failed', code: 'agent_exited', mode: 'oneshot'});

    const busy = setup();
    await busy.launcher.prepareAttachment(busy.project);
    fs.writeFileSync(path.join(busy.ipc, AUTO_ATTACH_CLAIM_FILE), 'active', 'utf8');
    const busyResult = await busy.launcher.prepareExisting(busy.project);
    expect(busyResult.autoAttach).toMatchObject({status: 'failed', code: 'agent_busy'});
    expect(fs.readFileSync(busy.project, 'utf8')).toBe('unchanged');
  });

  it('times out an unresponsive one-shot agent using the configured grace period', async () => {
    const x = setup({autoAttach: false});
    const prepared = await x.launcher.prepareAttachment(x.project);
    behavior(x.ipc, 'hang', {ms: 900});
    const request = requestFor(x.ipc, prepared.sessionId, x.project, 100);
    const outcome = await runAutoAttach({
      sessionRoot: x.sessionRoot,
      ipcDir: x.ipc,
      request,
      agentPath: FIXTURE,
      timeoutMs: 100,
      resultGraceMs: 150,
    });
    expect(outcome).toMatchObject({mode: 'oneshot', status: 'failed', code: 'agent_timeout', requestId: request.requestId});
    expect(outcome.message).toContain('100 ms');
  });

  it('uses a fresh resident heartbeat without spawning another agent', async () => {
    const x = setup({autoAttach: false});
    const prepared = await x.launcher.prepareAttachment(x.project);
    writeHeartbeat(x.sessionRoot);
    expect(readResidentAgent(x.sessionRoot)).toMatchObject({state: 'ready', pid: process.pid});
    const request = requestFor(x.ipc, prepared.sessionId, x.project, 80);
    const outcome = await runAutoAttach({
      sessionRoot: x.sessionRoot,
      ipcDir: x.ipc,
      request,
      agentPath: path.join(os.tmpdir(), 'not-used-here.exe'),
      timeoutMs: 80,
      resultGraceMs: 120,
    });
    expect(outcome).toMatchObject({mode: 'resident', status: 'failed', code: 'agent_timeout'});
    expect(outcome.message).toContain('Resident attach agent');
    expect(fs.existsSync(path.join(x.ipc, 'fake-agent-args.json'))).toBe(false);
    expect(fs.existsSync(path.join(x.ipc, AUTO_ATTACH_REQUEST_FILE))).toBe(true);
  });

  it('ignores stale, dead, wrong-root and incompatible resident heartbeats', () => {
    const x = setup();
    writeHeartbeat(x.sessionRoot, {pid: 0});
    expect(readResidentAgent(x.sessionRoot).state).toBe('stale');
    writeHeartbeat(x.sessionRoot, {heartbeatAt: Date.now() - 60_000});
    expect(readResidentAgent(x.sessionRoot).state).toBe('stale');
    writeHeartbeat(x.sessionRoot, {protocol: 2});
    expect(readResidentAgent(x.sessionRoot).state).toBe('stale');
    writeHeartbeat(x.sessionRoot, {sessionRoot: path.join(x.base, 'other-root')});
    expect(readResidentAgent(x.sessionRoot).state).toBe('stale');
    fs.rmSync(autoAttachHeartbeatPath(x.sessionRoot), {force: true});
    expect(readResidentAgent(x.sessionRoot).state).toBe('absent');
    writeHeartbeat(x.sessionRoot);
    expect(readResidentAgent(x.sessionRoot, Date.now() + 11_000).state).toBe('stale');
  });

  it('does not overwrite a recent claim when writing a new request', () => {
    const x = setup({autoAttach: false});
    const request = requestFor(x.ipc, 'a'.repeat(24), x.project, 5000);
    fs.mkdirSync(x.ipc, {recursive: true});
    fs.writeFileSync(path.join(x.ipc, AUTO_ATTACH_CLAIM_FILE), 'active', 'utf8');
    const write = writeAutoAttachRequest(x.ipc, request);
    expect(write).toMatchObject({ok: false, code: 'agent_busy'});
    expect(fs.existsSync(path.join(x.ipc, AUTO_ATTACH_REQUEST_FILE))).toBe(false);
  });
});
