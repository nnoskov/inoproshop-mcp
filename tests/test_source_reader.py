"""Synthetic native-source tests; no IDE, project writes or external library required."""
import hashlib
import pathlib
import types
import unittest

SCRIPTS = pathlib.Path(__file__).resolve().parents[1] / 'src/scripts'
NATIVE = '''<ExportFile><Single Name="Object"><Single Name="Implementation"><List2 Name="NetworkList">
<Single><Single Name="Title">Auto</Single><Single Name="OutCommented">False</Single><List2 Name="NetworkItems"><Single>
<Single Name="InputItems"><Single Name="Operand">Enable</Single><Single Name="Flags">1</Single></Single>
<Single Name="STSnippet"><Single Name="TextDocument"><Array Name="TextLines"><Single><Single Name="Id">123</Single><Single Name="Text">IF Done THEN Step := 10; END_IF;</Single></Single></Array></Single></Single>
</Single></List2></Single></List2></Single></Single></ExportFile>'''


class SourceReaderTests(unittest.TestCase):
    def setUp(self):
        self.env = {'unicode': str, '_to_unicode': lambda s: s.decode('utf8') if isinstance(s, bytes) else str(s) if s is not None else ''}
        exec((SCRIPTS / '_source_reader.py').read_text(encoding='utf8'), self.env)
        self.read = self.env['_read_source_object']
        self.exported = []

    def obj(self, native=NATIVE, implementation='', declaration='FUNCTION_BLOCK 工位'):
        def export_native(destination, recursive):
            self.exported.append(destination)
            pathlib.Path(destination).write_text(native, encoding='utf8')
        return types.SimpleNamespace(textual_declaration=types.SimpleNamespace(text=declaration),
                                     textual_implementation=types.SimpleNamespace(text=implementation), export_native=export_native)

    def test_text_hash_remains_compatible_and_does_not_export(self):
        result = self.read(self.obj(implementation='x := TRUE;'), 'App/P')
        self.assertEqual(result['implementationKind'], 'textual')
        self.assertEqual(result['hash'], hashlib.sha256('FUNCTION_BLOCK 工位\0x := TRUE;'.encode()).hexdigest())
        self.assertEqual(self.exported, [])

    def test_graphical_st_gates_flags_and_line_identity_are_preserved(self):
        result = self.read(self.obj(), 'App/P')
        self.assertTrue(result['coverage']['complete'])
        self.assertEqual(result['implementationKind'], 'graphical')
        self.assertNotIn('nativeXml', result)
        network = result['graphical']['networks'][0]
        self.assertEqual(network['title'], 'Auto')
        self.assertEqual(network['outCommented'], 'False')
        self.assertEqual(network['stSnippets'][0]['sourceLines'][0]['id'], '123')
        self.assertIn('IF Done THEN', network['stSnippets'][0]['code'])
        import json
        self.assertIn('Enable', json.dumps(result['graphical']['tree']))
        self.assertIn('Flags', json.dumps(result['graphical']['tree']))
        self.assertFalse(pathlib.Path(self.exported[0]).exists())
        self.assertFalse(pathlib.Path(self.exported[0]).parent.exists())

    def test_native_xml_is_explicit_opt_in(self):
        result = self.read(self.obj(), 'App/P', include_native=True)
        self.assertEqual(result['nativeXml'].replace('\r\n', '\n'), NATIVE)

    def test_empty_text_is_not_an_empty_body_claim(self):
        result = self.read(self.obj(), 'App/P', include_graphical=False)
        self.assertEqual(result['implementationKind'], 'unverified_nontextual')
        self.assertFalse(result['coverage']['complete'])

    def test_empty_native_body_is_confirmed(self):
        result = self.read(self.obj(native='<ExportFile><Single Name="Object"><Null Name="Implementation"/></Single></ExportFile>'), 'App/P')
        self.assertEqual(result['implementationKind'], 'empty')
        self.assertTrue(result['coverage']['complete'])

    def test_export_failure_and_size_limit_stay_incomplete_and_cleanup(self):
        obj = self.obj()
        obj.export_native = lambda **kwargs: (_ for _ in ()).throw(ValueError('protected'))
        result = self.read(obj, 'App/P')
        self.assertFalse(result['coverage']['complete'])
        self.assertIn('protected', result['coverage']['reason'])
        result = self.read(self.obj(), 'App/P', max_native_bytes=10)
        self.assertFalse(result['coverage']['complete'])
        self.assertFalse(pathlib.Path(self.exported[-1]).exists())

    def test_declaration_only_does_not_export_but_executable_without_editor_is_unknown(self):
        obj = types.SimpleNamespace(textual_declaration=types.SimpleNamespace(text='TYPE T: INT; END_TYPE'))
        self.assertEqual(self.read(obj, 'App/T')['implementationKind'], 'declaration_only')
        obj.is_pou = True
        self.assertFalse(self.read(obj, 'App/P')['coverage']['complete'])


if __name__ == '__main__':
    unittest.main()
