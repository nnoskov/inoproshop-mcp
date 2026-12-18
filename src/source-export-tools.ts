import * as path from 'path';
import { z } from 'zod';
import { ScriptManager } from './script-manager';
import { ScriptExecutor, ServerConfig } from './types';
import { workspacePath, exportPath } from './policy';
import { scriptSucceeded } from './results';
import { parseSourceExportPayload, writeSourceExport } from './source-export';

export function registerSourceExportTools(
  s: any,
  manager: ScriptManager,
  executor: ScriptExecutor,
  config: ServerConfig,
) {
  s.tool(
    'export_project_sources',
    'Read the open Application source tree (declarations, implementations, native graphical XML) from current IDE memory and write it to a folder in the Source ST layout. Never saves, opens or switches the project. Output must be inside the workspace or a directory configured with --export-root; refuses a non-empty output folder unless overwrite=true.',
    {
      projectFilePath: z.string().min(1).describe('Path to the project file; it must be the currently-open project.'),
      outputDirectory: z.string().min(1).describe('Directory to write (absolute or relative to the workspace). It must resolve inside the workspace or an --export-root and must not contain the project file.'),
      applicationPath: z.string().min(1).default('Application').describe('Application path, for example Application or Device/Plc Logic/Application.'),
      overwrite: z.boolean().default(false).describe('Allow writing into a non-empty output directory. Existing files at generated paths are replaced; stale files are not deleted.'),
    },
    async (args: {
      projectFilePath: string;
      outputDirectory: string;
      applicationPath?: string;
      overwrite?: boolean;
    }) => {
      const project = workspacePath(args.projectFilePath, config.workspaceDir);
      const output = exportPath(args.outputDirectory, config);
      const relativeProject = path.relative(output, project);
      if (relativeProject === '' || (!relativeProject.startsWith('..' + path.sep) && relativeProject !== '..' && !path.isAbsolute(relativeProject))) {
        throw new Error('Output directory must not be the project directory or contain the project file.');
      }

      const applicationPath = args.applicationPath || 'Application';
      const script = manager.prepareScriptWithHelpers(
        'export_project_sources',
        { PROJECT_FILE_PATH: project, APPLICATION_PATH: applicationPath },
        ['_text_utils', '_source_reader', 'require_project_open', 'find_object_by_path'],
      );
      const result = await executor.executeScript(script, 180_000);
      if (!scriptSucceeded(result)) {
        return {
          content: [{
            type: 'text' as const,
            text: `Source export failed. Output:\n${result.output}${result.error ? '\nError: ' + result.error : ''}`,
          }],
          isError: true,
        };
      }

      let payload;
      try {
        payload = parseSourceExportPayload(result.output);
      } catch (error) {
        const message = error instanceof Error ? error.message : String(error);
        return {
          content: [{
            type: 'text' as const,
            text: `Source export result is invalid: ${message}\n${result.output}`,
          }],
          isError: true,
        };
      }

      const written = writeSourceExport(payload, output, { overwrite: args.overwrite === true });
      const summary = {
        projectFilePath: project,
        applicationPath: payload.applicationPath || applicationPath,
        exportedAtUTC: payload.exportedAtUTC || null,
        sourceScope: payload.sourceScope || null,
        projectSaved: payload.projectSaved === true,
        ...written,
      };
      return {
        content: [{ type: 'text' as const, text: JSON.stringify(summary, null, 2) }],
        structuredContent: { result: summary },
        isError: false,
      };
    },
  );
}
