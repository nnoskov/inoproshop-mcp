"""Host-independent tests for extended.py task-call and project-switch actions."""
import contextlib
import io
import json
import os
import re
import sys
import tempfile
import types
import unittest
from pathlib import Path
from unittest.mock import patch

SCRIPTS = Path(__file__).resolve().parents[1] / 'src' / 'scripts'


def render(name, params):
    def sub(m):
        text = str(params[m[1]])
        return text.replace('\\', '\\\\').replace('"', '\\"').replace("'", "\\'").replace('\n', '\\n').replace('\r', '\\r').replace('\t', '\\t')
    return re.sub(r'\{([A-Z][A-Z0-9_]*)\}', sub, (SCRIPTS / name).read_text(encoding='utf8'))


def run_extended(action, args, env, results, module=None):
    class Capture(io.StringIO):
        _mcp_unicode_output = True
    out = Capture()
    base = {'unicode': str, '_to_unicode': str, 'emit_result': results.append}
    base.update(env)
    with patch.dict(sys.modules, {'scriptengine': module or types.ModuleType('scriptengine')}):
        with contextlib.redirect_stdout(out):
            try:
                exec(compile(render('extended.py', {'ACTION': action, 'ARGS_JSON': json.dumps(args)}), 'extended.py', 'exec'), base)
                code = 0
            except SystemExit as e:
                code = e.code
    return code, out.getvalue()


class CallNode:
    def __init__(self, task, name):
        self.task = task
        self._name = name

    def get_name(self):
        return self._name

    def remove(self):
        self.task.children.remove(self)


class PousList:
    def __init__(self, task):
        self.task = task

    def __iter__(self):
        return iter([c.get_name() for c in list(self.task.children)])

    def add(self, name):
        self.task.children.append(CallNode(self.task, name))

    def replace(self, idx, name):
        if self.task.fail_replace_at == idx:
            raise RuntimeError('injected replace failure')
        self.task.children[idx]._name = name

    def remove(self, name):
        # Mirrors InoProShop: ScriptPouObjectList.remove() is a silent no-op.
        return None


class Task:
    fail_replace_at = -1

    def __init__(self, name):
        self._name = name
        self.children = []
        self.pous = PousList(self)
        self.interval = '10'
        self.interval_unit = 'ms'
        self.priority = '1'
        self.kind_of_task = 'Cyclic'

    def get_name(self):
        return self._name

    def get_children(self, recursive):
        return list(self.children)


class TaskConfig:
    def __init__(self, tasks):
        self.tasks = tasks
        self.is_task_configuration = True

    def get_children(self, recursive):
        return list(self.tasks)


class App:
    def __init__(self, tasks, pou_names):
        self.tc = TaskConfig(tasks)
        self.pou_names = pou_names
        self.is_task_configuration = False

    def get_children(self, recursive):
        return [self.tc]

    def find(self, name, recursive):
        return [name] if name in self.pou_names else []


class Project:
    def __init__(self, app):
        self.app = app
        self.saves = 0

    def save(self):
        self.saves += 1


def make_task_env(initial, pou_names):
    task = Task('MainTask')
    for name in initial:
        task.pous.add(name)
    app = App([task], pou_names)
    project = Project(app)
    env = {
        'PROJECT_FILE_PATH': 'test.project',
        'ensure_project_open': lambda _: project,
        'require_project_open': lambda _: project,
        'find_object_by_path_robust': lambda proj, path, kind: app,
    }
    return task, app, project, env


def call_names(task):
    return [c.get_name() for c in task.children]


class SetTaskPousTests(unittest.TestCase):
    def run_action(self, initial, desired, pou_names, fail_replace_at=-1):
        task, app, project, env = make_task_env(initial, pou_names)
        task.fail_replace_at = fail_replace_at
        results = []
        code, output = run_extended('set_task_pous', {
            'applicationPath': 'Application', 'taskName': 'MainTask', 'pous': desired,
        }, env, results)
        return code, output, results, task, project

    def test_adds_removes_and_reorders_with_readback(self):
        code, output, results, task, project = self.run_action(
            ['PLC_PRG', 'OTHER'], ['OTHER', 'NEW1'], ['PLC_PRG', 'OTHER', 'NEW1'])
        self.assertEqual(code, 0, output)
        self.assertIn('SCRIPT_SUCCESS', output)
        self.assertEqual(call_names(task), ['OTHER', 'NEW1'])
        data = results[-1]
        self.assertTrue(data['changed'])
        self.assertEqual(data['previousPous'], ['PLC_PRG', 'OTHER'])
        self.assertEqual(data['pous'], ['OTHER', 'NEW1'])
        self.assertTrue(data['verification']['readbackMatches'])
        self.assertEqual(data['task']['pous'], ['OTHER', 'NEW1'])
        self.assertEqual(project.saves, 1)

    def test_noop_keeps_list_and_does_not_save(self):
        code, output, results, task, project = self.run_action(['PLC_PRG'], ['PLC_PRG'], ['PLC_PRG'])
        self.assertEqual(code, 0, output)
        self.assertFalse(results[-1]['changed'])
        self.assertEqual(call_names(task), ['PLC_PRG'])
        self.assertEqual(project.saves, 0)

    def test_rejects_unresolved_pou_before_mutation(self):
        code, output, results, task, project = self.run_action(['PLC_PRG'], ['MISSING'], ['PLC_PRG'])
        self.assertEqual(code, 1)
        self.assertIn('POU not found', output)
        self.assertEqual(call_names(task), ['PLC_PRG'])
        self.assertEqual(project.saves, 0)
        self.assertEqual(results, [])

    def test_rejects_duplicate_names(self):
        code, output, results, task, project = self.run_action(
            ['PLC_PRG'], ['PLC_PRG', 'PLC_PRG'], ['PLC_PRG'])
        self.assertEqual(code, 1)
        self.assertIn('Duplicate POU names', output)
        self.assertEqual(call_names(task), ['PLC_PRG'])
        self.assertEqual(project.saves, 0)

    def test_rolls_back_original_order_when_reorder_fails(self):
        code, output, results, task, project = self.run_action(
            ['A', 'B'], ['B', 'A'], ['A', 'B'], fail_replace_at=0)
        self.assertEqual(code, 1)
        self.assertIn('rollback', output.lower())
        self.assertEqual(call_names(task), ['A', 'B'])
        self.assertEqual(project.saves, 1)

    def test_clears_calls_with_empty_list(self):
        code, output, results, task, project = self.run_action(
            ['PLC_PRG', 'OTHER'], [], ['PLC_PRG', 'OTHER'])
        self.assertEqual(code, 0, output)
        self.assertEqual(call_names(task), [])
        self.assertEqual(results[-1]['pous'], [])


class Flags:
    NoUpdates = 1
    SilentMode = 2


class ProjFile:
    def __init__(self, path, owner):
        self.path = path
        self.owner = owner
        self.save_count = 0
        self.close_count = 0

    def save(self):
        self.save_count += 1

    def close(self):
        self.close_count += 1
        if self.owner.primary is self:
            self.owner.primary = None


class Projects:
    def __init__(self, primary=None, target_factory=None):
        self.primary = primary
        self.target_factory = target_factory or (lambda path: ProjFile(path, self))
        self.calls = []
        self.fail_open = None

    def open(self, path, update_flags=None):
        self.calls.append((path, update_flags))
        if self.fail_open:
            raise RuntimeError(self.fail_open)
        self.primary = self.target_factory(path)
        return self.primary


class SwitchProjectTests(unittest.TestCase):
    def make_env(self, td, target_dir):
        flags = types.ModuleType('scriptengine')
        projects = Projects()
        flags.projects = projects
        flags.VersionUpdateFlags = Flags
        return projects, flags

    def test_saves_closes_and_opens_target(self):
        with tempfile.TemporaryDirectory() as td:
            a_path = os.path.join(td, 'a.project')
            b_path = os.path.join(td, 'b.project')
            Path(a_path).write_text('a', encoding='utf8')
            Path(b_path).write_text('b', encoding='utf8')
            projects = Projects()
            a = ProjFile(a_path, projects)
            projects.primary = a
            mod = types.ModuleType('scriptengine')
            mod.projects = projects
            mod.VersionUpdateFlags = Flags
            results = []
            code, output = run_extended('switch_project', {'save': True}, {'PROJECT_FILE_PATH': b_path}, results, mod)
            self.assertEqual(code, 0, output)
            data = results[-1]
            self.assertTrue(data['switched'])
            self.assertEqual(data['previousProjectFilePath'], a_path)
            self.assertEqual(os.path.normcase(os.path.abspath(data['projectFilePath'])), os.path.normcase(os.path.abspath(b_path)))
            self.assertEqual(a.save_count, 1)
            self.assertEqual(a.close_count, 1)
            self.assertIsNotNone(projects.primary)
            self.assertEqual(os.path.normcase(os.path.abspath(projects.primary.path)), os.path.normcase(os.path.abspath(b_path)))

    def test_same_project_is_noop(self):
        with tempfile.TemporaryDirectory() as td:
            a_path = os.path.join(td, 'a.project')
            Path(a_path).write_text('a', encoding='utf8')
            projects = Projects()
            a = ProjFile(a_path, projects)
            projects.primary = a
            mod = types.ModuleType('scriptengine')
            mod.projects = projects
            mod.VersionUpdateFlags = Flags
            results = []
            code, output = run_extended('switch_project', {}, {'PROJECT_FILE_PATH': a_path}, results, mod)
            self.assertEqual(code, 0, output)
            self.assertFalse(results[-1]['switched'])
            self.assertEqual(a.save_count, 0)
            self.assertEqual(a.close_count, 0)
            self.assertIs(projects.primary, a)

    def test_missing_target_keeps_current_project_open(self):
        with tempfile.TemporaryDirectory() as td:
            a_path = os.path.join(td, 'a.project')
            missing = os.path.join(td, 'missing.project')
            Path(a_path).write_text('a', encoding='utf8')
            projects = Projects()
            a = ProjFile(a_path, projects)
            projects.primary = a
            mod = types.ModuleType('scriptengine')
            mod.projects = projects
            mod.VersionUpdateFlags = Flags
            results = []
            code, output = run_extended('switch_project', {}, {'PROJECT_FILE_PATH': missing}, results, mod)
            self.assertEqual(code, 1)
            self.assertIn('not found', output)
            self.assertEqual(a.save_count, 0)
            self.assertEqual(a.close_count, 0)
            self.assertIs(projects.primary, a)

    def test_reports_open_failure_after_close(self):
        with tempfile.TemporaryDirectory() as td:
            a_path = os.path.join(td, 'a.project')
            b_path = os.path.join(td, 'b.project')
            Path(a_path).write_text('a', encoding='utf8')
            Path(b_path).write_text('b', encoding='utf8')
            projects = Projects()
            a = ProjFile(a_path, projects)
            projects.primary = a
            projects.fail_open = 'locked project'
            mod = types.ModuleType('scriptengine')
            mod.projects = projects
            mod.VersionUpdateFlags = Flags
            results = []
            code, output = run_extended('switch_project', {}, {'PROJECT_FILE_PATH': b_path}, results, mod)
            self.assertEqual(code, 1)
            self.assertIn('after the previous project was closed', output)
            self.assertEqual(a.close_count, 1)

    def test_verifies_primary_after_open(self):
        with tempfile.TemporaryDirectory() as td:
            a_path = os.path.join(td, 'a.project')
            b_path = os.path.join(td, 'b.project')
            wrong_path = os.path.join(td, 'wrong.project')
            for p in (a_path, b_path, wrong_path):
                Path(p).write_text('x', encoding='utf8')
            projects = Projects()
            a = ProjFile(a_path, projects)
            projects.primary = a
            projects.target_factory = lambda path: ProjFile(wrong_path, projects)
            mod = types.ModuleType('scriptengine')
            mod.projects = projects
            mod.VersionUpdateFlags = Flags
            results = []
            code, output = run_extended('switch_project', {}, {'PROJECT_FILE_PATH': b_path}, results, mod)
            self.assertEqual(code, 1)
            self.assertIn('verification failed', output)


class OpenIfEmptyTests(unittest.TestCase):
    def make_env(self, primary=None):
        projects = Projects(primary)
        mod = types.ModuleType('scriptengine')
        mod.projects = projects
        mod.VersionUpdateFlags = Flags
        return projects, mod

    def test_opens_target_when_no_primary(self):
        with tempfile.TemporaryDirectory() as td:
            target = os.path.join(td, 'new.project')
            Path(target).write_text('x', encoding='utf8')
            projects, mod = self.make_env()
            results = []
            code, output = run_extended('open_if_empty', {}, {'PROJECT_FILE_PATH': target}, results, mod)
            self.assertEqual(code, 0, output)
            self.assertTrue(results[-1]['opened'])
            self.assertFalse(results[-1]['alreadyOpen'])
            self.assertIsNone(results[-1]['previousProjectFilePath'])
            self.assertEqual(os.path.normcase(os.path.abspath(projects.primary.path)), os.path.normcase(os.path.abspath(target)))
            self.assertEqual(len(projects.calls), 1)

    def test_same_project_is_noop(self):
        with tempfile.TemporaryDirectory() as td:
            target = os.path.join(td, 'same.project')
            Path(target).write_text('x', encoding='utf8')
            projects, mod = self.make_env()
            a = ProjFile(target, projects)
            projects.primary = a
            results = []
            code, output = run_extended('open_if_empty', {}, {'PROJECT_FILE_PATH': target}, results, mod)
            self.assertEqual(code, 0, output)
            self.assertFalse(results[-1]['opened'])
            self.assertTrue(results[-1]['alreadyOpen'])
            self.assertEqual(len(projects.calls), 0)
            self.assertEqual(a.save_count, 0)
            self.assertEqual(a.close_count, 0)

    def test_refuses_different_primary_project_without_saving_or_closing(self):
        with tempfile.TemporaryDirectory() as td:
            a_path = os.path.join(td, 'a.project')
            b_path = os.path.join(td, 'b.project')
            Path(a_path).write_text('a', encoding='utf8')
            Path(b_path).write_text('b', encoding='utf8')
            projects, mod = self.make_env()
            a = ProjFile(a_path, projects)
            projects.primary = a
            results = []
            code, output = run_extended('open_if_empty', {}, {'PROJECT_FILE_PATH': b_path}, results, mod)
            self.assertEqual(code, 1)
            self.assertIn('different project', output)
            self.assertEqual(len(projects.calls), 0)
            self.assertIs(projects.primary, a)
            self.assertEqual(a.save_count, 0)
            self.assertEqual(a.close_count, 0)

    def test_missing_target_fails_before_open(self):
        with tempfile.TemporaryDirectory() as td:
            missing = os.path.join(td, 'missing.project')
            projects, mod = self.make_env()
            results = []
            code, output = run_extended('open_if_empty', {}, {'PROJECT_FILE_PATH': missing}, results, mod)
            self.assertEqual(code, 1)
            self.assertIn('not found', output)
            self.assertEqual(len(projects.calls), 0)

    def test_reports_open_failure_on_empty(self):
        with tempfile.TemporaryDirectory() as td:
            target = os.path.join(td, 'a.project')
            Path(target).write_text('a', encoding='utf8')
            projects, mod = self.make_env()
            projects.fail_open = 'locked project'
            results = []
            code, output = run_extended('open_if_empty', {}, {'PROJECT_FILE_PATH': target}, results, mod)
            self.assertEqual(code, 1)
            self.assertIn('empty IDE', output)
            self.assertIsNone(projects.primary)

    def test_verifies_primary_after_open(self):
        with tempfile.TemporaryDirectory() as td:
            target = os.path.join(td, 'target.project')
            wrong = os.path.join(td, 'wrong.project')
            Path(target).write_text('x', encoding='utf8')
            Path(wrong).write_text('x', encoding='utf8')
            projects, mod = self.make_env()
            projects.target_factory = lambda path: ProjFile(wrong, projects)
            results = []
            code, output = run_extended('open_if_empty', {}, {'PROJECT_FILE_PATH': target}, results, mod)
            self.assertEqual(code, 1)
            self.assertIn('verification failed', output)


if __name__ == '__main__':
    unittest.main()
