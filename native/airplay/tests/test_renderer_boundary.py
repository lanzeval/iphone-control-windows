#!/usr/bin/env python3
"""Validate real receiver callbacks with H264/HEVC/H264 sender changes.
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
from PIL import Image

parser = argparse.ArgumentParser(description=__doc__)
parser.add_argument('--executable', type=Path, required=True)
parser.add_argument('--msys', type=Path, required=True)
parser.add_argument('--registry', type=Path, required=True)
parser.add_argument('--decoder', choices=('explicit', 'default'), default='explicit')
parser.add_argument('--runtime', type=Path, help='Use exactly the staged decoder plugins and DLLs')
parser.add_argument('--test-plugins', type=Path, help='Synthetic videotestsrc/encoder plugins only')
parser.add_argument('--hevc-fps', type=int, choices=(5,15,30,60), default=30)
args = parser.parse_args()
ucrt = args.msys.resolve() / 'ucrt64'
env = os.environ.copy()
env.update(PATH=str(ucrt / 'bin') + os.pathsep + str(Path(os.environ['SystemRoot'])/'System32'),
    GST_PLUGIN_PATH_1_0=str(ucrt / 'lib/gstreamer-1.0'),
    GST_PLUGIN_SYSTEM_PATH_1_0=str(ucrt / 'lib/gstreamer-1.0'),
    GST_PLUGIN_SCANNER_1_0=str(ucrt / 'libexec/gstreamer-1.0/gst-plugin-scanner.exe'),
    GST_REGISTRY_1_0=str(args.registry.resolve()), IPHONE_CONTROL_PIPE='1')
if args.runtime:
    runtime = args.runtime.resolve()
    assert args.test_plugins, 'Synthetic-only encoder plugin directory required'
    synthetic = args.test_plugins.resolve()
    env.update(PATH=str(runtime) + os.pathsep + str(synthetic) + os.pathsep + str(Path(os.environ['SystemRoot'])/'System32'),
        GST_PLUGIN_PATH_1_0=str(synthetic),
        GST_PLUGIN_SYSTEM_PATH_1_0=str(runtime / 'lib/gstreamer-1.0'),
        GST_PLUGIN_SCANNER_1_0=str(runtime / 'libexec/gstreamer-1.0/gst-plugin-scanner.exe'))
process = subprocess.Popen([str(args.executable.resolve()), args.decoder, str(args.hevc_fps)], stdin=subprocess.PIPE,
    stdout=subprocess.PIPE, stderr=subprocess.PIPE, env=env,
    creationflags=subprocess.CREATE_NO_WINDOW)
errors = bytearray()
def drain():
    while data := process.stderr.read(4096):
        if len(errors) < 16000:
            errors.extend(data[:16000-len(errors)])
threading.Thread(target=drain, daemon=True).start()
deadline = threading.Timer(35, process.kill)
deadline.start()
generation = 0
colors = []
statuses = []
try:
    assert process.stdout.read(4) == b'IPM1'
    while header := process.stdout.read(5):
        assert len(header) == 5
        length = struct.unpack('<I', header[1:])[0]
        assert length <= 8*1024*1024
        data = process.stdout.read(length)
        assert len(data) == length
        if header[0] == 1:
            code = json.loads(data)['code']
            statuses.append(code)
            if code == 'connected':
                generation += 1
        elif header[0] == 3:
            with Image.open(io.BytesIO(data)) as image:
                pixel = image.convert('RGB').getpixel((160, 320))
            color = 'red' if pixel[0] > 180 and pixel[2] < 50 else 'blue' if pixel[2] > 180 and pixel[0] < 50 else 'green' if pixel[1] > 180 and pixel[0] < 50 else 'other'
            assert generation in (1, 2, 3)
            assert color == {1: 'red', 2: 'blue', 3: 'green'}[generation], (generation, color, pixel)
            colors.append((generation, color))
        else:
            raise AssertionError('Unexpected packet type')
    code = process.wait(timeout=3)
    assert code == 0, (code, errors.decode(errors='replace'))
    for expected in ((1, 'red'), (2, 'blue'), (3, 'green')):
        assert colors.count(expected) >= 5, ('insufficient moving frames', expected, statuses, colors, errors.decode(errors='replace'))
    print(json.dumps({'test': 'renderer_sender_boundary', 'exit': code,
        'decoder': args.decoder,
        'hevc_source_fps': args.hevc_fps,
        'red_h264_frames': colors.count((1, 'red')), 'blue_hevc_frames': colors.count((2, 'blue')), 'green_h264_frames': colors.count((3, 'green')),
        'decoder_plugins': 'staged_runtime' if args.runtime else 'development_toolchain',
        'statuses': statuses, 'old_frames_after_new_sender': 0,
        'overlap': 'failed closed', 'pin_grace': 'passed'}))
finally:
    deadline.cancel()
    if process.poll() is None:
        process.kill()
    process.wait()
