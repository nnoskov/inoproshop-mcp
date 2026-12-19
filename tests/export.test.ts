import {describe,it,expect,afterEach} from 'vitest';
import * as fs from 'fs';
import * as path from 'path';
import * as os from 'os';
import {exportProjectSources,parseAllPouCodeOutput,projectNameFromPath,safeExportSegment} from '../src/export';
import {toolAllowed} from '../src/policy';
import type {ServerConfig} from '../src/types';

const dirs:string[]=[];
function temp(){const p=fs.mkdtempSync(path.join(os.tmpdir(),'inoproshop-export-test-'));dirs.push(p);return p;}
afterEach(()=>{for(const p of dirs.splice(0)){if(!path.basename(p).startsWith('inoproshop-export-test-'))throw new Error('Unsafe test cleanup');fs.rmSync(p,{recursive:true,force:true});}});
const baseConfig=(workspaceDir:string):ServerConfig=>({codesysPath:process.execPath,profileName:'Test',workspaceDir,autoLaunch:false,keepAlive:true,
  timeoutMs:60000,verbose:false,debug:false,mode:'persistent'});

describe('ST source export',()=>{
  it('mirrors the tree into ST files with manifest and graphical sidecar, then removes stale files',()=>{
    const workspace=temp();
    const exportRoot=path.join(temp(),'new','root');
    const projectFile=path.join(workspace,'Мой проект.project');
    const entries=[
      {path:'Application/PLC_PRG',type:'Program',declaration:'PROGRAM PLC_PRG\nVAR\n  x : INT;\nEND_VAR',
        implementation:'x := x + 1;\n',implementationKind:'textual',coverage:{complete:true},hash:'h1'},
      {path:'Application/GVL',type:'GlobalVariableList',declaration:'VAR_GLOBAL\n  y : BOOL;\nEND_VAR',
        implementation:'',implementationKind:'declaration_only',coverage:{complete:true},hash:'h2'},
      {path:'Application/FB_中文',type:'FunctionBlock',declaration:'FUNCTION_BLOCK FB_中文',
        implementation:'',implementationKind:'graphical',graphical:{format:'codesys_native',tree:{tag:'x'},networks:[{index:1,title:'N1'}]},
        coverage:{complete:true,note:'raw'},hash:'h3'},
    ];
    const summary=exportProjectSources({exportRoot,projectFilePath:projectFile,entries,exportedAt:'2026-01-01T00:00:00.000Z'});
    expect(summary.projectName).toBe('Мой проект');
    const exportDir=path.join(exportRoot,'Мой проект');
    expect(summary.exportDirectory).toBe(exportDir);
    expect(fs.existsSync(path.join(exportDir,'Application','PLC_PRG.st'))).toBe(true);

    const plc=fs.readFileSync(path.join(exportDir,'Application','PLC_PRG.st'),'utf8');
    expect(plc).toContain('PROGRAM PLC_PRG');
    expect(plc).toContain('x := x + 1;');
    expect(plc).toContain('Object: Application/PLC_PRG');

    const gvl=fs.readFileSync(path.join(exportDir,'Application','GVL.st'),'utf8');
    expect(gvl).toContain('VAR_GLOBAL');
    expect(gvl).not.toContain('----- Implementation -----');

    const fb=fs.readFileSync(path.join(exportDir,'Application','FB_中文.st'),'utf8');
    expect(fb).toContain('Graphical/native implementation: see Application/FB_中文.graphical.json');
    const sidecar=JSON.parse(fs.readFileSync(path.join(exportDir,'Application','FB_中文.graphical.json'),'utf8'));
    expect(sidecar.networks[0].title).toBe('N1');

    const manifest=JSON.parse(fs.readFileSync(summary.manifestPath,'utf8'));
    expect(manifest.schemaVersion).toBe(1);
    expect(manifest.projectName).toBe('Мой проект');
    expect(manifest.exportedAt).toBe('2026-01-01T00:00:00.000Z');
    expect(manifest.objects).toHaveLength(3);
    expect(manifest.objects.find((item:any)=>item.path==='Application/FB_中文')).toMatchObject({
      file:'Application/FB_中文.st',graphicalFile:'Application/FB_中文.graphical.json',hash:'h3'});
    expect(manifest.summary).toMatchObject({objects:3,files:4,incomplete:[],graphical:['Application/FB_中文']});
    expect(summary.files).toHaveLength(4);

    const second=exportProjectSources({exportRoot,projectFilePath:projectFile,entries:[entries[0]],exportedAt:'2026-01-02T00:00:00.000Z'});
    expect(second.removed.sort()).toEqual(['Application/FB_中文.graphical.json','Application/FB_中文.st','Application/GVL.st'].sort());
    expect(fs.existsSync(path.join(exportDir,'Application','GVL.st'))).toBe(false);
    expect(fs.existsSync(path.join(exportDir,'Application','FB_中文.st'))).toBe(false);
    expect(fs.existsSync(path.join(exportDir,'Application','FB_中文.graphical.json'))).toBe(false);
    expect(fs.existsSync(path.join(exportDir,'Application','PLC_PRG.st'))).toBe(true);
  });

  it('keeps sanitized and case-colliding names inside the project export directory',()=>{
    const workspace=temp(),exportRoot=temp();
    const entries=[
      {path:'../../Outside',type:'Program',declaration:'x',implementation:'',implementationKind:'unverified_nontextual',
        coverage:{complete:false,reason:'no native export *)'}},
      {path:'Application/Foo',type:'Program',declaration:'dF',implementation:'Foo body',implementationKind:'textual',coverage:{complete:true}},
      {path:'Application/foo',type:'Program',declaration:'df',implementation:'lower body',implementationKind:'textual',coverage:{complete:true}},
    ];
    const summary=exportProjectSources({exportRoot,projectFilePath:path.join(workspace,'P.project'),entries});
    expect(summary.objects).toBe(3);
    expect(summary.incomplete).toEqual([{path:'../../Outside',reason:'no native export *)'}]);
    for(const file of summary.files){
      const absolute=path.resolve(exportRoot,'P',file);
      expect(absolute).toContain(path.join(exportRoot,'P')+path.sep);
      expect(fs.existsSync(absolute)).toBe(true);
    }
    expect(fs.existsSync(path.join(exportRoot,'Outside.st'))).toBe(false);
    const stFiles=summary.files.filter((file)=>file.endsWith('.st'));
    expect(new Set(stFiles.map((file)=>file.toLowerCase())).size).toBe(3);
    const contents=stFiles.map((file)=>fs.readFileSync(path.join(exportRoot,'P',file),'utf8'));
    expect(contents.some((text)=>text.includes('Foo body'))).toBe(true);
    expect(contents.some((text)=>text.includes('lower body'))).toBe(true);
    const warning=contents.find((text)=>text.includes('Object: ../../Outside'))!;
    expect(warning).toContain('WARNING: source coverage is incomplete: no native export * )');
  });

  it('parses framed POU output and rejects malformed payloads',()=>{
    const entries=[{path:'Application/P',declaration:'d'}];
    const output='log\n### ALL_POU_CODE_START ###\n'+JSON.stringify(entries)+'\n### ALL_POU_CODE_END ###\nSCRIPT_SUCCESS: x';
    expect(parseAllPouCodeOutput(output)).toEqual(entries);
    expect(()=>parseAllPouCodeOutput('no markers')).toThrow('Could not parse');
    expect(()=>parseAllPouCodeOutput('### ALL_POU_CODE_START ###\n{}\n### ALL_POU_CODE_END ###')).toThrow('not an array');
    expect(()=>parseAllPouCodeOutput('### ALL_POU_CODE_START ###\n[{"path": 1}]\n### ALL_POU_CODE_END ###')).toThrow('invalid source entry');
  });

  it('enables the export tool only when --export-root is configured, including read-only mode',()=>{
    const base=baseConfig(temp());
    expect(toolAllowed('export_project_sources',base)).toBe(false);
    expect(toolAllowed('export_project_sources',{...base,exportRoot:temp()})).toBe(true);
    expect(toolAllowed('export_project_sources',{...base,exportRoot:temp(),readOnly:true})).toBe(true);
    expect(projectNameFromPath('C:/x/Мой.Проект.project')).toBe('Мой.Проект');
    expect(projectNameFromPath('C:/x/中文.project')).toBe('中文');
    expect(safeExportSegment('a:b')).toBe('a_b');
    expect(safeExportSegment('CON')).toBe('_CON');
  });
});
