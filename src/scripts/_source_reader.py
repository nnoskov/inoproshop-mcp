"""Read text and native graphical source without changing/saving the IDE project.

The native tree preserves raw contact flags, connections, enabled/commented fields,
network order and ST snippets. It does not infer execution semantics from names.
"""
import os
import hashlib
import tempfile
import xml.etree.ElementTree as _source_et


def _source_child(element, name):
    for item in element:
        if item.get('Name') == name:
            return item
    return None


def _source_value(element, name):
    item = _source_child(element, name)
    return _to_unicode(item.text) if item is not None else None


def _source_tree(element):
    node = {'tag': _to_unicode(element.tag), 'attributes': dict(element.attrib)}
    # Collapse serialization-only text-document wrappers while retaining every
    # source line and line identity. Do not collapse boolean/contact structures.
    if element.get('Name') == 'STSnippet' and element.find('.//Array[@Name="TextLines"]') is not None:
        lines = []
        for line in element.findall('.//Array[@Name="TextLines"]/Single'):
            lines.append({'id': _source_value(line, 'Id'), 'text': _source_value(line, 'Text') or u''})
        node['sourceLines'] = lines
        node['code'] = u'\n'.join(line['text'] for line in lines)
        return node
    if element.text and element.text.strip():
        node['text'] = _to_unicode(element.text)
    children = list(element)
    if children:
        node['children'] = [_source_tree(item) for item in children]
    return node


def _source_snippets(tree):
    found = []
    if 'code' in tree:
        found.append({'code': tree['code'], 'sourceLines': tree['sourceLines']})
    for child in tree.get('children', []):
        found.extend(_source_snippets(child))
    return found


def _read_source_object(obj, object_path, include_graphical=True, include_native=False, max_native_bytes=8388608):
    decl = u''
    impl = u''
    has_impl = hasattr(obj, 'textual_implementation')
    executable = has_impl or bool(getattr(obj, 'is_pou', False))
    if hasattr(obj, 'textual_declaration'):
        text = obj.textual_declaration
        if text is not None:
            decl = _to_unicode(text.text)
    if has_impl:
        text = obj.textual_implementation
        if text is not None:
            impl = _to_unicode(text.text)
    result = {'path': _to_unicode(object_path), 'declaration': decl, 'implementation': impl,
              'hash': hashlib.sha256((decl + u'\0' + impl).encode('utf-8')).hexdigest(),
              'sourceScope': 'current_ide_memory',
              'coverage': {'complete': True, 'interpretation': 'source_only_not_executed'}}
    if impl.strip():
        result['implementationKind'] = 'textual'
        return result
    if not executable:
        result['implementationKind'] = 'declaration_only'
        return result
    result['implementationKind'] = 'unverified_nontextual'
    if not include_graphical:
        result['coverage'] = {'complete': False, 'reason': 'Non-textual or empty body was not exported. Use includeGraphical=true.'}
        return result
    if not hasattr(obj, 'export_native'):
        result['coverage'] = {'complete': False, 'reason': 'No native source export API is available for this object.'}
        return result
    directory = tempfile.mkdtemp(prefix='inoproshop-source-')
    destination = os.path.join(directory, 'source.export')
    try:
        # This API was verified against the current InoProShop. PLCopen export
        # fails on some installed graphical editors; do not treat that as empty code.
        obj.export_native(destination=destination, recursive=True)
        size = os.path.getsize(destination)
        if size > max_native_bytes:
            result['coverage'] = {'complete': False, 'reason': 'Native export exceeds maxNativeBytes.', 'nativeBytes': size}
            return result
        with open(destination, 'rb') as source_file:
            native_bytes = source_file.read()
        xml = _source_et.fromstring(native_bytes)
        entries = xml.findall('./StructuredView/Single/List2[@Name="EntryList"]/Single')
        if entries:
            roots = [entry for entry in entries if (_source_value(entry, 'IsRoot') or '').lower() == 'true']
            owner = _source_child(roots[0], 'Object') if len(roots) == 1 else None
        else:
            objects = xml.findall('./Single[@Name="Object"]')
            owner = objects[0] if len(objects) == 1 else None
        body = _source_child(owner, 'Implementation') if owner is not None else None
        implementation = body if body is not None and body.tag == 'Single' else None
        result['nativeHash'] = hashlib.sha256(native_bytes).hexdigest()
        result['nativeBytes'] = size
        if include_native:
            result['nativeXml'] = _to_unicode(native_bytes)
        if implementation is None:
            if body is not None and body.tag == 'Null':
                result['implementationKind'] = 'empty'
            else:
                result['coverage'] = {'complete': False, 'reason': 'Export has no identifiable implementation. Empty body is not proven.'}
            return result
        result['implementationKind'] = 'graphical'
        result['graphical'] = {'format': 'codesys_native', 'tree': _source_tree(implementation), 'networks': []}
        networks = implementation.find('.//List2[@Name="NetworkList"]')
        if networks is not None:
            for index, network in enumerate(networks):
                tree = _source_tree(network)
                result['graphical']['networks'].append({'index': index + 1,
                    'title': _source_value(network, 'Title'), 'comment': _source_value(network, 'Comment'),
                    'outCommented': _source_value(network, 'OutCommented'), 'stSnippets': _source_snippets(tree)})
        result['coverage']['note'] = 'Raw native conditions/flags and network structure are preserved. Source capture is complete; graphical execution semantics are not interpreted.'
    except Exception as error:
        result['coverage'] = {'complete': False, 'reason': 'Native source read failed: ' + _to_unicode(error)}
    finally:
        try:
            if os.path.exists(destination):
                os.remove(destination)
        finally:
            try:
                os.rmdir(directory)
            except Exception:
                pass
    return result
