import { describe, it, expect, afterEach } from 'vitest';
import * as fs from 'fs';
import * as path from 'path';
import * as os from 'os';
import {
  SOURCE_EXPORT_START,
  SOURCE_EXPORT_END,
  parseSourceExportPayload,
  toCrlfText,
  writeSourceExport,
} from '../src/source-export';
import type { SourceExportPayload } from '../src/source-export';
import { registerSourceExportTools } from '../src/source-export-tools';
import { guardedTools } from '../src/policy';
import { SerialQueue } from '../src/serial';
import type { ServerConfig } from '../src/types';

const dirs: string[] = [];
function temp(): string {
  const dir = fs.mkdtempSync(path.join(os.tmpdir(), 'inoproshop-source-export-'));
  dirs.push(dir);
  return dir;
}
afterEach(() => {
  for (const dir of dirs.splice(0)) {
    if (!path.basename(dir).startsWith('inoproshop-source-export-')) throw new Error('Unsafe test cleanup');
    fs.rmSync(dir, { recursive: true, force: true });
  }
});

function readText(file: string): string {
  return fs.readFileSync(file, 'utf8');
}

const basePayload: SourceExportPayload = {
  projectFilePath: 'C:/p/test.project',
  applicationPath: 'Application',
  sourceScope: 'current_ide_memory',
  projectSaved: false,
  exportedAtUTC: '2026-12-18T08:02:19Z',
  entries: [
    {
      path: 'GVL', name: 'GVL', hasChildren: false, executable: false,
      declaration: 'VAR_GLOBAL\n\tx : INT;\nEND_VAR', implementation: '', implementationKind: 'declaration_only',
    },
    {
      path: 'PLC_PRG', name: 'PLC_PRG', hasChildren: false, executable: true,
      declaration: 'PROGRAM PLC_PRG\nVAR END_VAR', implementation: 'x := 1;', implementationKind: 'textual',
    },
    {
      path: 'Robot/FB', name: 'FB', hasChildren: true, executable: true,
      declaration: 'FUNCTION_BLOCK FB\nVAR END_VAR', implementation: '', implementationKind: 'graphical', nativeEmpty: true,
    },
    {
      path: 'Robot/FB/Helper', name: 'Helper', hasChildren: false, executable: true,
      declaration: 'METHOD Helper', implementation: '', implementationKind: 'graphical',
      nativeEmpty: false, nativeKind: 'LD/FBD', nativeNetworkCount: 2,
      nativeXml: '<ExportFile><StructuredView><NetworkList /></StructuredView></ExportFile>',
    },
    {
      path: 'Bad', name: 'Bad', hasChildren: false, executable: true,
      declaration: '', implementation: '', implementationKind: 'unverified_nontextual',
      coverage: { complete: false, reason: 'native parse failed' },
    },
  ],
};

describe('source export writer', () => {
  it('writes declarations, implementations, native XML and notes in the ST layout', () => {
    const out = path.join(temp(), 'version_18');
    const result = writeSourceExport(basePayload, out);

    expect(fs.existsSync(path.join(out, 'GVL.decl.st'))).toBe(true);
    expect(fs.existsSync(path.join(out, 'GVL.impl.st'))).toBe(false);
    expect(readText(path.join(out, 'PLC_PRG.decl.st'))).toBe('PROGRAM PLC_PRG\r\nVAR END_VAR\r\n');
    expect(readText(path.join(out, 'PLC_PRG.impl.st'))).toBe('x := 1;\r\n');
    expect(fs.statSync(path.join(out, 'Robot/FB/FB.impl.st')).size).toBe(0);
    expect(fs.existsSync(path.join(out, 'Robot/FB/Helper.decl.st'))).toBe(true);

    const note = readText(path.join(out, 'Robot/FB/Helper.impl.st'));
    expect(note).toContain('LD/FBD (2 networks)');
    expect(note).toContain('See _native/Helper.export.xml');
    expect(readText(path.join(out, '_native/Helper.export.xml'))).toBe(basePayload.entries[3].nativeXml);
    expect(fs.statSync(path.join(out, 'Bad.impl.st')).size).toBe(0);

    expect(result.objectCount).toBe(5);
    expect(result.declarationFiles).toBe(5);
    expect(result.implementationFiles).toBe(4);
    expect(result.textualImplementations).toBe(1);
    expect(result.emptyImplementations).toBe(2);
    expect(result.emptyGraphicalObjects).toBe(1);
    expect(result.nativeGraphicalObjects).toBe(1);
    expect(result.unverifiedNontextualObjects).toBe(1);
    expect(result.declarationOnlyObjects).toBe(1);
    expect(result.nativeFiles).toEqual(['_native/Helper.export.xml']);
    expect(result.incompleteCoverage).toEqual([{ path: 'Bad', reason: 'native parse failed' }]);
    expect(result.files).toBe(10);
    expect(result.created).toBe(10);
    expect(result.overwritten).toBe(0);
    expect(result.unchanged).toBe(0);
  });

  it('normalizes LF to CRLF, adds a final newline, and keeps empty text empty', () => {
    expect(toCrlfText('a\nb')).toBe('a\r\nb\r\n');
    expect(toCrlfText('a\r\nb\r\n')).toBe('a\r\nb\r\n');
    expect(toCrlfText('')).toBe('');
    expect(toCrlfText(undefined)).toBe('');
  });

  it('refuses a non-empty directory unless overwrite is explicit and leaves unrelated files untouched', () => {
    const out = temp();
    fs.writeFileSync(path.join(out, 'keep.txt'), 'keep');
    expect(() => writeSourceExport(basePayload, out)).toThrow('not empty');

    const result = writeSourceExport(basePayload, out, { overwrite: true });
    expect(readText(path.join(out, 'keep.txt'))).toBe('keep');
    expect(result.overwritten).toBe(0);
    expect(result.created).toBe(10);
    expect(result.warnings.join('\n')).toContain('not empty');

    const again = writeSourceExport(basePayload, out, { overwrite: true });
    expect(again.created).toBe(0);
    expect(again.overwritten).toBe(0);
    expect(again.unchanged).toBe(10);
  });

  it('sanitizes path segments and de-duplicates native export names', () => {
    const out = path.join(temp(), 'export');
    const result = writeSourceExport({
      entries: [
        {
          path: 'A/../B', name: 'B', hasChildren: false, executable: true,
          declaration: 'PROGRAM B', implementation: '', implementationKind: 'graphical',
          nativeEmpty: false, nativeKind: 'graphical', nativeXml: '<x>1</x>',
        },
        {
          path: 'C/X', name: 'X', hasChildren: false, executable: true,
          declaration: 'PROGRAM X', implementation: '', implementationKind: 'graphical',
          nativeEmpty: false, nativeKind: 'graphical', nativeXml: '<x>2</x>',
        },
        {
          path: 'D/X', name: 'X', hasChildren: false, executable: true,
          declaration: 'PROGRAM X', implementation: '', implementationKind: 'graphical',
          nativeEmpty: false, nativeKind: 'graphical', nativeXml: '<x>3</x>',
        },
      ],
    }, out);
    expect(fs.existsSync(path.join(out, 'A/_/B.decl.st'))).toBe(true);
    expect(fs.existsSync(path.join(out, '_native/X.export.xml'))).toBe(true);
    expect(fs.existsSync(path.join(out, '_native/X_2.export.xml'))).toBe(true);
    expect(readText(path.join(out, 'C/X.impl.st'))).toContain('_native/X.export.xml');
    expect(readText(path.join(out, 'D/X.impl.st'))).toContain('_native/X_2.export.xml');
    expect(result.nativeFiles).toEqual(['_native/B.export.xml', '_native/X.export.xml', '_native/X_2.export.xml']);
    expect(result.warnings.join('\n')).toContain('Unsafe filename');
  });

  it('parses the marker-framed JSON payload and rejects malformed output', () => {
    const text = `debug\n${SOURCE_EXPORT_START}\n${JSON.stringify(basePayload)}\n${SOURCE_EXPORT_END}\nSCRIPT_SUCCESS\n`;
    expect(parseSourceExportPayload(text).entries).toHaveLength(5);
    expect(() => parseSourceExportPayload('no markers')).toThrow('markers');
    expect(() => parseSourceExportPayload(`${SOURCE_EXPORT_START}\n[]\n${SOURCE_EXPORT_END}`)).toThrow('entries array');
    expect(() => parseSourceExportPayload(`${SOURCE_EXPORT_START}\n{"entries":[{"path":1}]}\n${SOURCE_EXPORT_END}`)).toThrow('invalid entry');
  });

  it('registers and runs export_project_sources through the guarded tool layer', async () => {
    const root = temp(), extra = temp();
    fs.writeFileSync(path.join(root, 'test.project'), 'project');
    const serverConfig: ServerConfig = {
      codesysPath: process.execPath, profileName: 'Test', workspaceDir: root,
      autoLaunch: false, keepAlive: true, timeoutMs: 60000, verbose: false, debug: false,
      mode: 'persistent', exportRoots: [extra],
    };
    const handlers: Record<string, any> = {};
    const s = guardedTools({ tool: (name: string, ...args: any[]) => { handlers[name] = args.at(-1); } }, serverConfig, new SerialQueue());
    const payload = { ...basePayload, entries: basePayload.entries.slice(0, 2) };
    const outputText = `${SOURCE_EXPORT_START}\n${JSON.stringify(payload)}\n${SOURCE_EXPORT_END}\nSCRIPT_SUCCESS: ok\n`;
    const registered: string[] = [];
    const manager = {
      prepareScriptWithHelpers: (name: string) => { registered.push(name); return 'SCRIPT'; },
    } as any;
    const executor = {
      executeScript: async () => ({ success: true, output: outputText, error: '', requestId: 'r', timestamp: 0 }),
    } as any;
    registerSourceExportTools(s, manager, executor, serverConfig);

    const response = await handlers.export_project_sources({
      projectFilePath: 'test.project', outputDirectory: path.join(extra, 'export'),
      applicationPath: 'Application', overwrite: false,
    }, {});
    expect(response.isError).toBe(false);
    expect(registered).toEqual(['export_project_sources']);
    expect(fs.existsSync(path.join(extra, 'export', 'GVL.decl.st'))).toBe(true);
    expect(fs.existsSync(path.join(extra, 'export', 'PLC_PRG.impl.st'))).toBe(true);

    const outside = await handlers.export_project_sources({
      projectFilePath: 'test.project', outputDirectory: path.join(temp(), 'export'), overwrite: false,
    }, {});
    expect(outside.isError).toBe(true);
    expect(JSON.stringify(outside)).toContain('outside');
  });
});
