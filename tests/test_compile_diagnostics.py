"""Exercise late compiler-category discovery; mocks are not a PLC runtime."""
import json
import types
import unittest
from test_scripts import run_script

BUILD = '97f48d64-a2a3-4856-b640-75c046e37ea9'

class CompileDiagnosticsTests(unittest.TestCase):
    def execute(self, build_messages, activate=True, refresh_fails=False):
        built = [False]
        def build(): built[0] = True
        def categories():
            if built[0] and refresh_fails: raise RuntimeError('enumeration unavailable')
            return ['script', BUILD] if built[0] and activate else ['script']
        def messages(category):
            return build_messages if category == BUILD else []
        system = types.SimpleNamespace(get_message_categories=categories,
            get_message_objects=messages, clear_messages=lambda _:None,
            get_message_category_description=lambda c:c)
        app = types.SimpleNamespace(get_name=lambda:'Application', clean=lambda:None, build=build)
        project = types.SimpleNamespace(active_application=app, dirty=False)
        return run_script('compile_project.py', {}, {
            'PROJECT_FILE_PATH':'test.project','ensure_project_open':lambda _:project,
            '_json_default':str}, types.SimpleNamespace(system=system))

    def test_error_in_category_activated_by_build_is_reported(self):
        code, out = self.execute([types.SimpleNamespace(severity='Error',text='需要标识符',position_text='DUT / 10行')])
        self.assertEqual(code,0)
        data=json.loads(out.split('### COMPILE_MESSAGES_START ###\n')[1].split('\n### COMPILE_MESSAGES_END ###')[0])
        self.assertEqual(data[0]['severity'],'error')
        self.assertEqual(data[0]['text'],'需要标识符')
        self.assertEqual(data[0]['positionText'],'DUT / 10行')

    def test_script_category_empty_cannot_certify_build(self):
        code,out=self.execute([],activate=False)
        self.assertEqual(code,1)
        self.assertIn('No Build-category diagnostics',out)

    def test_empty_build_category_cannot_certify_build(self):
        code,out=self.execute([])
        self.assertEqual(code,1)
        self.assertIn('No Build-category diagnostics',out)

    def test_success_with_actual_build_messages(self):
        code,out=self.execute([types.SimpleNamespace(severity='Text',text='Build complete')])
        self.assertEqual(code,0)
        self.assertIn('SCRIPT_SUCCESS',out)

    def test_failed_refresh_does_not_claim_success(self):
        code,out=self.execute([],refresh_fails=True)
        self.assertEqual(code,1)
        self.assertNotIn('SCRIPT_SUCCESS',out)

if __name__ == '__main__': unittest.main()
