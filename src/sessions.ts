import * as fs from 'fs';
import * as path from 'path';
import * as os from 'os';
import {LauncherConfig} from './types';
import {WATCHER_VERSION} from './protocol';
import {workspacePath} from './policy';
import {sessionIdentity} from './launcher';
import { sessionRootDir } from './session-root';

export type SessionSummary = {
  sessionId:string; ipcDir:string; workspaceDir:string; projectFilePath:string;
  state:'ready'|'prepared'|'stale'|'incompatible'|'invalid';
  pid:number|null; version:string|null; ownerPid:number|null;
  owner:'free'|'self'|'busy'|'unknown'; pending:boolean; reason:string;
};
export function processAlive(pid:unknown):boolean {
  if(!Number.isInteger(pid)||Number(pid)<=0)return false;
  try{process.kill(Number(pid),0);return true;}catch(e:any){return e.code==='EPERM';}
}
function json(file:string):any {try{return JSON.parse(fs.readFileSync(file,'utf8'));}catch{return null;}}
const same=(a:string,b:string)=>path.resolve(a).toLowerCase()===path.resolve(b).toLowerCase();

/** Inspect only locally prepared attachments within the caller's project scope. Never returns tokens. */
export function discoverSessions(config:LauncherConfig, projectFilePath?:string):SessionSummary[] {
  const root=sessionRootDir();
  if(!fs.existsSync(root))return [];
  const wanted=projectFilePath?workspacePath(projectFilePath,config.workspaceDir):undefined;
  const result:SessionSummary[]=[];
  for(const id of fs.readdirSync(root)) {
    if(!/^[a-f0-9]{24}$/.test(id))continue;
    const dir=path.join(root,id);
    try{if(!fs.lstatSync(dir).isDirectory()||fs.lstatSync(dir).isSymbolicLink())continue;}catch{continue;}
    const prepared=json(path.join(dir,'attachment.json'));
    if(!prepared||typeof prepared.projectFilePath!=='string'||prepared.identity!==id||!prepared.token)continue;
    let project:string;
    try{project=workspacePath(prepared.projectFilePath,config.workspaceDir);}catch{continue;}
    if(wanted&&!same(project,wanted))continue;
    // Legacy bootstraps did not record workspace/exe/profile. Recover only a workspace
    // whose identity hashes to this exact session, never accept an unbound ready file.
    const candidates:string[]=[config.workspaceDir];
    if(typeof prepared.workspaceDir==='string')candidates.push(prepared.workspaceDir);
    let ancestor=path.dirname(project);
    while(true){candidates.push(ancestor);const next=path.dirname(ancestor);if(next===ancestor)break;ancestor=next;}
    const workspace=candidates.find(w=>{try{return sessionIdentity({...config,workspaceDir:w})===id;}catch{return false;}});
    if(!workspace)continue;
    const meta=json(path.join(dir,'session.json')),ready=json(path.join(dir,'ready.signal'));
    const lock=json(dir+'.owner.json');
    const owner=fs.existsSync(dir+'.owner.json')&&!lock?'unknown':
      processAlive(lock?.pid)?lock.pid===process.pid?'self':'busy':'free';
    const summary:SessionSummary={sessionId:id,ipcDir:dir,workspaceDir:workspace,projectFilePath:project,
      state:'prepared',pid:Number.isInteger(meta?.pid)?meta.pid:null,version:meta?.version??null,
      ownerPid:Number.isInteger(lock?.pid)?lock.pid:null,owner,pending:fs.existsSync(path.join(dir,'uncertain.json')),reason:'Run the prepared script once in the already-open IDE.'};
    if(meta&&processAlive(meta.pid)) {
      if(meta.version!==WATCHER_VERSION){summary.state='incompatible';summary.reason='A live watcher has a different protocol version. Leave the IDE intact.';}
      else if(meta.identity!==id||!meta.attached||meta.token!==prepared.token||ready?.sessionToken!==meta.token||ready?.pid!==meta.pid||ready?.version!==meta.version){summary.state='invalid';summary.reason='Live session metadata or ready handshake does not match. Do not re-bootstrap.';}
      else if(fs.existsSync(path.join(dir,'terminate.signal'))){summary.state='stale';summary.reason='The watcher was stopped; no automatic IDE restart.';}
      else {summary.state='ready';summary.reason='Existing watcher can be reused; do not rerun the script.';}
    } else if(meta){summary.state='stale';summary.reason='The previous IDE process is not alive.';}
    // Retained dispatch/result files also mean an outcome must be checked before proceeding.
    for(const folder of ['commands','results'])try{if(fs.readdirSync(path.join(dir,folder)).some(n=>/\.(command|running|result)\.json$/.test(n)))summary.pending=true;}catch{}
    result.push(summary);
  }
  return result.sort((a,b)=>a.sessionId.localeCompare(b.sessionId));
}
