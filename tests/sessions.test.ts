import {afterEach,describe,expect,it} from 'vitest';
import * as fs from 'fs';
import * as os from 'os';
import * as path from 'path';
import {CodesysLauncher} from '../src/launcher';
import {discoverSessions} from '../src/sessions';
import {WATCHER_VERSION} from '../src/protocol';
const launchers:CodesysLauncher[]=[],dirs:string[]=[];
function setup(){const root=fs.mkdtempSync(path.join(os.tmpdir(),'mcp-source-session-'));dirs.push(root);const project=path.join(root,'目录','中文.project');fs.mkdirSync(path.dirname(project));fs.writeFileSync(project,'unchanged');const config={codesysPath:process.execPath,profileName:'DISCOVER-'+path.basename(root),workspaceDir:root,timeoutMs:100};const launcher=new CodesysLauncher(config);launchers.push(launcher);return{root,project,config,launcher,ipc:launcher.getStatus().ipcDir!};}
function publish(ipc:string){const a=JSON.parse(fs.readFileSync(path.join(ipc,'attachment.json'),'utf8'));fs.writeFileSync(path.join(ipc,'session.json'),JSON.stringify({...a,pid:process.pid,version:WATCHER_VERSION,attached:true,startedAt:1}));fs.writeFileSync(path.join(ipc,'ready.signal'),JSON.stringify({pid:process.pid,version:WATCHER_VERSION,sessionToken:a.token}));}
afterEach(()=>{for(const l of launchers){l.detach();const p=l.getStatus().ipcDir!;if(path.dirname(p)!==path.join(os.tmpdir(),'inoproshop-mcp-v1'))throw Error('Unsafe test cleanup');fs.rmSync(p,{recursive:true,force:true});}launchers.length=0;for(const p of dirs.splice(0))fs.rmSync(p,{recursive:true,force:true});});
describe('existing session discovery and reusable bootstrap',()=>{
 it('handles a dead attached PID as an inactive session and preserves its bootstrap',async()=>{
   const x=setup();
   await x.launcher.prepareAttachment(x.project);
   publish(x.ipc);
   const file=path.join(x.ipc,'session.json');
   const meta=JSON.parse(fs.readFileSync(file,'utf8'));
   fs.writeFileSync(file,JSON.stringify({...meta,pid:0}));
   await expect(x.launcher.resumeExisting()).rejects.toThrow('one-time bootstrap');
   expect((await x.launcher.prepareAttachment(x.project)).reused).toBe(true);
 });
 it('reuses the prepared path and token without touching the project',async()=>{const x=setup(),a=await x.launcher.prepareAttachment(x.project);const before=fs.readFileSync(a.scriptPath);const token=fs.readFileSync(path.join(x.ipc,'attachment.json'),'utf8');const b=await x.launcher.prepareAttachment(x.project);expect(b.reused).toBe(true);expect(b.scriptPath).toBe(a.scriptPath);expect(fs.readFileSync(a.scriptPath)).toEqual(before);expect(fs.readFileSync(path.join(x.ipc,'attachment.json'),'utf8')).toBe(token);expect(fs.readFileSync(x.project,'utf8')).toBe('unchanged');});
 it('discovers a ready watcher before this client attaches, without exposing tokens',async()=>{const x=setup();await x.launcher.prepareAttachment(x.project);publish(x.ipc);const s=discoverSessions(x.config,x.project);expect(s).toHaveLength(1);expect(s[0]).toMatchObject({state:'ready',owner:'self',pid:process.pid});expect(x.launcher.getStatus().state).toBe('stopped');expect(JSON.stringify(s)).not.toContain('token');});
 it('recovers legacy workspace identities across a narrower caller scope',async()=>{const x=setup();await x.launcher.prepareAttachment(x.project);publish(x.ipc);const file=path.join(x.ipc,'attachment.json'),a=JSON.parse(fs.readFileSync(file,'utf8'));delete a.workspaceDir;fs.writeFileSync(file,JSON.stringify(a));const config={...x.config,workspaceDir:path.dirname(x.project)};const s=discoverSessions(config,x.project);expect(s[0].workspaceDir).toBe(x.root);x.launcher.detach();const l=new CodesysLauncher(config);launchers.push(l);await l.attachDiscovered(s[0].workspaceDir);expect(l.getStatus()).toMatchObject({state:'ready',pid:process.pid,sessionId:s[0].sessionId});});
 it('does not enumerate projects outside the configured scope or another profile',async()=>{const x=setup();await x.launcher.prepareAttachment(x.project);publish(x.ipc);expect(discoverSessions({...x.config,profileName:'another'})).toEqual([]);const other=setup();expect(discoverSessions(other.config)).toEqual([]);expect(()=>discoverSessions(other.config,x.project)).toThrow('outside');});
 it('rejects invalid handshakes and retains pending outcomes',async()=>{const x=setup();await x.launcher.prepareAttachment(x.project);publish(x.ipc);fs.writeFileSync(path.join(x.ipc,'ready.signal'),'{}');expect(discoverSessions(x.config)[0].state).toBe('invalid');fs.writeFileSync(path.join(x.ipc,'uncertain.json'),'{}');expect(discoverSessions(x.config)[0].pending).toBe(true);await expect(x.launcher.attach()).rejects.toThrow('mismatch');});
 it('auto-resumes an attached watcher without generating a new bootstrap',async()=>{const x=setup();const a=await x.launcher.prepareAttachment(x.project);publish(x.ipc);x.launcher.detach();const l=new CodesysLauncher(x.config);launchers.push(l);await l.resumeExisting();expect(l.getStatus().state).toBe('ready');expect(fs.existsSync(a.scriptPath)).toBe(true);});
 it('never overwrites an attachment prepared for another project',async()=>{const x=setup();await x.launcher.prepareAttachment(x.project);const other=path.join(x.root,'other.project');fs.writeFileSync(other,'x');await expect(x.launcher.prepareAttachment(other)).rejects.toThrow('No token or script was overwritten');});
});
