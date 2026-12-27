import * as fs from 'fs';
import * as path from 'path';
import { sessionRootDir } from './session-root';

const SESSION_ID = /^[a-f0-9]{24}$/;
const OWNER_LOCK_SUFFIX = '.owner.json';
const STALE_ARCHIVE = /^[a-f0-9]{24}\./;

export interface SessionCleanupResult {
  root: string;
  /** Previous session directories removed on this startup. */
  removedSessions: string[];
  /** Previous stale/archive directories removed on this startup. */
  removedArchives: string[];
  /** Leftover owner lock files removed on this startup. */
  removedOwnerLocks: string[];
  /** Sessions owned by a live process; never touched. */
  preservedLive: Array<{ sessionId: string; ownerPid: number }>;
  /** Cleanup failures, reported instead of failing server startup. */
  failures: Array<{ path: string; error: string }>;
}

function processAlive(pid: unknown): boolean {
  if (!Number.isInteger(pid) || Number(pid) <= 0) return false;
  try {
    process.kill(Number(pid), 0);
    return true;
  } catch (error: unknown) {
    return (error as NodeJS.ErrnoException).code === 'EPERM';
  }
}

function readOwnerPid(lockPath: string): number | null {
  try {
    const parsed = JSON.parse(fs.readFileSync(lockPath, 'utf8')) as { pid?: unknown };
    return Number.isInteger(parsed.pid) ? Number(parsed.pid) : null;
  } catch {
    return null;
  }
}

/**
 * Remove previous MCP session state during server startup.
 *
 * A session directory is removed together with its owner lock only when no live
 * MCP server owns it. Live owners are preserved so a second running server (in
 * another workspace) is never disrupted and the single-owner exclusion stays
 * intact. Stale archives and orphaned owner locks are always removed.
 */
export function cleanupStaleSessions(root: string = sessionRootDir()): SessionCleanupResult {
  const result: SessionCleanupResult = {
    root,
    removedSessions: [],
    removedArchives: [],
    removedOwnerLocks: [],
    preservedLive: [],
    failures: [],
  };
  if (!fs.existsSync(root)) return result;

  let entries: string[];
  try {
    entries = fs.readdirSync(root);
  } catch (error: unknown) {
    result.failures.push({ path: root, error: String(error) });
    return result;
  }

  const remove = (target: string, recursive: boolean, category: 'session' | 'archive' | 'lock', name: string): void => {
    try {
      fs.rmSync(target, { recursive, force: true });
      if (category === 'session') result.removedSessions.push(name);
      else if (category === 'archive') result.removedArchives.push(name);
      else result.removedOwnerLocks.push(name);
    } catch (error: unknown) {
      result.failures.push({ path: target, error: String(error) });
    }
  };

  for (const name of entries) {
    const full = path.join(root, name);
    let stat: fs.Stats;
    try {
      stat = fs.lstatSync(full);
    } catch {
      continue;
    }
    // Never follow or delete symlinks created by something else.
    if (stat.isSymbolicLink() || !stat.isDirectory()) continue;

    if (SESSION_ID.test(name)) {
      const lockPath = path.join(root, name + OWNER_LOCK_SUFFIX);
      const ownerPid = readOwnerPid(lockPath);
      if (ownerPid !== null && processAlive(ownerPid)) {
        result.preservedLive.push({ sessionId: name, ownerPid });
        continue;
      }
      remove(full, true, 'session', name);
      try {
        fs.rmSync(lockPath, { force: true });
      } catch (error: unknown) {
        result.failures.push({ path: lockPath, error: String(error) });
      }
      continue;
    }

    if (STALE_ARCHIVE.test(name)) {
      remove(full, true, 'archive', name);
    }
  }

  // Remove locks that no longer belong to a live MCP server (or whose session
  // was just deleted above). A live PID is kept even if its directory is
  // momentarily absent during another server's claim/startup.
  let files: string[];
  try {
    files = fs.readdirSync(root);
  } catch (error: unknown) {
    result.failures.push({ path: root, error: String(error) });
    return result;
  }
  for (const name of files) {
    if (!name.endsWith(OWNER_LOCK_SUFFIX)) continue;
    const sessionId = name.slice(0, -OWNER_LOCK_SUFFIX.length);
    if (!SESSION_ID.test(sessionId)) continue;
    const full = path.join(root, name);
    let stat: fs.Stats;
    try {
      stat = fs.lstatSync(full);
    } catch {
      continue;
    }
    if (stat.isSymbolicLink() || !stat.isFile()) continue;
    if (result.preservedLive.some((entry) => entry.sessionId === sessionId)) continue;
    const ownerPid = readOwnerPid(full);
    if (ownerPid !== null && processAlive(ownerPid)) continue;
    remove(full, false, 'lock', name);
  }

  return result;
}
