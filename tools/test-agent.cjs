#!/usr/bin/env node
/* Run the C# attach agent's dependency-free self-test against the built exe. */
'use strict';
const fs = require('fs');
const os = require('os');
const path = require('path');
const {execFileSync} = require('child_process');

const exe = path.resolve(__dirname, '..', 'dist', 'attach-agent', 'InoProShopAttachAgent.exe');
if (!fs.existsSync(exe)) {
  console.error(`Attach agent not built: ${exe}. Run "npm run build:agent" first.`);
  process.exit(1);
}
try {
  // Run from a temp copy: some tool sandboxes only allow executables located
  // outside the workspace to create their temporary test fixture.
  const tempDir = fs.mkdtempSync(path.join(os.tmpdir(), 'inoproshop-agent-selftest-'));
  const copy = path.join(tempDir, 'InoProShopAttachAgent.exe');
  try {
    fs.copyFileSync(exe, copy);
    execFileSync(copy, ['self-test'], {stdio: 'inherit', windowsHide: true});
  } finally {
    try { fs.rmSync(tempDir, {recursive: true, force: true}); } catch { /* best effort */ }
  }
} catch (error) {
  console.error('Attach agent self-test failed.');
  process.exit(typeof error.status === 'number' ? error.status : 1);
}
