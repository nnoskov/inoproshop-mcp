import { afterEach, describe, expect, it } from 'vitest';
import * as fs from 'fs';
import * as os from 'os';
import * as path from 'path';
import { cleanupStaleSessions } from '../src/session-cleanup';

const roots: string[] = [];
const DEAD_PID = 2147483646;
const session = (ch: string) => ch.repeat(24);

function root(): string {
  const dir = fs.mkdtempSync(path.join(os.tmpdir(), 'mcp-session-cleanup-'));
  roots.push(dir);
  return dir;
}

function sessionDir(base: string, id: string, ownerPid?: number): void {
  const dir = path.join(base, id);
  fs.mkdirSync(dir, { recursive: true });
  fs.writeFileSync(path.join(dir, 'attachment.json'), '{}');
  if (ownerPid !== undefined) {
    fs.writeFileSync(path.join(base, id + '.owner.json'), JSON.stringify({ pid: ownerPid, token: 'fixture' }));
  }
}

afterEach(() => {
  for (const dir of roots.splice(0)) fs.rmSync(dir, { recursive: true, force: true });
});

describe('startup cleanup of previous MCP sessions', () => {
  it('removes dead/ownerless sessions and stale archives while preserving live sessions', () => {
    const base = root();
    const live = session('a');
    const dead = session('b');
    const ownerless = session('c');
    const archive = dead + '.stale-20261219-1411';
    sessionDir(base, live, process.pid);
    sessionDir(base, dead, DEAD_PID);
    sessionDir(base, ownerless);
    fs.mkdirSync(path.join(base, archive), { recursive: true });
    fs.writeFileSync(path.join(base, archive, 'old.json'), '{}');
    fs.mkdirSync(path.join(base, 'unrelated'));

    const result = cleanupStaleSessions(base);

    expect(result.removedSessions.sort()).toEqual([dead, ownerless].sort());
    expect(result.removedArchives).toEqual([archive]);
    expect(result.preservedLive).toEqual([{ sessionId: live, ownerPid: process.pid }]);
    expect(result.failures).toEqual([]);
    expect(fs.existsSync(path.join(base, live, 'attachment.json'))).toBe(true);
    expect(fs.existsSync(path.join(base, live + '.owner.json'))).toBe(true);
    expect(fs.existsSync(path.join(base, dead))).toBe(false);
    expect(fs.existsSync(path.join(base, dead + '.owner.json'))).toBe(false);
    expect(fs.existsSync(path.join(base, ownerless))).toBe(false);
    expect(fs.existsSync(path.join(base, archive))).toBe(false);
    expect(fs.existsSync(path.join(base, 'unrelated'))).toBe(true);
  });

  it('removes orphaned/dead owner locks but keeps a live lock', () => {
    const base = root();
    const deadLock = session('d');
    const liveLock = session('e');
    const malformedLock = session('f');
    fs.writeFileSync(path.join(base, deadLock + '.owner.json'), JSON.stringify({ pid: DEAD_PID, token: 'x' }));
    fs.writeFileSync(path.join(base, liveLock + '.owner.json'), JSON.stringify({ pid: process.pid, token: 'x' }));
    fs.writeFileSync(path.join(base, malformedLock + '.owner.json'), 'not json');

    const result = cleanupStaleSessions(base);

    expect(result.removedOwnerLocks.sort()).toEqual([deadLock + '.owner.json', malformedLock + '.owner.json'].sort());
    expect(result.preservedLive).toEqual([]);
    expect(fs.existsSync(path.join(base, deadLock + '.owner.json'))).toBe(false);
    expect(fs.existsSync(path.join(base, liveLock + '.owner.json'))).toBe(true);
    expect(fs.existsSync(path.join(base, malformedLock + '.owner.json'))).toBe(false);
  });

  it('is a no-op when the session root does not exist', () => {
    const base = path.join(root(), 'missing');
    const result = cleanupStaleSessions(base);
    expect(result.removedSessions).toEqual([]);
    expect(result.removedArchives).toEqual([]);
    expect(result.removedOwnerLocks).toEqual([]);
    expect(result.preservedLive).toEqual([]);
    expect(result.failures).toEqual([]);
  });
});
