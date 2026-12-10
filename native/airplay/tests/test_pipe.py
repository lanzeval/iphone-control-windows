#!/usr/bin/env python3
"""Exercise the real native JPEG pipe using synthetic frames, without sockets.
SPDX-License-Identifier: GPL-3.0-or-later
"""
import argparse
import io
import json
import os
from pathlib import Path
import struct
import subprocess
import threading
import time
from PIL import Image

parser = argparse.ArgumentParser(description=__doc__)
parser.add_argument('--runtime', required=True, type=Path)
parser.add_argument('--executable', required=True, type=Path)
parser.add_argument('--test-plugins', required=True, type=Path)
parser.add_argument('--registry', required=True, type=Path)
args = parser.parse_args()
runtime = args.runtime.resolve()
env = os.environ.copy()
env['PATH'] = str(runtime) + os.pathsep + str(Path(os.environ['SystemRoot']) / 'System32')
env['GST_PLUGIN_PATH_1_0'] = str(runtime / 'lib/gstreamer-1.0') + os.pathsep + str(args.test_plugins.resolve())
env['GST_PLUGIN_SYSTEM_PATH_1_0'] = str(runtime / 'lib/gstreamer-1.0')
env['GST_PLUGIN_SCANNER_1_0'] = str(runtime / 'libexec/gstreamer-1.0/gst-plugin-scanner.exe')
env['GST_REGISTRY_1_0'] = str(args.registry.resolve())
env['IPHONE_CONTROL_PIPE'] = '1'
for action in ('stop', 'eof', 'full'):
    process = subprocess.Popen([str(args.executable.resolve())], stdin=subprocess.PIPE,
                               stdout=subprocess.PIPE, stderr=subprocess.PIPE, env=env,
                               creationflags=subprocess.CREATE_NO_WINDOW)
    errors = bytearray()
    def drain():
        while data := process.stderr.read(4096):
            if len(errors) < 4096:
                errors.extend(data[:4096-len(errors)])
    threading.Thread(target=drain, daemon=True).start()
    deadline = threading.Timer(15, process.kill)
    deadline.start()
    started = time.monotonic()
    try:
        assert process.stdout.read(4) == b'IPM1', 'missing preamble'
        frames = 0
        statuses = []
        while True:
            header = process.stdout.read(5)
            if not header:
                break
            assert len(header) == 5, 'partial header'
            kind, count = header[0], struct.unpack('<I', header[1:])[0]
            assert count <= 8*1024*1024, 'oversized frame'
            body = process.stdout.read(count)
            assert len(body) == count, 'partial body'
            if kind == 1:
                statuses.append(json.loads(body)['code'])
            elif kind == 3:
                with Image.open(io.BytesIO(body)) as image:
                    image.load()
                    assert image.size == (320, 640)
                frames += 1
                if frames == 10 and action != 'full':
                    if action == 'stop':
                        process.stdin.write(b'stop\n')
                        process.stdin.flush()
                    else:
                        process.stdin.close()
            else:
                raise AssertionError('wrong packet type')
        code = process.wait(timeout=3)
        assert code == 0, ('exit', code, errors.decode(errors='replace'))
        assert frames >= 10, ('few frames', frames, errors.decode(errors='replace'))
        assert 'connected' in statuses
        if action == 'full':
            assert 'sender_disconnected' in statuses
        print(json.dumps({'test': action, 'frames': frames,
                          'seconds': round(time.monotonic()-started, 2),
                          'exit': code, 'statuses': statuses}))
    finally:
        deadline.cancel()
        if process.poll() is None:
            process.kill()
        process.wait()
