import {z} from 'zod';
import * as fs from 'fs';
import {CodesysLauncher} from './launcher';
import {ExecutorProxy} from './executor-proxy';
import {ScriptManager} from './script-manager';
import {ServerConfig} from './types';
import {discoverSessions} from './sessions';
import {parseResultJson} from './result-parser';
import {scriptSucceeded} from './results';

const response=(result:any,isError=false)=>({content:[{type:'text',text:JSON.stringify(result,null,2)}],structuredContent:{result},isError});
export function registerConnectionTools(s:any,launcher:CodesysLauncher|null,executor:ExecutorProxy,manager:ScriptManager,config:ServerConfig) {
  s.tool('get_session_status','Discover existing-IDE sessions within the configured workspace. Distinguishes a ready watcher from this client being connected. No desktop operations, ownership claims, or IDE launches.',
    {projectFilePath:z.string().min(1).optional()},async(args:{projectFilePath?:string})=>response({connected:launcher?.getStatus().state==='ready',client:launcher?.getStatus()??null,sessions:discoverSessions(config,args.projectFilePath),nextAction:'Use connect_to_open_project for the exact project. A ready watcher never needs its bootstrap rerun.'}));
  s.tool('connect_to_open_project','Connect to an already-open project through an existing watcher and verify the IDE project path. If the IDE is empty, the auto-attach agent installs the watcher and this tool opens the requested project in that empty IDE. If a different project is already open, refuses and expects switch_project. Never closes or saves an already-open project and never launches an IDE. If no watcher exists, prepares a reusable one-time script; with --auto-attach the C# agent triggers that script automatically and this call can return connected. Otherwise returns bootstrap_required.',
    {projectFilePath:z.string().min(1),prepareIfNeeded:z.boolean().default(true)},async(args:{projectFilePath:string;prepareIfNeeded:boolean})=>{
      if(!launcher)return response({state:'persistent_mode_required',connected:false,nextAction:'Restart this MCP with --mode persistent --attach-existing --read-only.'},true);
      if(!fs.existsSync(args.projectFilePath))return response({state:'project_not_found',connected:false,verified:false,message:'Project file not found: '+args.projectFilePath,nextAction:'Pass an existing project file inside the configured workspace.'},true);
      let autoAttach: any;
      const sessions=discoverSessions(config,args.projectFilePath);
      const live=sessions.filter(x=>['ready','invalid','incompatible'].includes(x.state));
      if(live.length>1)return response({state:'ambiguous',connected:false,sessions:live,nextAction:'Multiple IDE sessions match. Select the intended session; no IDE was started.'},true);
      if(live.length===1) {
        const candidate=live[0];
        if(candidate.state!=='ready'||candidate.owner==='busy'||candidate.owner==='unknown')return response({state:candidate.owner==='busy'?'owned_by_another_server':candidate.state,connected:false,session:candidate,nextAction:'Reuse the owning MCP service or inspect this session. Do not regenerate the bootstrap or launch another IDE.'},true);
        await launcher.attachDiscovered(candidate.workspaceDir);
      } else {
        try{await launcher.resumeExisting();}
        catch(error) {
          if(/identity|version|mismatch|owns|not ready; no IDE/i.test(String(error)))return response({state:'session_unavailable',connected:false,message:String(error),nextAction:'Inspect the existing session. No bootstrap was overwritten and no IDE was launched.'},true);
          if(sessions.some(x=>x.pending))return response({state:'outcome_unknown',connected:false,sessions,nextAction:'Inspect get_command_status; do not retry or re-bootstrap.'},true);
          if(!args.prepareIfNeeded)return response({state:'bootstrap_required',connected:false,sessions,nextAction:'Call prepare_existing_session once, run its script in the open InoProShop window, then call connect_to_open_project again.'});
          const prepared=await launcher.prepareExisting(args.projectFilePath);
          autoAttach=prepared.autoAttach;
          if(prepared.autoAttach&&prepared.autoAttach.status==='attached'){
            await launcher.attach();
          } else if(prepared.autoAttach){
            return response({state:'auto_attach_failed',connected:false,verified:false,...prepared,
              nextAction:`Auto-attach failed (${prepared.autoAttach.code}: ${prepared.autoAttach.message}). Run scriptPath once via Tools > Scripting > Execute Script File in the open InoProShop window, then call connect_to_open_project again.`},true);
          } else {
            return response({state:'bootstrap_required',connected:false,verified:false,...prepared,nextAction:'Run scriptPath once via Tools > Scripting > Execute Script File in the open InoProShop window, then call connect_to_open_project again.'});
          }
        }
      }
      executor.swapNow(launcher);
      const loadScript=manager.prepareScriptWithHelpers('extended',{PROJECT_FILE_PATH:args.projectFilePath,ACTION:'open_if_empty',ARGS_JSON:'{}'},['_text_utils','ensure_project_open','find_object_by_path','_source_reader']);
      const loadRaw=await launcher.executeScript(loadScript),loadParsed=parseResultJson(loadRaw.output);
      if(!scriptSucceeded(loadRaw)||!loadParsed.ok)return response({state:'project_open_failed',connected:false,sessionAttached:true,verified:false,message:loadRaw.output+'\n'+loadRaw.error,nextAction:'The watcher is attached. Open the project explicitly with switch_project or open_project, then retry.'},true);
      const projectLoad:any=loadParsed.data;
      const script=manager.prepareScriptWithHelpers('extended',{PROJECT_FILE_PATH:args.projectFilePath,ACTION:'context',ARGS_JSON:JSON.stringify(args)},['_text_utils','require_project_open','find_object_by_path']);
      const raw=await launcher.executeScript(script),parsed=parseResultJson(raw.output);
      if(!scriptSucceeded(raw)||!parsed.ok)return response({state:'project_verification_failed',connected:false,sessionAttached:true,verified:false,message:raw.output+'\n'+raw.error,nextAction:'Inspect the actual project in this IDE; the requested project load was attempted.'},true);
      return response({state:'connected',connected:true,verified:true,project:parsed.data,session:launcher.getStatus(),projectLoad,openedFromEmpty:projectLoad.opened===true,
        ...(autoAttach?{autoAttach}:{}),nextAction:projectLoad.opened===true?'Project was opened in the empty IDE and verified. Read structure/code directly. Reuse this connection; do not rerun the bootstrap.':'Read structure/code directly. Reuse this connection; do not rerun the bootstrap.'});
    });
}
