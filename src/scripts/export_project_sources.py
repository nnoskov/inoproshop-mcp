# -*- coding: utf-8 -*-
"""Read the current Application source tree for host-side export to disk.

The output is one JSON document between the SOURCE_EXPORT markers. The host
tool preserves the InoProShop project; it only reads the current IDE memory.
"""
import sys
import os
import json
import time
import traceback

PROJECT_FILE_PATH = "{PROJECT_FILE_PATH}"
APPLICATION_PATH = "{APPLICATION_PATH}"

EXPORT_START = "### SOURCE_EXPORT_START ###"
EXPORT_END = "### SOURCE_EXPORT_END ###"


def _export_child(node, tag, name):
    for item in node.findall(tag):
        if item.get("Name") == name:
            return item
    return None


def _export_native_owner_implementation(root):
    entries = root.findall('./StructuredView/Single/List2[@Name="EntryList"]/Single')
    owner = None
    if entries:
        roots = []
        for entry in entries:
            marker = _export_child(entry, 'Single', 'IsRoot')
            if marker is not None and (marker.text or '').strip().lower() == 'true':
                roots.append(entry)
        if len(roots) == 1:
            owner = _export_child(roots[0], 'Single', 'Object')
    else:
        objects = root.findall('./Single[@Name="Object"]')
        if len(objects) == 1:
            owner = objects[0]
    if owner is None:
        return None
    return _export_child(owner, 'Single', 'Implementation')


def _export_classify_native(native_xml):
    """Classify native implementation without guessing from source text length.

    An empty graphical editor is stored as a TextDocument with empty TextLines.
    A real LD/FBD body has NetworkList; an SFC body has Root/ElementList and/or
    the IecSfc marker. Anything else with a real implementation is reported as
    generic graphical so that it is never silently replaced by empty ST.
    """
    info = dict(nativeEmpty=True, nativeKind=None, nativeNetworkCount=0)
    if not native_xml:
        return info
    try:
        import xml.etree.ElementTree as ElementTree
        payload = native_xml.encode('utf-8') if isinstance(native_xml, unicode) else native_xml
        root = ElementTree.fromstring(payload)
    except BaseException:
        info['nativeEmpty'] = False
        info['nativeKind'] = 'graphical'
        return info

    implementation = _export_native_owner_implementation(root)
    if implementation is None:
        return info

    sfc_marker = ('IecSfc' in native_xml or
                  implementation.find('.//Single[@Name="Root"]') is not None or
                  implementation.find('.//Single[@Name="ElementList"]') is not None)
    if sfc_marker:
        info['nativeEmpty'] = False
        info['nativeKind'] = 'SFC'
        return info

    networks = implementation.findall('.//List2[@Name="NetworkList"]')
    if networks:
        info['nativeEmpty'] = False
        info['nativeKind'] = 'LD/FBD'
        info['nativeNetworkCount'] = len(networks)
        return info

    text_documents = implementation.findall('.//Single[@Name="TextDocument"]')
    if text_documents:
        nonempty = False
        for document in text_documents:
            for text_node in document.findall('.//Single[@Name="Text"]'):
                if (text_node.text or '').strip():
                    nonempty = True
                    break
            if nonempty:
                break
        if nonempty:
            info['nativeEmpty'] = False
            info['nativeKind'] = 'graphical'
        return info

    if len(list(implementation)) > 0:
        info['nativeEmpty'] = False
        info['nativeKind'] = 'graphical'
    return info


try:
    primary_project = require_project_open(PROJECT_FILE_PATH)
    application = find_object_by_path_robust(primary_project, APPLICATION_PATH, "application")
    if application is None:
        raise RuntimeError("Application object not found at path: %s" % APPLICATION_PATH)

    entries = []

    def walk(obj, prefix):
        try:
            name = _to_unicode(obj.get_name())
        except BaseException:
            name = u"?"
        rel = name if not prefix else prefix + "/" + name
        try:
            children = list(obj.get_children(False))
        except BaseException as err:
            raise RuntimeError("Cannot traverse %s: %s" % (rel, err))

        has_declaration = hasattr(obj, "textual_declaration")
        has_implementation = hasattr(obj, "textual_implementation")
        is_pou = bool(getattr(obj, "is_pou", False))
        declaration = u""
        implementation = u""
        if has_declaration:
            try:
                text = obj.textual_declaration
                if text is not None and hasattr(text, "text") and text.text:
                    declaration = _to_unicode(text.text)
            except BaseException:
                raise RuntimeError("Cannot read declaration at %s" % rel)
        if has_implementation:
            try:
                text = obj.textual_implementation
                if text is not None and hasattr(text, "text") and text.text:
                    implementation = _to_unicode(text.text)
            except BaseException:
                raise RuntimeError("Cannot read implementation at %s" % rel)

        if declaration or implementation or has_implementation or is_pou:
            entry = dict(
                path=rel,
                name=name,
                type=type(obj).__name__,
                hasChildren=len(children) > 0,
                executable=bool(has_implementation or is_pou),
                declaration=declaration,
                implementation=implementation,
            )
            if implementation.strip():
                entry["implementationKind"] = "textual"
            elif not entry["executable"]:
                entry["implementationKind"] = "declaration_only"
            else:
                try:
                    source = _read_source_object(obj, rel, True, True)
                except BaseException as err:
                    source = dict(implementationKind="unverified_nontextual",
                                  coverage=dict(complete=False, reason="source reader failed: " + _to_unicode(err)))
                for key in ("implementationKind", "coverage", "nativeHash", "nativeBytes"):
                    if key in source:
                        entry[key] = source[key]
                if source.get("nativeXml"):
                    info = _export_classify_native(source["nativeXml"])
                    entry.update(info)
                    if not info["nativeEmpty"]:
                        entry["nativeXml"] = source["nativeXml"]
                else:
                    entry.update(dict(nativeEmpty=True, nativeKind=None, nativeNetworkCount=0))
            entries.append(entry)

        for child in children:
            walk(child, rel)

    for child in application.get_children(False):
        walk(child, "")

    result = dict(
        projectFilePath=_to_unicode(primary_project.path),
        applicationPath=APPLICATION_PATH,
        sourceScope="current_ide_memory",
        projectSaved=False,
        exportedAtUTC=time.strftime("%Y-%m-%dT%H:%M:%SZ", time.gmtime()),
        entries=entries,
    )
    result_json = json.dumps(result, ensure_ascii=False)
    if isinstance(result_json, unicode) and not getattr(sys.stdout, '_mcp_unicode_output', False):
        result_bytes = result_json.encode('utf-8')
    else:
        result_bytes = result_json
    sys.stdout.write(EXPORT_START + "\n")
    sys.stdout.write(result_bytes)
    sys.stdout.write("\n" + EXPORT_END + "\n")
    sys.stdout.flush()
    print("Exported objects: %d" % len(entries))
    print("SCRIPT_SUCCESS: Source export retrieved.")
    sys.exit(0)
except Exception as err:
    message = "Error exporting sources for project %s: %s\n%s" % (PROJECT_FILE_PATH, err, traceback.format_exc())
    print(message)
    print("SCRIPT_ERROR: %s" % message)
    sys.exit(1)
