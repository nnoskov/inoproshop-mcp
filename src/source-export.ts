/**
 * Host-side source export: parse the read-only IDE script output and write the
 * same ST tree layout that the Source/08.01.PLC.Source.ST snapshots use.
 *
 * The IDE never writes files here. The host validates the output directory and
 * writes only UTF-8 text plus native XML returned by InoProShop.
 */
import * as fs from 'fs';
import * as path from 'path';

export const SOURCE_EXPORT_START = '### SOURCE_EXPORT_START ###';
export const SOURCE_EXPORT_END = '### SOURCE_EXPORT_END ###';

export interface SourceExportCoverage {
  complete?: boolean;
  reason?: string;
  [key: string]: unknown;
}

export interface SourceExportEntry {
  path: string;
  name: string;
  type?: string;
  hasChildren?: boolean;
  executable?: boolean;
  declaration?: string;
  implementation?: string;
  implementationKind?: string;
  coverage?: SourceExportCoverage;
  nativeXml?: string;
  nativeEmpty?: boolean;
  nativeKind?: string | null;
  nativeNetworkCount?: number;
  nativeHash?: string;
  nativeBytes?: number;
}

export interface SourceExportPayload {
  projectFilePath?: string;
  applicationPath?: string;
  sourceScope?: string;
  projectSaved?: boolean;
  exportedAtUTC?: string;
  entries: SourceExportEntry[];
}

export interface SourceExportWriteOptions {
  overwrite?: boolean;
}

export interface SourceExportWriteResult {
  outputDirectory: string;
  files: number;
  created: number;
  overwritten: number;
  unchanged: number;
  objectCount: number;
  declarationFiles: number;
  implementationFiles: number;
  textualImplementations: number;
  emptyImplementations: number;
  nativeGraphicalObjects: number;
  nativeFiles: string[];
  emptyGraphicalObjects: number;
  declarationOnlyObjects: number;
  unverifiedNontextualObjects: number;
  incompleteCoverage: Array<{ path: string; reason: string }>;
  warnings: string[];
}

const RESERVED_WINDOWS_NAME = /^(con|prn|aux|nul|com[1-9]|lpt[1-9])(?:\..*)?$/i;

/** Keep names inside the output directory on every supported host. */
function safeSegment(value: string): string {
  let segment = String(value ?? '')
    .replace(/[<>:"/\\|?*\u0000-\u001f]/g, '_')
    .replace(/[. ]+$/g, '');
  if (!segment || segment === '.' || segment === '..') segment = '_';
  if (RESERVED_WINDOWS_NAME.test(segment)) segment = '_' + segment;
  return segment;
}

/** Normalize ST text to CRLF, preserving an empty file as zero bytes. */
export function toCrlfText(value: unknown): string {
  if (value === null || value === undefined) return '';
  let text = String(value);
  if (text.length === 0) return '';
  text = text.replace(/\r\n/g, '\n').replace(/\r/g, '\n');
  if (!text.endsWith('\n')) text += '\n';
  return text.replace(/\n/g, '\r\n');
}

/** Parse the marker-delimited JSON emitted by export_project_sources.py. */
export function parseSourceExportPayload(output: string): SourceExportPayload {
  const start = output.indexOf(SOURCE_EXPORT_START);
  const end = output.lastIndexOf(SOURCE_EXPORT_END);
  if (start < 0 || end <= start) throw new Error('Source export markers are missing from the IDE output.');
  const jsonText = output.slice(start + SOURCE_EXPORT_START.length, end).trim();
  let parsed: unknown;
  try {
    parsed = JSON.parse(jsonText);
  } catch (error) {
    throw new Error(`Source export JSON is invalid: ${error instanceof Error ? error.message : String(error)}`);
  }
  const payload = parsed as SourceExportPayload;
  if (!payload || !Array.isArray(payload.entries)) {
    throw new Error('Source export JSON does not contain an entries array.');
  }
  for (const entry of payload.entries) {
    if (!entry || typeof entry.path !== 'string' || typeof entry.name !== 'string') {
      throw new Error('Source export JSON contains an invalid entry.');
    }
  }
  return payload;
}

function describeGraphical(entry: SourceExportEntry): string {
  if (entry.nativeKind === 'SFC') return 'SFC (IecSfc) with LD/FBD action networks';
  if (entry.nativeKind === 'LD/FBD') {
    const count = Number(entry.nativeNetworkCount) || 0;
    return count > 0 ? `LD/FBD (${count} networks)` : 'LD/FBD';
  }
  return 'graphical';
}

function graphicalNote(entry: SourceExportEntry, nativeFile: string): string {
  const lines = [
    `(* Implementation in InoProShop is graphical: ${describeGraphical(entry)}.`,
    '   It is not ST and was not converted to ST.',
    `   See _native/${nativeFile} for the original native export. *)`,
  ];
  return lines.join('\r\n') + '\r\n';
}

function isTextual(entry: SourceExportEntry): boolean {
  return entry.implementationKind === 'textual' ||
    (!entry.implementationKind && typeof entry.implementation === 'string' && entry.implementation.length > 0);
}

/** Build and write a deterministic source tree. No IDE or project state is touched. */
export function writeSourceExport(
  payload: SourceExportPayload,
  outputDirectory: string,
  options: SourceExportWriteOptions = {},
): SourceExportWriteResult {
  const output = path.resolve(outputDirectory);
  const warnings: string[] = [];
  const files = new Map<string, Buffer>();
  const nativeFiles: string[] = [];
  const usedNativeNames = new Set<string>();
  const incompleteCoverage: Array<{ path: string; reason: string }> = [];
  let textualImplementations = 0;
  let emptyImplementations = 0;
  let nativeGraphicalObjects = 0;
  let emptyGraphicalObjects = 0;
  let declarationOnlyObjects = 0;
  let unverifiedNontextualObjects = 0;
  let implementationFiles = 0;

  function addFile(relativePath: string, data: Buffer): void {
    const normalized = relativePath.replace(/\\/g, '/');
    if (files.has(normalized)) throw new Error(`Generated file path collision: ${normalized}`);
    files.set(normalized, data);
  }

  function nextNativeName(name: string): string {
    const base = safeSegment(name || 'object');
    let candidate = `${base}.export.xml`;
    let index = 2;
    while (usedNativeNames.has(candidate.toLowerCase())) {
      candidate = `${base}_${index}.export.xml`;
      index += 1;
    }
    usedNativeNames.add(candidate.toLowerCase());
    return candidate;
  }

  for (const entry of payload.entries) {
    const rawParts = entry.path.replace(/\\/g, '/').split('/').filter(Boolean);
    if (rawParts.length === 0) throw new Error('Source export contains an empty object path.');
    const rawName = entry.name || rawParts[rawParts.length - 1];
    const parts = rawParts.map(safeSegment);
    const name = safeSegment(rawName);
    if (parts.join('/') !== rawParts.join('/') || name !== rawName) {
      warnings.push(`Unsafe filename characters were replaced for object: ${entry.path}`);
    }
    const directoryParts = entry.hasChildren === true ? parts : parts.slice(0, -1);
    const directory = directoryParts.join('/');
    const declarationPath = directory ? `${directory}/${name}.decl.st` : `${name}.decl.st`;
    addFile(declarationPath, Buffer.from(toCrlfText(entry.declaration), 'utf8'));

    if (entry.executable !== true) {
      declarationOnlyObjects += 1;
      continue;
    }

    const implementationPath = directory ? `${directory}/${name}.impl.st` : `${name}.impl.st`;
    implementationFiles += 1;
    if (isTextual(entry)) {
      textualImplementations += 1;
      addFile(implementationPath, Buffer.from(toCrlfText(entry.implementation), 'utf8'));
      continue;
    }

    const hasNativeGraphical = entry.implementationKind === 'graphical' &&
      entry.nativeEmpty !== true && typeof entry.nativeXml === 'string' && entry.nativeXml.length > 0;
    if (hasNativeGraphical) {
      nativeGraphicalObjects += 1;
      const nativeFile = nextNativeName(name);
      nativeFiles.push(`_native/${nativeFile}`);
      addFile(`_native/${nativeFile}`, Buffer.from(entry.nativeXml as string, 'utf8'));
      addFile(implementationPath, Buffer.from(graphicalNote(entry, nativeFile), 'utf8'));
      continue;
    }
    if (entry.implementationKind === 'graphical' && entry.nativeEmpty === true) {
      emptyGraphicalObjects += 1;
    } else if (entry.implementationKind === 'graphical') {
      warnings.push(`Graphical implementation has no native XML and was written as empty: ${entry.path}`);
    } else if (entry.implementationKind === 'unverified_nontextual' || entry.coverage?.complete === false) {
      unverifiedNontextualObjects += 1;
    }
    emptyImplementations += 1;
    addFile(implementationPath, Buffer.alloc(0));
  }

  for (const entry of payload.entries) {
    if (entry.coverage?.complete === false) {
      incompleteCoverage.push({ path: entry.path, reason: entry.coverage.reason || 'source coverage is incomplete' });
    }
  }

  if (fs.existsSync(output)) {
    const stat = fs.statSync(output);
    if (!stat.isDirectory()) throw new Error(`Output path is not a directory: ${output}`);
    const existing = fs.readdirSync(output);
    if (existing.length > 0 && options.overwrite !== true) {
      throw new Error(`Output directory is not empty: ${output}. Pass overwrite=true to replace existing files.`);
    }
    if (existing.length > 0) {
      warnings.push(`Output directory was not empty; existing files not written by this export were left in place (${existing.length} top-level entries).`);
    }
  } else {
    fs.mkdirSync(output, { recursive: true });
  }

  let created = 0;
  let overwritten = 0;
  let unchanged = 0;
  for (const [relativePath, data] of files.entries()) {
    const target = path.join(output, ...relativePath.split('/'));
    fs.mkdirSync(path.dirname(target), { recursive: true });
    if (fs.existsSync(target)) {
      const previous = fs.readFileSync(target);
      if (previous.equals(data)) {
        unchanged += 1;
      } else {
        fs.writeFileSync(target, data);
        overwritten += 1;
      }
    } else {
      fs.writeFileSync(target, data);
      created += 1;
    }
  }

  return {
    outputDirectory: output,
    files: files.size,
    created,
    overwritten,
    unchanged,
    objectCount: payload.entries.length,
    declarationFiles: payload.entries.length,
    implementationFiles,
    textualImplementations,
    emptyImplementations,
    nativeGraphicalObjects,
    nativeFiles,
    emptyGraphicalObjects,
    declarationOnlyObjects,
    unverifiedNontextualObjects,
    incompleteCoverage,
    warnings,
  };
}
