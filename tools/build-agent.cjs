#!/usr/bin/env node
/*
 * Builds the C# Windows attach agent with the .NET Framework 4.x csc.exe that
 * ships with Windows. No NuGet packages, no SDK, no external runtime install.
 *
 *   node tools/build-agent.cjs
 *
 * Output: dist/attach-agent/InoProShopAttachAgent.exe
 * Override the compiler with INOPROSHOP_CSC=<full path to csc.exe> if needed.
 */
'use strict';

const fs = require('fs');
const path = require('path');
const { spawnSync } = require('child_process');

const repoRoot = path.resolve(__dirname, '..');
const sourceDir = path.join(repoRoot, 'tools', 'InoProShopAttachAgent');
const outputDir = path.join(repoRoot, 'dist', 'attach-agent');
const outputFile = path.join(outputDir, 'InoProShopAttachAgent.exe');

function fail(message) {
  console.error('[build-agent] ERROR: ' + message);
  process.exit(1);
}

function findCsc() {
  const candidates = [];
  if (process.env.INOPROSHOP_CSC && process.env.INOPROSHOP_CSC.trim()) {
    candidates.push(process.env.INOPROSHOP_CSC.trim());
  }
  const winDir = process.env.WINDIR || process.env.SystemRoot || 'C:\\Windows';
  candidates.push(path.join(winDir, 'Microsoft.NET', 'Framework64', 'v4.0.30319', 'csc.exe'));
  candidates.push(path.join(winDir, 'Microsoft.NET', 'Framework', 'v4.0.30319', 'csc.exe'));
  for (const candidate of candidates) {
    try {
      if (candidate && fs.existsSync(candidate)) return candidate;
    } catch {
      /* keep looking */
    }
  }
  return null;
}

if (!fs.existsSync(sourceDir)) fail('Source directory not found: ' + sourceDir);

const csc = findCsc();
if (!csc) {
  fail(
    'C# compiler csc.exe was not found. This build needs the .NET Framework 4.x compiler that is ' +
      'part of Windows (expected at %WINDIR%\\Microsoft.NET\\Framework64\\v4.0.30319\\csc.exe). ' +
      'No NuGet packages or SDK are required. If csc.exe lives elsewhere, set INOPROSHOP_CSC to its full path.'
  );
}

let sources;
try {
  sources = fs
    .readdirSync(sourceDir)
    .filter((name) => name.toLowerCase().endsWith('.cs'))
    .sort()
    .map((name) => path.join(sourceDir, name));
} catch (error) {
  fail('Cannot list sources in ' + sourceDir + ': ' + error.message);
}
if (sources.length === 0) fail('No .cs source files found in ' + sourceDir);

const frameworkDir = path.dirname(csc);
const references = ['System.dll', 'System.Core.dll', 'System.Web.Extensions.dll'];
for (const reference of references) {
  if (!fs.existsSync(path.join(frameworkDir, reference))) {
    fail(
      'Required .NET Framework assembly "' + reference + '" was not found next to csc.exe in ' +
        frameworkDir + '. A full .NET Framework 4.8 installation is required.'
    );
  }
}

try {
  fs.mkdirSync(outputDir, { recursive: true });
} catch (error) {
  fail('Cannot create output directory ' + outputDir + ': ' + error.message);
}

const args = ['/nologo', '/target:exe', '/platform:anycpu', '/optimize+', '/warn:4', '/out:' + outputFile];
for (const reference of references) args.push('/r:' + path.join(frameworkDir, reference));
for (const source of sources) args.push(source);

console.log('[build-agent] compiler: ' + csc);
console.log('[build-agent] sources:  ' + sources.length + ' file(s) from ' + sourceDir);
console.log('[build-agent] output:   ' + outputFile);

const result = spawnSync(csc, args, { cwd: repoRoot, stdio: 'inherit', windowsHide: true });
if (result.error) fail('Could not start csc.exe: ' + result.error.message);
if (result.status !== 0) {
  fail('csc.exe failed with exit code ' + (result.status === null ? 'unknown' : String(result.status)) + '. See compiler output above.');
}
if (!fs.existsSync(outputFile)) fail('csc.exe reported success but the output file is missing: ' + outputFile);

const size = fs.statSync(outputFile).size;
console.log('[build-agent] OK: ' + outputFile + ' (' + size + ' bytes)');
console.log(outputFile);
process.exit(0);
