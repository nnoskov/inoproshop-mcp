/**
 * ST source export for --export-root.
 *
 * The IDE project is only read through the existing get_all_pou_code script.
 * All files are written by Node.js inside <export-root>/<project-name>/:
 *   - one .st file per source object, mirroring the project object tree;
 *   - a .graphical.json sidecar when the object has a native graphical body;
 *   - _export-manifest.json mapping object paths to files and source coverage.
 */

import * as fs from 'fs';
import * as path from 'path';
import { workspacePath } from './policy';

export interface ExportSourceEntry {
  path: string;
  type?: string;
  declaration?: string;
  implementation?: string;
  implementationKind?: string;
  coverage?: { complete?: boolean; reason?: string; [key: string]: unknown };
  graphical?: unknown;
  hash?: string;
  [key: string]: unknown;
}

export interface ExportedObjectRecord {
  path: string;
  type: string | null;
  file: string;
  graphicalFile: string | null;
  implementationKind: string | null;
  coverage: ExportSourceEntry['coverage'] | null;
  hash: string | null;
}

export interface ExportManifest {
  schemaVersion: 1;
  projectName: string;
  projectFile: string;
  exportedAt: string;
  sourceScope: 'current_ide_memory';
  objects: ExportedObjectRecord[];
  summary: {
    objects: number;
    files: number;
    incomplete: string[];
    graphical: string[];
  };
}

export interface ExportSummary {
  projectName: string;
  exportDirectory: string;
  manifestPath: string;
  objects: number;
  files: string[];
  graphicalFiles: string[];
  incomplete: Array<{ path: string; reason: string }>;
  removed: string[];
  warnings: string[];
}

const WINDOWS_RESERVED = /^(?:con|prn|aux|nul|com[1-9]|lpt[1-9])(?:\..*)?$/i;
const MANIFEST_NAME = '_export-manifest.json';

/** Make one path component safe for Windows and for traversal-free joins. */
export function safeExportSegment(input: string): string {
  let value = String(input ?? '')
    .replace(/[\u0000-\u001f<>:"/\\|?*]/g, '_')
    .replace(/[ .]+$/g, '');
  if (value === '' || value === '.' || value === '..') value = '_';
  if (WINDOWS_RESERVED.test(value)) value = '_' + value;
  return value;
}

/** Folder name for a project: project file basename without .project. */
export function projectNameFromPath(projectFilePath: string): string {
  const base = path.basename(projectFilePath);
  const raw = base.toLowerCase().endsWith('.project')
    ? base.slice(0, -'.project'.length)
    : base;
  const trimmed = raw.trim();
  return trimmed ? safeExportSegment(trimmed) : 'project';
}

/** Parse the framed JSON output of the get_all_pou_code Python script. */
export function parseAllPouCodeOutput(output: string): ExportSourceEntry[] {
  const startMarker = '### ALL_POU_CODE_START ###';
  const endMarker = '### ALL_POU_CODE_END ###';
  const start = output.indexOf(startMarker);
  const end = output.lastIndexOf(endMarker);
  if (start < 0 || end <= start) throw new Error('Could not parse POU code output.');
  let parsed: unknown;
  try {
    parsed = JSON.parse(output.slice(start + startMarker.length, end).trim());
  } catch {
    throw new Error('Failed to parse POU code JSON.');
  }
  if (!Array.isArray(parsed)) throw new Error('POU code output is not an array.');
  if (!parsed.every((item) => item && typeof item === 'object' && typeof (item as any).path === 'string')) {
    throw new Error('POU code output contains an invalid source entry.');
  }
  return parsed as ExportSourceEntry[];
}

function objectSegments(objectPath: string): string[] {
  const parts = String(objectPath).replace(/\\/g, '/').split('/').filter((part) => part.length > 0);
  return (parts.length ? parts : ['unnamed']).map(safeExportSegment);
}

function hasGraphical(entry: ExportSourceEntry): boolean {
  return entry.graphical !== undefined && entry.graphical !== null;
}

function commentSafe(value: unknown): string {
  return String(value ?? '').replace(/\r?\n/g, ' ').replace(/\*\)/g, '* )');
}

function renderSt(entry: ExportSourceEntry, projectName: string, graphicalFile: string | null): string {
  const coverage = entry.coverage;
  const complete = coverage?.complete === true;
  const lines = [
    '(* ------------------------------------------------------------------',
    '   InoProShop MCP ST export',
    `   Project: ${commentSafe(projectName)}`,
    `   Object: ${commentSafe(entry.path)}`,
    `   Type: ${commentSafe(entry.type ?? 'unknown')}`,
    `   Implementation: ${commentSafe(entry.implementationKind ?? 'unknown')}`,
    `   Coverage complete: ${complete ? 'true' : 'false'}`,
    '   ------------------------------------------------------------------ *)',
  ];
  if (!complete) {
    const reason = coverage?.reason ? ': ' + commentSafe(coverage.reason) : '';
    lines.push(`(* WARNING: source coverage is incomplete${reason} *)`);
  }
  if (graphicalFile) {
    lines.push(`(* Graphical/native implementation: see ${commentSafe(graphicalFile)} *)`);
  }
  const declaration = typeof entry.declaration === 'string' ? entry.declaration : '';
  const implementation = typeof entry.implementation === 'string' ? entry.implementation : '';
  if (declaration.trim()) lines.push('', '(* ----- Declaration ----- *)', declaration);
  if (implementation.trim()) lines.push('', '(* ----- Implementation ----- *)', implementation);
  if (!declaration.trim() && !implementation.trim()) {
    lines.push('', '(* No textual ST declaration or implementation was returned for this object. *)');
  }
  return lines.join('\n') + '\n';
}

function isOutside(base: string, candidate: string): boolean {
  const relative = path.relative(base, candidate);
  return relative === '..' || relative.startsWith('..' + path.sep) || path.isAbsolute(relative);
}

function assertInside(base: string, candidate: string): void {
  if (isOutside(base, candidate)) throw new Error('Refusing to write outside the export directory.');
}

/** Create one directory at a time, checking every existing ancestor for links. */
function ensureDirectoryInside(base: string, destination: string): void {
  assertInside(base, destination);
  if (!fs.existsSync(destination)) {
    const parent = path.dirname(destination);
    if (parent === destination) throw new Error('Cannot create export directory.');
    ensureDirectoryInside(base, parent);
    fs.mkdirSync(destination);
  }
  const real = fs.realpathSync(destination);
  assertInside(base, real);
  if (!fs.statSync(destination).isDirectory()) {
    throw new Error(`Export path is not a directory: ${destination}`);
  }
}

function writeFileInside(base: string, relativePath: string, content: string): string {
  const target = path.resolve(base, relativePath);
  assertInside(base, target);
  ensureDirectoryInside(base, path.dirname(target));
  try {
    if (fs.lstatSync(target).isSymbolicLink()) {
      throw new Error(`Refusing to write through a symbolic link: ${target}`);
    }
  } catch (error) {
    if ((error as NodeJS.ErrnoException).code !== 'ENOENT') throw error;
  }
  fs.writeFileSync(target, content, 'utf8');
  return target;
}

function pruneEmptyParents(base: string, start: string): void {
  let current = start;
  while (current !== base && !isOutside(base, current)) {
    try {
      if (!fs.statSync(current).isDirectory()) return;
      if (fs.readdirSync(current).length > 0) return;
      fs.rmdirSync(current);
    } catch {
      return;
    }
    current = path.dirname(current);
  }
}

function relativeInside(base: string, candidate: string): string {
  assertInside(base, candidate);
  return path.relative(base, candidate).replace(/\\/g, '/');
}

function previousManifestFiles(exportDir: string): string[] {
  const manifestPath = path.join(exportDir, MANIFEST_NAME);
  if (!fs.existsSync(manifestPath)) return [];
  try {
    const previous = JSON.parse(fs.readFileSync(manifestPath, 'utf8')) as Partial<ExportManifest>;
    if (!previous || !Array.isArray(previous.objects)) return [];
    const files: string[] = [];
    for (const record of previous.objects) {
      if (!record || typeof record !== 'object') continue;
      for (const value of [record.file, record.graphicalFile]) {
        if (typeof value !== 'string' || !value) continue;
        if (!/\.st$/i.test(value) && !/\.graphical\.json$/i.test(value)) continue;
        const candidate = path.resolve(exportDir, value);
        if (isOutside(exportDir, candidate)) continue;
        files.push(relativeInside(exportDir, candidate));
      }
    }
    return files;
  } catch {
    // A corrupt or manually edited manifest must not delete unknown files.
    return [];
  }
}

/**
 * Write all source entries into <exportRoot>/<projectName>/.
 * Existing files from the previous export of the same project are replaced;
 * stale files listed by its manifest are removed after the new manifest is written.
 */
export function exportProjectSources(options: {
  exportRoot: string;
  projectFilePath: string;
  entries: ExportSourceEntry[];
  exportedAt?: string;
}): ExportSummary {
  if (!options || typeof options.exportRoot !== 'string' || !options.exportRoot.trim()) {
    throw new Error('--export-root directory is not configured.');
  }
  if (!Array.isArray(options.entries)) throw new Error('Invalid source entries.');

  const projectName = projectNameFromPath(options.projectFilePath);
  fs.mkdirSync(options.exportRoot, { recursive: true });
  const rootReal = fs.realpathSync(options.exportRoot);
  const exportDir = workspacePath(projectName, rootReal);
  fs.mkdirSync(exportDir, { recursive: true });
  if (!fs.statSync(exportDir).isDirectory()) {
    throw new Error(`Export target is not a directory: ${exportDir}`);
  }
  assertInside(rootReal, fs.realpathSync(exportDir));

  const previousFiles = previousManifestFiles(exportDir);

  // Reserve every project-tree directory so an object file cannot collide with
  // another object's directory on a case-insensitive filesystem.
  const reservedDirs = new Set<string>();
  for (const entry of options.entries) {
    const segments = objectSegments(entry.path);
    for (let index = 1; index < segments.length; index++) {
      reservedDirs.add(segments.slice(0, index).join('/').toLowerCase());
    }
  }
  const usedFiles = new Set<string>();
  const uniqueFile = (segments: string[], suffix: string): string => {
    let counter = 1;
    let relativePath = '';
    do {
      const leaf = counter === 1
        ? segments[segments.length - 1]
        : `${segments[segments.length - 1]}_${counter}`;
      relativePath = [...segments.slice(0, -1), leaf].join('/') + suffix;
      counter++;
    } while (usedFiles.has(relativePath.toLowerCase()) || reservedDirs.has(relativePath.toLowerCase()));
    usedFiles.add(relativePath.toLowerCase());
    return relativePath;
  };

  const records: ExportedObjectRecord[] = [];
  const files: string[] = [];
  const graphicalFiles: string[] = [];
  const incomplete: Array<{ path: string; reason: string }> = [];
  const warnings: string[] = [];
  const exportedAt = options.exportedAt ?? new Date().toISOString();

  for (const entry of options.entries) {
    if (!entry || typeof entry.path !== 'string' || !entry.path.trim()) {
      throw new Error('Source entry has no object path.');
    }
    const segments = objectSegments(entry.path);
    const file = uniqueFile(segments, '.st');
    const graphicalFile = hasGraphical(entry) ? uniqueFile(segments, '.graphical.json') : null;

    writeFileInside(exportDir, file, renderSt(entry, projectName, graphicalFile));
    files.push(file);
    if (graphicalFile) {
      writeFileInside(exportDir, graphicalFile, JSON.stringify(entry.graphical, null, 2) + '\n');
      files.push(graphicalFile);
      graphicalFiles.push(graphicalFile);
    }

    const complete = entry.coverage?.complete === true;
    if (!complete) {
      const reason = entry.coverage?.reason ? String(entry.coverage.reason) : 'coverage not reported complete';
      incomplete.push({ path: entry.path, reason });
    }
    records.push({
      path: entry.path,
      type: typeof entry.type === 'string' ? entry.type : null,
      file,
      graphicalFile,
      implementationKind: typeof entry.implementationKind === 'string' ? entry.implementationKind : null,
      coverage: entry.coverage ?? null,
      hash: typeof entry.hash === 'string' ? entry.hash : null,
    });
  }

  const manifest: ExportManifest = {
    schemaVersion: 1,
    projectName,
    projectFile: options.projectFilePath,
    exportedAt,
    sourceScope: 'current_ide_memory',
    objects: records,
    summary: {
      objects: records.length,
      files: files.length,
      incomplete: incomplete.map((item) => item.path),
      graphical: records.filter((record) => record.graphicalFile).map((record) => record.path),
    },
  };
  const manifestPath = writeFileInside(exportDir, MANIFEST_NAME, JSON.stringify(manifest, null, 2) + '\n');

  const currentFiles = new Set(files.map((file) => file.toLowerCase()));
  const removed: string[] = [];
  for (const oldFile of new Set(previousFiles)) {
    if (oldFile.toLowerCase() === MANIFEST_NAME.toLowerCase()) continue;
    if (currentFiles.has(oldFile.toLowerCase())) continue;
    const absolute = path.resolve(exportDir, oldFile);
    try {
      assertInside(exportDir, absolute);
      const stat = fs.lstatSync(absolute);
      if (!stat.isFile() || stat.isSymbolicLink()) continue;
      const realParent = fs.realpathSync(path.dirname(absolute));
      assertInside(exportDir, realParent);
      fs.unlinkSync(absolute);
      removed.push(oldFile);
      pruneEmptyParents(exportDir, path.dirname(absolute));
    } catch (error) {
      if ((error as NodeJS.ErrnoException).code === 'ENOENT') continue;
      warnings.push(`Could not remove stale file ${oldFile}: ${error instanceof Error ? error.message : String(error)}`);
    }
  }

  return {
    projectName,
    exportDirectory: exportDir,
    manifestPath,
    objects: records.length,
    files,
    graphicalFiles,
    incomplete,
    removed,
    warnings,
  };
}
