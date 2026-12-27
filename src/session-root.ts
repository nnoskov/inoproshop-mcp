import * as os from 'os';
import * as path from 'path';

/**
 * Root directory for watcher/attachment IPC state.
 *
 * The environment override is intended for tests and isolated deployments; the
 * default keeps the established per-user temp location.
 */
export function sessionRootDir(): string {
  const override = process.env.INOPROSHOP_MCP_SESSION_ROOT;
  return override && override.trim()
    ? path.resolve(override.trim())
    : path.join(os.tmpdir(), 'inoproshop-mcp-v1');
}
