#!/usr/bin/env python3
# SPDX-License-Identifier: MIT
"""Private, bounded IPM1 bridge to the separately licensed native AirPlay receiver.

Only newly received pictures are forwarded. No media or upstream logs are saved.
The native executable owns AirPlay; this helper exposes no additional listener.
"""
from __future__ import annotations

import argparse
import contextlib
import ctypes
import io
import json
import os
from pathlib import Path
import re
import struct
import subprocess
import sys
import tempfile
import threading
import time

MAX_IMAGE = 8 * 1024 * 1024
MAX_STATUS = 4096
MAX_DIMENSION = 4096
MAX_PIXELS = 12_000_000
NATIVE_STATUS = {"waiting_for_sender": "listening", "connected": "connecting",
    "streaming": "streaming", "sender_disconnected": "listening"}
OUTPUT_STATUS = frozenset({"starting", "listening", "connecting", "streaming",
    "disconnected", "unavailable", "missing_dependency"})


class ProtocolError(ValueError):
    """Messages deliberately contain no upstream bytes or exception details."""


def read_exact(stream, length):
    result = bytearray()
    while len(result) < length:
        part = stream.read(length - len(result))
        if not part:
            raise EOFError()
        result.extend(part)
    return bytes(result)


def read_native_packet(stream):
    kind, length = struct.unpack("<BI", read_exact(stream, 5))
    if kind not in (1, 3) or not 1 <= length <= (MAX_STATUS if kind == 1 else MAX_IMAGE):
        raise ProtocolError()
    payload = read_exact(stream, length)
    if kind == 1:
        try:
            value = json.loads(payload)
            code = value.get("code") if isinstance(value, dict) else None
        except (ValueError, UnicodeError):
            raise ProtocolError() from None
        if not isinstance(code, str) or code not in NATIVE_STATUS:
            raise ProtocolError()
        return kind, code
    jpeg_dimensions(payload)
    return kind, payload


def jpeg_dimensions(data):
    """Validate the bounded JPEG container before any pixel allocation."""
    if not 4 <= len(data) <= MAX_IMAGE or data[:2] != b"\xff\xd8" or data[-2:] != b"\xff\xd9":
        raise ProtocolError()
    pos, dimensions = 2, None
    while pos < len(data) - 2:
        if data[pos] != 255:
            raise ProtocolError()
        while pos < len(data) and data[pos] == 255:
            pos += 1
        if pos >= len(data):
            raise ProtocolError()
        marker = data[pos]
        pos += 1
        if marker in (0, 1, 216, 217) or 208 <= marker <= 215 or pos + 2 > len(data):
            raise ProtocolError()
        length = int.from_bytes(data[pos:pos + 2], "big")
        if length < 2 or pos + length > len(data) - 2:
            raise ProtocolError()
        if marker in (192, 194):
            if dimensions is not None or length < 11 or data[pos + 2] != 8:
                raise ProtocolError()
            height = int.from_bytes(data[pos + 3:pos + 5], "big")
            width = int.from_bytes(data[pos + 5:pos + 7], "big")
            components = data[pos + 7]
            if components not in (1, 3) or length != 8 + 3 * components:
                raise ProtocolError()
            if not 1 <= width <= MAX_DIMENSION or not 1 <= height <= MAX_DIMENSION or width * height > MAX_PIXELS:
                raise ProtocolError()
            dimensions = (width, height)
        elif 192 <= marker <= 207 and marker not in (196, 200, 204):
            raise ProtocolError()
        if marker == 218:
            if dimensions is None or length < 6:
                raise ProtocolError()
            return dimensions
        pos += length
    raise ProtocolError()


def convert_frame(data, mode, max_height):
    width, height = jpeg_dimensions(data)
    if mode == "human" and max(width, height) <= max_height:
        return 3, data
    from PIL import Image
    with Image.open(io.BytesIO(data)) as source:
        if source.format != "JPEG" or source.size != (width, height):
            raise ProtocolError()
        source.load()
        # Create pixels without copying EXIF, comments, profiles or sender metadata.
        pixels = Image.new("RGB", source.size)
        pixels.paste(source)
        pixels.thumbnail((max_height, max_height))
        output = io.BytesIO()
        if mode == "agent":
            pixels.save(output, format="PNG", compress_level=1)
            kind = 2
        else:
            pixels.save(output, format="JPEG", quality=82, optimize=False)
            kind = 3
    value = output.getvalue()
    if not 1 <= len(value) <= MAX_IMAGE:
        raise ProtocolError()
    return kind, value


class Bridge:
    """One input and one output picture, with serialized sender boundaries."""
    def __init__(self):
        self.condition = threading.Condition()
        self.stopped = threading.Event()
        self.generation = 0
        self.incoming = self.outgoing = None
        self.statuses = []
        self.state = None
        self.failed = False
        self.output_closed = False

    def _status(self, code):
        if code not in OUTPUT_STATUS:
            code = "unavailable"
        if self.state == code:
            return
        self.state = code
        if len(self.statuses) >= 16:
            # Never silently lose a disconnect/consent boundary under backpressure.
            self.statuses[:] = ["unavailable"]
            self.failed = True
            self.stopped.set()
            self.incoming = self.outgoing = None
        else:
            self.statuses.append(code)
        self.condition.notify_all()

    def status(self, code):
        with self.condition:
            self._status(code)

    def native_status(self, code):
        mapped = NATIVE_STATUS.get(code)
        if mapped is None:
            self.stop("unavailable")
            return
        with self.condition:
            if self.stopped.is_set():
                return
            if code in ("waiting_for_sender", "sender_disconnected", "connected"):
                self.generation += 1
                self.incoming = self.outgoing = None
            self._status(mapped)

    def submit(self, data):
        with self.condition:
            if not self.stopped.is_set() and self.state in ("connecting", "streaming"):
                self.incoming = (self.generation, data)
                self.condition.notify_all()

    def publish(self, generation, kind, data):
        with self.condition:
            if not self.stopped.is_set() and generation == self.generation and self.state in ("connecting", "streaming"):
                self._status("streaming")
                if self.stopped.is_set():
                    return False
                self.outgoing = (generation, kind, data)
                self.condition.notify_all()
                return True
            return False

    def stop(self, error=None):
        with self.condition:
            if error and not self.stopped.is_set():
                self.failed = True
                self._status(error)
            self.stopped.set()
            self.incoming = self.outgoing = None
            self.condition.notify_all()

    def finish_output(self):
        with self.condition:
            self.output_closed = True
            self.condition.notify_all()

    def write_output(self, stream):
        try:
            stream.write(b"IPM1")
            stream.flush()
            while True:
                with self.condition:
                    self.condition.wait_for(lambda: self.statuses or self.outgoing is not None or self.output_closed)
                    if self.statuses:
                        kind = 1
                        payload = json.dumps({"code": self.statuses.pop(0)}, separators=(",", ":")).encode()
                    elif self.outgoing is not None:
                        _, kind, payload = self.outgoing
                        self.outgoing = None
                    else:
                        return
                stream.write(struct.pack("<BI", kind, len(payload)))
                stream.write(payload)
                stream.flush()
        except (OSError, ValueError):
            self.stop()


def receive_native(stream, bridge):
    try:
        if read_exact(stream, 4) != b"IPM1":
            raise ProtocolError()
        while not bridge.stopped.is_set():
            kind, value = read_native_packet(stream)
            if kind == 1:
                bridge.native_status(value)
            else:
                bridge.submit(value)
    except EOFError:
        if not bridge.stopped.is_set():
            bridge.stop("disconnected")
    except Exception:
        bridge.stop("unavailable")


def encode_latest(bridge, mode, max_height, fps, *, convert=convert_frame, clock=time.monotonic):
    next_frame = 0.0
    try:
        while not bridge.stopped.is_set():
            with bridge.condition:
                bridge.condition.wait_for(lambda: bridge.incoming is not None or bridge.stopped.is_set())
                if bridge.stopped.is_set():
                    return
                delay = next_frame - clock()
                if delay > 0:
                    bridge.condition.wait(timeout=delay)
                    continue
                generation, data = bridge.incoming
                bridge.incoming = None
            kind, value = convert(data, mode, max_height)
            bridge.publish(generation, kind, value)
            next_frame = clock() + 1 / fps
    except ImportError:
        bridge.stop("missing_dependency")
    except Exception:
        bridge.stop("unavailable")


def native_command(options):
    return [str(options.receiver), "-n", options.name, "-nh", "-h265", "-avdec", "-s",
        f"{options.max_height}x{options.max_height}", "-fps", str(min(options.fps, 30)),
        "-as", "0", "-p", "7100"]


def native_environment(options):
    environment = dict(os.environ)
    environment["IPHONE_CONTROL_PIPE"] = "1"
    runtime = options.receiver.parent
    plugins = str(runtime / "lib/gstreamer-1.0")
    environment["PATH"] = str(runtime) + os.pathsep + environment.get("PATH", "")
    environment["GST_PLUGIN_PATH_1_0"] = plugins
    environment["GST_PLUGIN_SYSTEM_PATH_1_0"] = plugins
    environment["GST_PLUGIN_SCANNER_1_0"] = str(runtime / "libexec/gstreamer-1.0/gst-plugin-scanner.exe")
    environment["GST_REGISTRY_1_0"] = str(options.state_dir / "gstreamer-registry.bin")
    environment["GST_DEBUG"] = "0"
    environment.pop("GST_DEBUG_DUMP_DOT_DIR", None)
    return environment


class OwnedProcessJob:
    """Windows job kills the owned receiver and its plugin-scanner descendants."""
    def __init__(self):
        self.handle = None
        self.assigned = False
        if os.name != "nt":
            return
        from ctypes import wintypes as w
        class Basic(ctypes.Structure):
            _fields_ = [("process_time", ctypes.c_int64), ("job_time", ctypes.c_int64),
                ("flags", w.DWORD), ("min_working_set", ctypes.c_size_t), ("max_working_set", ctypes.c_size_t),
                ("active_process_limit", w.DWORD), ("affinity", ctypes.c_size_t), ("priority", w.DWORD), ("scheduling", w.DWORD)]
        class Io(ctypes.Structure):
            _fields_ = [(name, ctypes.c_uint64) for name in ("read_count", "write_count", "other_count", "read_bytes", "write_bytes", "other_bytes")]
        class Limits(ctypes.Structure):
            _fields_ = [("basic", Basic), ("io", Io), ("process_memory", ctypes.c_size_t),
                ("job_memory", ctypes.c_size_t), ("peak_process_memory", ctypes.c_size_t), ("peak_job_memory", ctypes.c_size_t)]
        self.api = ctypes.WinDLL("kernel32", use_last_error=True)
        self.api.CreateJobObjectW.argtypes = [ctypes.c_void_p, w.LPCWSTR]
        self.api.CreateJobObjectW.restype = w.HANDLE
        self.api.SetInformationJobObject.argtypes = [w.HANDLE, ctypes.c_int, ctypes.c_void_p, w.DWORD]
        self.api.SetInformationJobObject.restype = w.BOOL
        self.api.AssignProcessToJobObject.argtypes = [w.HANDLE, w.HANDLE]
        self.api.AssignProcessToJobObject.restype = w.BOOL
        self.api.CloseHandle.argtypes = [w.HANDLE]
        self.api.CloseHandle.restype = w.BOOL
        self.handle = self.api.CreateJobObjectW(None, None)
        if not self.handle:
            raise OSError()
        limits = Limits()
        limits.basic.flags = 0x2000  # JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE
        if not self.api.SetInformationJobObject(self.handle, 9, ctypes.byref(limits), ctypes.sizeof(limits)):
            self.close()
            raise OSError()

    def assign(self, process):
        if self.handle and not self.api.AssignProcessToJobObject(self.handle, int(process._handle)):
            raise OSError()
        self.assigned = self.handle is not None

    def close(self):
        if self.handle:
            handle, self.handle = self.handle, None
            self.api.CloseHandle(handle)


def stop_owned_process(process, job, *, grace=3):
    try:
        if os.name == "nt" and not getattr(job, "assigned", True) and process.poll() is None:
            # Assignment failed: stop this exact owned PID tree, never another app.
            with contextlib.suppress(OSError, subprocess.TimeoutExpired):
                subprocess.run([str(Path(os.environ.get("SystemRoot", r"C:\Windows")) / "System32/taskkill.exe"),
                    "/PID", str(process.pid), "/T", "/F"], stdin=subprocess.DEVNULL,
                    stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL,
                    creationflags=subprocess.CREATE_NO_WINDOW, timeout=2)
        if process.poll() is None:
            with contextlib.suppress(OSError, ValueError):
                process.stdin.write(b"stop\n")
                process.stdin.flush()
            try:
                process.wait(timeout=grace)
            except subprocess.TimeoutExpired:
                # Closing the job handles the whole native descendant tree.
                job.close()
                with contextlib.suppress(OSError):
                    process.kill()
                with contextlib.suppress(subprocess.TimeoutExpired):
                    process.wait(timeout=1)
    finally:
        job.close()
        for stream in (process.stdin, process.stdout):
            with contextlib.suppress(OSError, ValueError):
                stream.close()


def run_child(options, bridge, *, popen=subprocess.Popen, job_factory=OwnedProcessJob):
    if bridge.stopped.is_set():
        return
    pin = os.environ.get("IPHONE_CONTROL_AIRPLAY_PIN", "")
    if not re.fullmatch(r"[0-9]{4,8}", pin):
        bridge.stop("unavailable")
        return
    environment = native_environment(options)
    job, process = None, None
    threads = []
    try:
        job = job_factory()
        process = popen(native_command(options), stdin=subprocess.PIPE, stdout=subprocess.PIPE,
            stderr=subprocess.DEVNULL, cwd=str(options.receiver.parent), env=environment,
            creationflags=subprocess.CREATE_NO_WINDOW if os.name == "nt" else 0)
        job.assign(process)
        threads = [threading.Thread(target=receive_native, args=(process.stdout, bridge), daemon=True),
            threading.Thread(target=encode_latest, args=(bridge, options.mode, options.max_height, options.fps), daemon=True)]
        for thread in threads:
            thread.start()
        while not bridge.stopped.wait(0.1):
            if process.poll() is not None:
                bridge.stop("disconnected")
    except Exception:
        bridge.stop("unavailable")
    finally:
        bridge.stop()
        if process is not None:
            stop_owned_process(process, job)
        elif job is not None:
            job.close()
        for thread in threads:
            thread.join(timeout=1)


def watch_stdin(descriptor, bridge):
    pending = bytearray()
    try:
        while not bridge.stopped.is_set():
            chunk = os.read(descriptor, 16)
            if not chunk:
                break
            pending.extend(chunk)
            if b"\n" in pending:
                line, _, remaining = pending.partition(b"\n")
                pending[:] = remaining
                if line.strip().lower() == b"stop":
                    break
            if len(pending) >= 16:
                break
    except OSError:
        pass
    bridge.stop()


def main():
    parser = argparse.ArgumentParser(description="Local bounded AirPlay screen bridge")
    parser.add_argument("--mode", choices=("human", "agent"), default="human")
    parser.add_argument("--receiver", type=Path, required=True)
    parser.add_argument("--max-height", type=int, choices=range(320, 1601), default=1600, metavar="320..1600")
    parser.add_argument("--fps", type=int, choices=range(1, 61), default=30, metavar="1..60")
    parser.add_argument("--name", default="iPhone Control")
    parser.add_argument("--state-dir", type=Path, help="Absolute private directory for the native plugin registry")
    options = parser.parse_args()
    if not options.receiver.is_absolute() or not options.receiver.is_file():
        parser.error("--receiver must name an existing absolute executable path")
    if not 1 <= len(options.name) <= 64 or any(ord(char) < 32 or ord(char) == 127 for char in options.name):
        parser.error("--name must be printable and between 1 and 64 characters")
    if options.state_dir is not None and not options.state_dir.is_absolute():
        parser.error("--state-dir must be absolute")
    output, input_descriptor = sys.stdout.buffer, sys.stdin.fileno()
    quiet = open(os.devnull, "w")
    sys.stdout = sys.stderr = quiet
    bridge = Bridge()
    bridge.status("starting")
    writer = threading.Thread(target=bridge.write_output, args=(output,), daemon=True)
    writer.start()
    threading.Thread(target=watch_stdin, args=(input_descriptor, bridge), daemon=True).start()
    try:
        with contextlib.ExitStack() as cleanup:
            if options.state_dir is None:
                options.state_dir = Path(cleanup.enter_context(tempfile.TemporaryDirectory(
                    prefix="iphone-control-airplay-", ignore_cleanup_errors=True)))
            options.state_dir.mkdir(parents=True, exist_ok=True)
            run_child(options, bridge)
    except BaseException:
        bridge.stop("unavailable")
    finally:
        bridge.finish_output()
        writer.join(timeout=1)
    return 1 if bridge.failed else 0


if __name__ == "__main__":
    raise SystemExit(main())
