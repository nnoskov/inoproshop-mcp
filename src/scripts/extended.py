import sys, json, hashlib, traceback
import scriptengine as script_engine
ACTION = "{ACTION}"
ARGS = json.loads("""{ARGS_JSON}""")

def exact(project, path):
    obj = find_object_by_path_robust(project, path, "object")
    if obj is None: raise ValueError("Object not found at exact path: " + path)
    return obj

def name(obj):
    return _to_unicode(obj.get_name())

def task_info(t):
    item = {'name': name(t)}
    for attr in ('interval', 'interval_unit', 'priority', 'kind_of_task'):
        if hasattr(t, attr): item[attr] = _to_unicode(unicode(getattr(t, attr)))
    item['pous'] = [unicode(p) for p in t.pous] if hasattr(t, 'pous') else None
    return item

def task_config(project):
    app = exact(project, ARGS.get('applicationPath', 'Application'))
    matches = [c for c in app.get_children(False) if getattr(c, 'is_task_configuration', False)]
    if not matches:
        matches = [c for c in app.get_children(False) if hasattr(c, 'create_task')]
    if len(matches) != 1: raise TypeError("Cannot identify one task configuration on this target")
    return matches[0]

def protected(obj):
    return any(getattr(obj, k, False) for k in ('is_application', 'is_device', 'is_task_configuration', 'is_task'))

try:
    mutation = ACTION in ('move', 'create_task', 'set_task', 'set_task_pous')
    if ACTION == 'switch_project':
        import os, time
        target = os.path.normcase(os.path.abspath(PROJECT_FILE_PATH))
        if not os.path.isfile(PROJECT_FILE_PATH):
            raise ValueError('Target project file not found: ' + PROJECT_FILE_PATH)
        current = None
        try:
            current = script_engine.projects.primary
        except Exception:
            current = None
        old_path = None
        if current is not None:
            try:
                old_path = _to_unicode(current.path)
            except Exception:
                old_path = None
        same = bool(current is not None and old_path and os.path.normcase(os.path.abspath(old_path)) == target)
        if same:
            result = {'switched': False, 'projectFilePath': old_path,
                      'projectName': _to_unicode(os.path.basename(old_path)),
                      'message': 'Target project is already primary'}
        else:
            save = ARGS.get('save', True)
            if save and current is not None:
                current.save()
            if current is not None:
                current.close()
                time.sleep(0.5)
            try:
                opened = script_engine.projects.open(
                    PROJECT_FILE_PATH,
                    update_flags=script_engine.VersionUpdateFlags.NoUpdates | script_engine.VersionUpdateFlags.SilentMode)
            except Exception as open_err:
                raise RuntimeError('Opening %s failed after the previous project was closed: %s' % (PROJECT_FILE_PATH, open_err))
            if opened is None:
                raise RuntimeError('projects.open returned None for %s after the previous project was closed' % PROJECT_FILE_PATH)
            time.sleep(1.0)
            primary = script_engine.projects.primary
            if primary is None:
                raise RuntimeError('No primary project after opening ' + PROJECT_FILE_PATH)
            new_path = _to_unicode(primary.path)
            if os.path.normcase(os.path.abspath(new_path)) != target:
                raise RuntimeError('Project switch verification failed: expected %s, primary is %s' % (PROJECT_FILE_PATH, new_path))
            result = {'switched': True, 'saved': bool(save), 'previousProjectFilePath': old_path,
                      'projectFilePath': new_path, 'projectName': _to_unicode(os.path.basename(new_path))}
        emit_result(result)
        print('SCRIPT_SUCCESS: Project switch verified')
        sys.exit(0)
    if ACTION == 'open_if_empty':
        import os, time
        target = os.path.normcase(os.path.abspath(PROJECT_FILE_PATH))
        if not os.path.isfile(PROJECT_FILE_PATH):
            raise ValueError('Target project file not found: ' + PROJECT_FILE_PATH)
        current = None
        try:
            current = script_engine.projects.primary
        except Exception:
            current = None
        current_path = None
        if current is not None:
            try:
                current_path = _to_unicode(current.path)
            except Exception:
                current_path = None
        if current is not None:
            if not current_path or os.path.normcase(os.path.abspath(current_path)) != target:
                raise RuntimeError('A different project is already open (primary: %s). Refusing to open %s automatically; use switch_project.' % (current_path or '<unknown>', PROJECT_FILE_PATH))
            result = {'opened': False, 'alreadyOpen': True, 'projectFilePath': current_path,
                      'projectName': _to_unicode(os.path.basename(current_path))}
        else:
            try:
                opened = script_engine.projects.open(PROJECT_FILE_PATH, update_flags=script_engine.VersionUpdateFlags.NoUpdates | script_engine.VersionUpdateFlags.SilentMode)
            except Exception as open_err:
                raise RuntimeError('Opening %s in the empty IDE failed: %s' % (PROJECT_FILE_PATH, open_err))
            if opened is None:
                raise RuntimeError('projects.open returned None for %s in the empty IDE' % PROJECT_FILE_PATH)
            time.sleep(1.0)
            primary = script_engine.projects.primary
            if primary is None:
                raise RuntimeError('No primary project after opening ' + PROJECT_FILE_PATH)
            new_path = _to_unicode(primary.path)
            if os.path.normcase(os.path.abspath(new_path)) != target:
                raise RuntimeError('Project open verification failed: expected %s, primary is %s' % (PROJECT_FILE_PATH, new_path))
            result = {'opened': True, 'alreadyOpen': False, 'previousProjectFilePath': None,
                      'projectFilePath': new_path, 'projectName': _to_unicode(os.path.basename(new_path))}
        emit_result(result)
        print('SCRIPT_SUCCESS: Project open from empty IDE verified')
        sys.exit(0)
    project = ensure_project_open(PROJECT_FILE_PATH) if mutation else require_project_open(PROJECT_FILE_PATH)
    result = None
    if ACTION == 'context':
        import os
        result = {'projectFilePath': _to_unicode(project.path), 'projectName': _to_unicode(os.path.basename(project.path)),
                  'sourceScope': 'current_ide_memory', 'includesUnsavedEdits': True,
                  'projectOpened': False, 'projectSaved': False, 'plcConnectionAttempted': False}
    elif ACTION == 'structure':
        result = {'nodes': [], 'truncated': False}
        def visit(obj, parent, depth):
            if len(result['nodes']) >= ARGS['maxNodes']:
                result['truncated'] = True
                return
            current = parent + '/' + name(obj) if parent else name(obj)
            result['nodes'].append({'path': current, 'type': type(obj).__name__})
            children = list(obj.get_children(False))
            if depth >= ARGS['maxDepth']:
                if children: result['truncated'] = True
                return
            for child in children: visit(child, current, depth + 1)
        for root in project.get_children(False): visit(root, '', 1)
    elif ACTION == 'code':
        obj = exact(project, ARGS['pouPath'])
        result = _read_source_object(obj, ARGS['pouPath'], ARGS.get('includeGraphical', True),
                                     ARGS.get('includeNativeXml', False), ARGS.get('maxNativeBytes', 8388608))
    elif ACTION == 'move':
        old_path = ARGS['objectPath'].replace('\\', '/').strip('/')
        new_path = ARGS['newParentPath'].replace('\\', '/').strip('/')
        if '/' not in old_path or new_path == old_path or new_path.startswith(old_path + '/'):
            raise ValueError('Invalid move target or top-level object')
        obj, parent = exact(project, old_path), exact(project, new_path)
        if protected(obj): raise ValueError('Cannot move system/device/task object')
        if any(name(c) == name(obj) for c in parent.get_children(False)): raise ValueError('Destination name already exists')
        old_parent = exact(project, old_path.rsplit('/', 1)[0])
        try:
            obj.move(parent, -1)
            if not any(c == obj for c in parent.get_children(False)): raise RuntimeError('Move readback failed')
            project.save()
        except Exception:
            obj.move(old_parent, -1)
            project.save()
            raise
        result = {'oldPath': old_path, 'newPath': new_path + '/' + name(obj)}
    elif ACTION == 'params':
        obj = exact(project, ARGS['devicePath'])
        if not hasattr(obj, 'connectors'): raise TypeError('Device connector API unavailable')
        result = []
        for connector in obj.connectors:
            if not hasattr(connector, 'host_parameters'): continue
            for p in connector.host_parameters:
                result.append({'connector': unicode(getattr(connector, 'connector_id', '')),
                    'id': unicode(getattr(p, 'identifier', getattr(p, 'id', ''))), 'name': unicode(getattr(p, 'name', '')),
                    'value': unicode(getattr(p, 'value', ''))})
        if not result: raise TypeError('No readable host parameters exposed by target')
    elif ACTION == 'tasks':
        result = [task_info(t) for t in task_config(project).get_children(False) if getattr(t, 'is_task', hasattr(t, 'interval'))]
    elif ACTION == 'set_task_pous':
        desired = ARGS.get('pous')
        if not isinstance(desired, list):
            raise ValueError('pous must be an array of POU names')
        desired = [_to_unicode(x).strip() for x in desired]
        if any((not x) or (' ' in x) or ('\t' in x) or ('\r' in x) or ('\n' in x) for x in desired):
            raise ValueError('POU names must be non-empty and contain no whitespace')
        if len(set(desired)) != len(desired):
            raise ValueError('Duplicate POU names in pous')
        tc = task_config(project)
        matches = [t for t in tc.get_children(False) if name(t) == ARGS['taskName']]
        if len(matches) != 1: raise ValueError('Task not uniquely found')
        t = matches[0]
        if not hasattr(t, 'pous'): raise TypeError('Task POU list API unavailable on target')
        app = exact(project, ARGS.get('applicationPath', 'Application'))
        current = [unicode(p) for p in t.pous]
        unresolved = []
        for p in desired:
            if p in current: continue
            found = False
            for probe in (p, p.rsplit('.', 1)[-1]):
                try:
                    if app.find(probe, True):
                        found = True
                        break
                except Exception:
                    pass
            if not found: unresolved.append(p)
        if unresolved:
            raise ValueError('POU not found in application: ' + ', '.join(unresolved))

        def read_calls():
            return [unicode(p) for p in t.pous]

        def remove_call(pou_name):
            # InoProShop ScriptPouObjectList.remove() is a silent no-op for task
            # calls; the call node itself exposes a working remove().
            for ch in list(t.get_children(False)):
                try:
                    ch_name = name(ch)
                except Exception:
                    continue
                if ch_name == pou_name:
                    ch.remove()
                    return True
            return False

        result = {'taskName': ARGS['taskName'], 'previousPous': current, 'pous': current, 'changed': False}
        if current != desired:
            try:
                # 1. Remove calls that are not desired.
                for p in [x for x in current if x not in desired]:
                    if not remove_call(p):
                        raise RuntimeError('Cannot find task call node for removal: ' + p)
                remaining = read_calls()
                if any((p not in desired) for p in remaining):
                    raise RuntimeError('Task call removal readback mismatch: ' + ', '.join(remaining))
                # 2. Append desired calls that are missing.
                for p in [x for x in desired if x not in remaining]:
                    t.pous.add(p)
                after_add = read_calls()
                if len(after_add) != len(desired) or sorted(after_add) != sorted(desired):
                    raise RuntimeError('Task call add readback mismatch: ' + ', '.join(after_add))
                # 3. Reorder by positional replace when the order differs.
                if after_add != desired:
                    for idx, p in enumerate(desired):
                        now = read_calls()
                        if now[idx] != p:
                            t.pous.replace(idx, p)
                final = read_calls()
                if final != desired:
                    raise RuntimeError('Task call order readback mismatch: ' + ', '.join(final))
                project.save()
            except Exception as exc:
                rollback_errors = []
                try:
                    # Restore the original ordered call list on any failed mutation.
                    for p in set(read_calls()):
                        remove_call(p)
                    for p in current:
                        t.pous.add(p)
                    restored = read_calls()
                    if restored != current:
                        rollback_errors.append('restored call list mismatch: ' + ', '.join(restored))
                    project.save()
                except Exception as rexc:
                    rollback_errors.append(str(rexc))
                raise RuntimeError('set_task_pous failed: %s; rollback errors: %s' % (exc, ', '.join(rollback_errors) or 'none'))
            result = {'taskName': ARGS['taskName'], 'previousPous': current, 'pous': read_calls(), 'changed': True}
        result['task'] = task_info(t)
        result['verification'] = {'readbackMatches': result['pous'] == desired, 'saved': True}
    elif ACTION in ('create_task', 'set_task'):
        interval, unit, priority = ARGS.get('interval'), ARGS.get('intervalUnit'), ARGS.get('priority')
        if (interval is None) != (unit is None): raise ValueError('interval and intervalUnit must be supplied together')
        if interval is not None and float(interval) <= 0: raise ValueError('interval must be positive')
        if ACTION == 'set_task' and interval is None and priority is None: raise ValueError('No changes supplied')
        tc = task_config(project)
        matches = [t for t in tc.get_children(False) if name(t) == ARGS['taskName']]
        if ACTION == 'create_task' and matches: raise ValueError('Task already exists')
        if ACTION == 'set_task' and len(matches) != 1: raise ValueError('Task not uniquely found')
        t = tc.create_task(ARGS['taskName']) if ACTION == 'create_task' else matches[0]
        if t is None: raise RuntimeError('Task API returned None')
        before = {}
        try:
            if ACTION == 'create_task':
                if not hasattr(script_engine, 'KindOfTask'):
                    raise TypeError('Cyclic task kind API unavailable on target')
                t.kind_of_task = script_engine.KindOfTask.Cyclic
            if interval is not None and hasattr(script_engine, 'KindOfTask') and t.kind_of_task != script_engine.KindOfTask.Cyclic:
                raise ValueError('Interval changes are only supported for cyclic tasks')
            updates = {}
            if interval is not None: updates.update({'interval_unit': unit, 'interval': interval})
            if priority is not None: updates['priority'] = str(priority)
            for attr in updates: before[attr] = getattr(t, attr)
            for attr in ('interval_unit','interval','priority'):
                if attr in updates:
                    setattr(t, attr, updates[attr])
                    if unicode(getattr(t, attr)) != unicode(updates[attr]): raise RuntimeError('Task readback mismatch: ' + attr)
            project.save()
        except Exception:
            if ACTION == 'create_task': t.remove()
            else:
                for attr, value in before.items(): setattr(t, attr, value)
            project.save()
            raise
        result = task_info(t)
    else:
        raise ValueError('Unknown action')
    emit_result(result)
    print('SCRIPT_SUCCESS: Operation verified')
    sys.exit(0)
except Exception as e:
    print('SCRIPT_ERROR: %s' % e)
    sys.exit(1)
