#!/usr/bin/env python3
"""Check opt-in native diagnostic privacy vocabulary and size limits offline.
SPDX-License-Identifier: GPL-3.0-or-later
"""
import argparse
import json
import os
from pathlib import Path
import subprocess
import tempfile

parser = argparse.ArgumentParser(description=__doc__)
parser.add_argument('--executable', required=True, type=Path)
parser.add_argument('--runtime', required=True, type=Path)
args = parser.parse_args()
env = os.environ.copy()
env.update(PATH=str(args.runtime.resolve())+os.pathsep+str(Path(os.environ['SystemRoot'])/'System32'),
           IPHONE_CONTROL_PIPE='1',
           GST_PLUGIN_PATH_1_0=str(args.runtime.resolve()/'lib/gstreamer-1.0'),
           GST_PLUGIN_SYSTEM_PATH_1_0=str(args.runtime.resolve()/'lib/gstreamer-1.0'),
           GST_PLUGIN_SCANNER_1_0=str(args.runtime.resolve()/'libexec/gstreamer-1.0/gst-plugin-scanner.exe'))
with tempfile.TemporaryDirectory(prefix='airplay-diagnostic-test-') as temporary:
    output = Path(temporary) / 'events.jsonl'
    env['GST_REGISTRY_1_0'] = str(Path(temporary) / 'registry.bin')
    for enabled in (False, True):
        env.pop('IPHONE_CONTROL_AIRPLAY_DIAGNOSTICS', None)
        if enabled:
            env['IPHONE_CONTROL_AIRPLAY_DIAGNOSTICS'] = str(output)
        result = subprocess.run([str(args.executable.resolve()), 'diagnostics'],
            input=b'', stdout=subprocess.PIPE, stderr=subprocess.PIPE, env=env,
            creationflags=subprocess.CREATE_NO_WINDOW, timeout=8, check=True)
        assert result.stdout == b'IPM1'
        if not enabled:
            assert not output.exists()
            continue
        assert 0 < output.stat().st_size <= 65536
        rows = [json.loads(line) for line in output.read_text().splitlines()]
        assert 1 < len(rows) <= 1000
        assert rows[0]['event'] == 'initialized'
        for row in rows:
            assert set(row) == {'elapsed_ms', 'event', 'count'}
            assert row['event'] in {'initialized', 'tcp_opened'}
            assert isinstance(row['elapsed_ms'], int) and row['elapsed_ms'] >= 0
            assert isinstance(row['count'], int) and row['count'] > 0
        assert rows[-1]['count'] == len(rows)-1
        print(json.dumps({'test':'diagnostic_privacy_and_bounds', 'records':len(rows),
                          'bytes':output.stat().st_size, 'disabled_creates_file':False}))
    result = subprocess.run([str(args.executable.resolve()), 'renderer-diagnostics'],
        input=b'', stdout=subprocess.PIPE, stderr=subprocess.PIPE, env=env,
        creationflags=subprocess.CREATE_NO_WINDOW, timeout=8, check=True)
    assert result.stdout == b'IPM1'
    content = output.read_text()
    assert 'PRIVATE' not in content
    rows = [json.loads(line) for line in content.splitlines()]
    assert len(rows) == 2 and rows[1]['event'] == 'renderer_detail'
    detail = rows[1]
    assert set(detail) == {'elapsed_ms','event','count','domain','code','stage','reason'}
    assert (detail['domain'],detail['code'],detail['stage'],detail['reason']) == ('stream',1,'appsrc','not_negotiated')
    print(json.dumps({'test':'renderer_diagnostic_redaction','result':'passed'}))
