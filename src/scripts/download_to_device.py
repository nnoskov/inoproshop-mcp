import sys, scriptengine as script_engine, traceback
MODE = "{MODE}"
try:
    project = ensure_project_open(PROJECT_FILE_PATH)
    select_online_application(project)
    if not hasattr(script_engine, 'OnlineChangeOption'):
        raise TypeError("OnlineChangeOption unavailable; refusing download")
    # Official CODESYS semantics:
    #   Force = online change only; if not possible, fail without changing the PLC.
    #   Never = online change forbidden; full download (stops/replaces the application).
    # There is deliberately no fallback or retry between the two modes.
    if MODE == 'online_change':
        option_name = 'Force'
    elif MODE == 'full':
        option_name = 'Never'
    else:
        raise ValueError("Explicit online_change or full mode required")
    option = getattr(script_engine.OnlineChangeOption, option_name, None)
    if option is None:
        raise TypeError("OnlineChangeOption.%s unavailable; refusing %s download" % (option_name, MODE))
    online_app, app = ensure_online_connection(project)
    print("DEBUG: download_to_device: starting mode=%s (OnlineChangeOption.%s)" % (MODE, option_name))
    with_executor(online_app.login, option, False)
    print("SCRIPT_SUCCESS: Download completed (mode=%s, OnlineChangeOption.%s); boot application was not changed" % (MODE, option_name))
    sys.exit(0)
except Exception as e:
    print("SCRIPT_ERROR: Download failed (no escalation/retry): %s" % e)
    sys.exit(1)
