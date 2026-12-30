import {it,expect} from 'vitest';
import {Client} from '@modelcontextprotocol/sdk/client/index.js';
import {StdioClientTransport} from '@modelcontextprotocol/sdk/client/stdio.js';
import * as path from 'path';
import * as fs from 'fs';
import * as os from 'os';

// ---------------------------------------------------------------------------
// Project path fixture. It is never hardcoded to one machine or one project:
// the value is generated per run (or supplied through the environment) and the
// SAME constant is used both as the prompt argument and as the expected
// fragment, so the assertion cannot drift from a stale literal.
//
// Overrides, in priority order:
//   1. INOPROSHOP_TEST_PROJECT       full path, used verbatim
//   2. INOPROSHOP_TEST_PROJECT_DIR   directory part
//      INOPROSHOP_TEST_PROJECT_STEM  file stem, without the .project extension
//   3. default: <unicode dir>/<unicode stem>_<run id>.project
//
// A nested directory plus non-ASCII characters are kept on purpose: they
// exercise JSON escaping and UTF-8 round-tripping through the MCP prompt.
// ---------------------------------------------------------------------------
const runId = process.pid.toString(36) + '-' + Date.now().toString(36);
const projectDir = process.env.INOPROSHOP_TEST_PROJECT_DIR ?? '\u5de5\u4f4d';
const projectStem = process.env.INOPROSHOP_TEST_PROJECT_STEM ?? ('\u4e2d\u6587_' + runId);
const projectPath =
  process.env.INOPROSHOP_TEST_PROJECT ?? (projectDir + '/' + projectStem + '.project');

// The prompt embeds the path through JSON.stringify, so compare against the
// escaped form: a Windows path arrives with doubled backslashes.
const projectPathFragment = JSON.stringify(projectPath).slice(1, -1);

// Relative fixture names for the "missing project" / "outside workspace"
// cases. Also generated per run so parallel runs never collide, and so no
// real project name is baked into the test.
let fixtureSeq = 0;
const fixture = (base: string) => base + '_' + runId + '_' + (++fixtureSeq) + '.project';

function withSessionRoot(root: string): Record<string, string> {
  const env: Record<string, string> = {};
  for (const [key, value] of Object.entries(process.env)) {
    if (value !== undefined) env[key] = value;
  }
  env.INOPROSHOP_MCP_SESSION_ROOT = root;
  return env;
}

it('stdio handshake, discovery, policies and unavailable IDE are truthful without launching any IDE',async()=>{
  const workspace=fs.mkdtempSync(path.join(os.tmpdir(),'inoproshop-stdio-'));
  const sessionRoot=fs.mkdtempSync(path.join(os.tmpdir(),'inoproshop-stdio-sessions-'));
  const transport=new StdioClientTransport({command:process.execPath,args:[path.resolve('dist/bin.js'),
    '--codesys-path',process.execPath,'--codesys-profile','TEST-NO-IDE','--workspace',workspace,'--no-auto-launch','--read-only'],
    env:withSessionRoot(sessionRoot),stderr:'pipe'});
  const client=new Client({name:'regression',version:'1.0.0'});
  try {
    await client.connect(transport);
    expect(client.getInstructions()).toContain('analyze_plc_project');
    expect((await client.listPrompts()).prompts.map(prompt => prompt.name)).toContain('analyze_plc_project');
    const defaultPrompt = await client.getPrompt({name:'analyze_plc_project'});
    expect(defaultPrompt.messages[0].content).toMatchObject({type:'text',text:expect.stringContaining('get_session_status')});
    const prompt = await client.getPrompt({name:'analyze_plc_project',arguments:{projectFilePath:projectPath}});
    expect(prompt.messages).toHaveLength(1);
    const message = prompt.messages[0];
    expect(message.role).toBe('user');
    for (const fragment of [projectPathFragment,'verified=true','остановите процесс и сообщите','index.html']) {
      expect(message.content).toMatchObject({type:'text',text:expect.stringContaining(fragment)});
    }
    const list=await client.listTools();const names=list.tools.map(t=>t.name);
    expect(names).toContain('get_pou_code');expect(names).toContain('get_task_config');
    expect(names).toContain('recover_session');expect(names).not.toContain('shutdown_codesys');
    expect(names).toContain('prepare_existing_session');expect(names).toContain('attach_codesys');
    expect(names).not.toContain('write_variable');expect(names).not.toContain('eval_python');expect(names).not.toContain('set_pou_code');
    expect(names).not.toContain('set_task_pous');expect(names).not.toContain('switch_project');
    const status=await client.callTool({name:'get_codesys_status',arguments:{}});
    expect(JSON.stringify(status)).toContain('stopped');
    expect(status.structuredContent).toMatchObject({schemaVersion:'1.0',ok:true,tool:'get_codesys_status'});
    const recovery=await client.callTool({name:'recover_session',arguments:{acknowledge:true}});
    expect(recovery.isError).toBe(true);expect(recovery.structuredContent).toMatchObject({ok:false,result:{state:'unavailable'}});
    const failed=await client.callTool({name:'get_pou_code',arguments:{projectFilePath:fixture('nonexistent'),pouPath:'Application/P'}});
    expect(failed.isError).toBe(true);expect(JSON.stringify(failed)).toContain('not ready');
    const outside=await client.callTool({name:'get_pou_code',arguments:{projectFilePath:'../'+fixture('outside'),pouPath:'Application/P'}});
    expect(outside.isError).toBe(true);expect(JSON.stringify(outside)).toContain('outside');
  } finally {await client.close();fs.rmSync(workspace,{recursive:true,force:true});fs.rmSync(sessionRoot,{recursive:true,force:true});}
});

it('existing-only mode forbids launch and project switching even without --no-auto-launch',async()=>{
  const workspace=fs.mkdtempSync(path.join(os.tmpdir(),'inoproshop-stdio-existing-'));
  const sessionRoot=fs.mkdtempSync(path.join(os.tmpdir(),'inoproshop-stdio-sessions-'));
  const transport=new StdioClientTransport({command:process.execPath,args:[path.resolve('dist/bin.js'),
    '--codesys-path',process.execPath,'--codesys-profile','TEST-EXISTING','--workspace',workspace,
    '--attach-existing','--read-only'],env:withSessionRoot(sessionRoot),stderr:'pipe'});
  const client=new Client({name:'existing-regression',version:'1.0'});
  try {
    await client.connect(transport);
    const names=(await client.listTools()).tools.map(t=>t.name);
    expect(names).toContain('attach_codesys');expect(names).not.toContain('open_project');
    const launched=await client.callTool({name:'launch_codesys',arguments:{}});
    expect(launched.isError).toBe(true);expect(JSON.stringify(launched)).toContain('forbids launching');
    const status=await client.callTool({name:'get_codesys_status',arguments:{}});
    expect(JSON.stringify(status)).toContain('stopped');
    const caps=await client.callTool({name:'get_capabilities',arguments:{}});
    expect(caps.structuredContent?.result).toMatchObject({attachExisting:true});
  } finally {await client.close();fs.rmSync(workspace,{recursive:true,force:true});fs.rmSync(sessionRoot,{recursive:true,force:true});}
});

it('online and Python capabilities are opt-in and full download requires an explicit flag',async()=>{
  const workspace=fs.mkdtempSync(path.join(os.tmpdir(),'inoproshop-stdio-'));
  const sessionRoot=fs.mkdtempSync(path.join(os.tmpdir(),'inoproshop-stdio-sessions-'));
  const transport=new StdioClientTransport({command:process.execPath,args:[path.resolve('dist/bin.js'),
    '--codesys-path',process.execPath,'--codesys-profile','TEST-NO-IDE-ONLINE','--workspace',workspace,
    '--no-auto-launch','--enable-online','--enable-python'],env:withSessionRoot(sessionRoot),stderr:'pipe'});
  const client=new Client({name:'regression-options',version:'1.0.0'});
  try {
    await client.connect(transport);
    const list=await client.listTools();const names=list.tools.map(t=>t.name);
    expect(names).toContain('write_variable');expect(names).toContain('download_to_device');expect(names).toContain('eval_python');
    expect(names).toContain('set_task_pous');expect(names).toContain('switch_project');
    const connectTool=list.tools.find(t=>t.name==='connect_to_device');
    const downloadTool=list.tools.find(t=>t.name==='download_to_device');
    expect(connectTool?.description).toContain('OnlineChangeOption.Keep only');
    expect(connectTool?.description).toContain('SAFE_LOGIN_UNAVAILABLE');
    expect(downloadTool?.description).toContain('OnlineChangeOption.Force');
    expect(downloadTool?.description).toContain('OnlineChangeOption.Never');
    const refused=await client.callTool({name:'download_to_device',arguments:{projectFilePath:fixture('download'),mode:'full'}});
    expect(refused.isError).toBe(true);expect(JSON.stringify(refused)).toContain('confirmFullDownload=true');
    const capabilities=await client.callTool({name:'get_capabilities',arguments:{}});
    const payload=JSON.parse((capabilities.content as Array<{type:string;text:string}>)[0].text);
    expect(payload.online).toBe(true);expect(payload.arbitraryPython).toBe(true);expect(payload.hardwareValidated).toBe(false);
    const missingTemplate=await client.callTool({name:'create_project',arguments:{filePath:fixture('new')}});
    expect(missingTemplate.isError).toBe(true);
    expect(JSON.stringify(missingTemplate)).toContain('exactly one');
    const ambiguousTemplate=await client.callTool({name:'create_project',arguments:{filePath:fixture('new'),templatePath:fixture('template'),templateName:'AM600'}});
    expect(ambiguousTemplate.isError).toBe(true);
    expect(JSON.stringify(ambiguousTemplate)).toContain('exactly one');
  } finally {await client.close();fs.rmSync(workspace,{recursive:true,force:true});fs.rmSync(sessionRoot,{recursive:true,force:true});}
});

it('--export-root registers export_project_sources and reports the configured directory',async()=>{
  const workspace=fs.mkdtempSync(path.join(os.tmpdir(),'inoproshop-stdio-export-ws-'));
  const exportRoot=fs.mkdtempSync(path.join(os.tmpdir(),'inoproshop-stdio-export-root-'));
  const sessionRoot=fs.mkdtempSync(path.join(os.tmpdir(),'inoproshop-stdio-sessions-'));
  const transport=new StdioClientTransport({command:process.execPath,args:[path.resolve('dist/bin.js'),
    '--codesys-path',process.execPath,'--codesys-profile','TEST-NO-IDE-EXPORT','--workspace',workspace,
    '--export-root',exportRoot,'--no-auto-launch','--read-only','--attach-existing'],env:withSessionRoot(sessionRoot),stderr:'pipe'});
  const client=new Client({name:'export-registration',version:'1.0.0'});
  try {
    await client.connect(transport);
    const names=(await client.listTools()).tools.map(t=>t.name);
    expect(names).toContain('export_project_sources');
    const caps=await client.callTool({name:'get_capabilities',arguments:{}});
    const payload=JSON.parse((caps.content as Array<{type:string;text:string}>)[0].text);
    expect(payload.exportRoot).toBe(path.resolve(exportRoot));
    expect(payload.tools).toContain('export_project_sources');
  } finally {
    await client.close();
    fs.rmSync(workspace,{recursive:true,force:true});
    fs.rmSync(exportRoot,{recursive:true,force:true});
    fs.rmSync(sessionRoot,{recursive:true,force:true});
  }
});

it('removes previous dead MCP sessions on startup while preserving live-owned state',async()=>{
  const workspace=fs.mkdtempSync(path.join(os.tmpdir(),'inoproshop-stdio-cleanup-ws-'));
  const sessionRoot=fs.mkdtempSync(path.join(os.tmpdir(),'inoproshop-stdio-cleanup-sessions-'));
  const dead='a'.repeat(24), live='b'.repeat(24), ownerless='c'.repeat(24), archive=dead+'.stale-20261219-1411';
  for (const id of [dead, ownerless]) {
    fs.mkdirSync(path.join(sessionRoot,id),{recursive:true});
    fs.writeFileSync(path.join(sessionRoot,id,'attachment.json'),'{}');
  }
  fs.writeFileSync(path.join(sessionRoot,dead+'.owner.json'),JSON.stringify({pid:2147483646,token:'dead'}));
  fs.mkdirSync(path.join(sessionRoot,live),{recursive:true});
  fs.writeFileSync(path.join(sessionRoot,live,'attachment.json'),'{}');
  fs.writeFileSync(path.join(sessionRoot,live+'.owner.json'),JSON.stringify({pid:process.pid,token:'live'}));
  fs.mkdirSync(path.join(sessionRoot,archive),{recursive:true});
  const transport=new StdioClientTransport({command:process.execPath,args:[path.resolve('dist/bin.js'),
    '--codesys-path',process.execPath,'--codesys-profile','TEST-CLEANUP','--workspace',workspace,
    '--no-auto-launch','--read-only'],env:withSessionRoot(sessionRoot),stderr:'pipe'});
  const client=new Client({name:'cleanup-regression',version:'1.0'});
  try {
    await client.connect(transport);
    expect(fs.existsSync(path.join(sessionRoot,dead))).toBe(false);
    expect(fs.existsSync(path.join(sessionRoot,dead+'.owner.json'))).toBe(false);
    expect(fs.existsSync(path.join(sessionRoot,ownerless))).toBe(false);
    expect(fs.existsSync(path.join(sessionRoot,archive))).toBe(false);
    expect(fs.existsSync(path.join(sessionRoot,live,'attachment.json'))).toBe(true);
    expect(fs.existsSync(path.join(sessionRoot,live+'.owner.json'))).toBe(true);
  } finally {
    await client.close();
    fs.rmSync(workspace,{recursive:true,force:true});
    fs.rmSync(sessionRoot,{recursive:true,force:true});
  }
});

it('--auto-attach drives prepare_existing_session through the C# agent contract',async()=>{
  const workspace=fs.mkdtempSync(path.join(os.tmpdir(),'inoproshop-stdio-auto-ws-'));
  const sessionRoot=fs.mkdtempSync(path.join(os.tmpdir(),'inoproshop-stdio-auto-sessions-'));
  const project=path.join(workspace,'自动 attach.project'); fs.writeFileSync(project,'unchanged');
  const transport=new StdioClientTransport({command:process.execPath,args:[path.resolve('dist/bin.js'),
    '--codesys-path',process.execPath,'--codesys-profile','TEST-AUTO-'+path.basename(workspace),'--workspace',workspace,
    '--attach-existing','--read-only','--auto-attach','--attach-agent',path.resolve('tests/fixtures/fake-attach-agent.cjs'),'--attach-timeout','1500'],
    env:withSessionRoot(sessionRoot),stderr:'pipe'});
  const client=new Client({name:'auto-attach-regression',version:'1.0'});
  try {
    await client.connect(transport);
    const caps=await client.callTool({name:'get_capabilities',arguments:{}});
    const capsPayload=JSON.parse((caps.content as Array<{type:string;text:string}>)[0].text);
    expect(capsPayload).toMatchObject({autoAttach:true,attachExisting:true,autoAttachTimeoutMs:1500});
    expect(capsPayload.attachAgentPath).toContain('fake-attach-agent.cjs');
    const prepared=await client.callTool({name:'prepare_existing_session',arguments:{projectFilePath:project}});
    expect(prepared.isError).not.toBe(true);
    const payload=JSON.parse((prepared.content as Array<{type:string;text:string}>)[0].text);
    expect(payload.autoAttach).toMatchObject({status:'attached',code:'attached',mode:'oneshot'});
    expect(payload.nextStep).toContain('attach_codesys');
    expect(payload.scriptPath).toBeTruthy();
    expect(fs.readFileSync(project,'utf8')).toBe('unchanged');
    const attached=await client.callTool({name:'attach_codesys',arguments:{}});
    expect(attached.isError).not.toBe(true);
    expect(attached.structuredContent?.result).toMatchObject({state:'ready'});
    expect((attached.structuredContent?.result as {pid?:unknown})?.pid).toEqual(expect.any(Number));
    const again=await client.callTool({name:'prepare_existing_session',arguments:{projectFilePath:project}});
    expect(again.isError).toBe(true);
    expect((again.content as Array<{type:string;text:string}>)[0].text).toContain('live session already exists');
  } finally {
    await client.close();
    fs.rmSync(workspace,{recursive:true,force:true});
    fs.rmSync(sessionRoot,{recursive:true,force:true});
  }
});
