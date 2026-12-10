#!/usr/bin/env python3
"""Check actual digest and SETUP handlers offline using synthetic credentials.
SPDX-License-Identifier: GPL-3.0-or-later
"""
import argparse
import json
import os
from pathlib import Path
import subprocess

parser = argparse.ArgumentParser(description=__doc__)
parser.add_argument('--executable', required=True, type=Path)
parser.add_argument('--runtime', required=True, type=Path)
args = parser.parse_args()
env = os.environ.copy()
env['PATH'] = str(args.runtime.resolve()) + os.pathsep + str(Path(os.environ['SystemRoot'])/'System32')
for case in ('parser', 'reconnect'):
    result = subprocess.run([str(args.executable.resolve()), case], input=b'',
        stdout=subprocess.PIPE, stderr=subprocess.PIPE, env=env,
        creationflags=subprocess.CREATE_NO_WINDOW, timeout=8)
    assert result.returncode == 0, (case, result.returncode, result.stderr.decode(errors='replace'))
    assert result.stdout.decode().strip() == 'passed ' + case
    print(json.dumps({'test': 'auth_' + case, 'exit': result.returncode, 'result': 'passed'}))
