"""Offline AirPlay bridge tests. No native listener or phone is opened."""
import importlib.util
import io
import json
import os
from pathlib import Path
import struct
import subprocess
import sys
import threading
import unittest
from types import SimpleNamespace
from unittest.mock import patch

from PIL import Image

SOURCE = Path(__file__).resolve().parents[2] / "scripts/mirroring/airplay_receiver.py"
SPEC = importlib.util.spec_from_file_location("airplay_receiver", SOURCE)
receiver = importlib.util.module_from_spec(SPEC)
SPEC.loader.exec_module(receiver)


def jpeg(width=80, height=120, *, metadata=False):
    output = io.BytesIO()
    image = Image.new("RGB", (width, height), "navy")
    if metadata:
        exif = Image.Exif()
        exif[270] = "private sender metadata"
        image.save(output, "JPEG", exif=exif)
    else:
        image.save(output, "JPEG")
    return output.getvalue()


def packet(kind, data):
    return struct.pack("<BI", kind, len(data)) + data


def decode_packets(data):
    assert data[:4] == b"IPM1"
    pos, result = 4, []
    while pos < len(data):
        kind, length = struct.unpack("<BI", data[pos:pos + 5])
        pos += 5
        result.append((kind, data[pos:pos + length]))
        pos += length
    return result


class FramingTests(unittest.TestCase):
    def test_oversized_frame_rejected_before_payload_read(self):
        class HeaderOnly:
            def __init__(self):
                self.calls = []
            def read(self, size):
                self.calls.append(size)
                if len(self.calls) > 1:
                    raise AssertionError("unbounded payload requested")
                return struct.pack("<BI", 3, receiver.MAX_IMAGE + 1)
        stream = HeaderOnly()
        with self.assertRaises(receiver.ProtocolError):
            receiver.read_native_packet(stream)
        self.assertEqual(stream.calls, [5])

    def test_status_preserves_only_allowlisted_code(self):
        raw = packet(1, json.dumps({"code": "connected", "name": "private", "address": "private"}).encode())
        self.assertEqual(receiver.read_native_packet(io.BytesIO(raw)), (1, "connected"))
        for value in ({"code": "private exception"}, {"code": []}, [], None):
            with self.assertRaises(receiver.ProtocolError):
                receiver.read_native_packet(io.BytesIO(packet(1, json.dumps(value).encode())))

    def test_only_jpeg_native_frames_and_complete_payloads_accepted(self):
        image = jpeg()
        self.assertEqual(receiver.read_native_packet(io.BytesIO(packet(3, image))), (3, image))
        with self.assertRaises(receiver.ProtocolError):
            receiver.read_native_packet(io.BytesIO(packet(2, image)))
        with self.assertRaises(EOFError):
            receiver.read_native_packet(io.BytesIO(packet(3, image)[:-1]))

    def test_jpeg_requires_bounded_dimensions_valid_segments_and_eoi(self):
        value = jpeg()
        self.assertEqual(receiver.jpeg_dimensions(value), (80, 120))
        bad = bytearray(value)
        sof = bad.index(b"\xff\xc0")
        bad[sof + 7:sof + 9] = (4097).to_bytes(2, "big")
        for malformed in (bytes(bad), value[:-2], b"\xff\xd8junk\xff\xd9", b"\xff\xd8\xff\xda\x00\x02\xff\xd9"):
            with self.subTest(length=len(malformed)), self.assertRaises(receiver.ProtocolError):
                receiver.jpeg_dimensions(malformed)

    def test_agent_png_is_new_pixels_without_source_metadata(self):
        source = jpeg(600, 900, metadata=True)
        kind, converted = receiver.convert_frame(source, "agent", 320)
        self.assertEqual(kind, 2)
        self.assertNotIn(b"private sender metadata", converted)
        with Image.open(io.BytesIO(converted)) as image:
            image.load()
            self.assertEqual(image.format, "PNG")
            self.assertEqual(max(image.size), 320)
            self.assertFalse(image.getexif())

    def test_human_keeps_native_jpeg_or_scales_oversize_frame(self):
        original = jpeg()
        self.assertEqual(receiver.convert_frame(original, "human", 320), (3, original))
        kind, converted = receiver.convert_frame(jpeg(600, 900), "human", 320)
        self.assertEqual(kind, 3)
        self.assertEqual(max(receiver.jpeg_dimensions(converted)), 320)


class BoundaryTests(unittest.TestCase):
    def test_slow_conversion_cannot_cross_sender_disconnect(self):
        completed = threading.Event()
        class ObservedBridge(receiver.Bridge):
            def publish(self, *args):
                value = super().publish(*args)
                completed.set()
                return value
        bridge = ObservedBridge()
        bridge.native_status("connected")
        began, release = threading.Event(), threading.Event()
        def slow(data, mode, height):
            began.set()
            release.wait(2)
            return 2, b"old-pixels"
        thread = threading.Thread(target=receiver.encode_latest,
            args=(bridge, "agent", 320, 30), kwargs={"convert": slow}, daemon=True)
        thread.start()
        bridge.submit(jpeg())
        self.assertTrue(began.wait(1))
        bridge.native_status("sender_disconnected")
        bridge.native_status("connected")
        release.set()
        self.assertTrue(completed.wait(1))
        self.assertFalse(bridge.stopped.is_set())
        self.assertIsNone(bridge.outgoing)
        bridge.stop()
        thread.join(1)
        self.assertIsNone(bridge.outgoing)
        self.assertFalse(thread.is_alive())

    def test_new_sender_rejects_old_generation_and_clears_pending_images(self):
        bridge = receiver.Bridge()
        bridge.native_status("connected")
        old = bridge.generation
        bridge.submit(b"pending-input")
        self.assertTrue(bridge.publish(old, 2, b"pending-output"))
        bridge.native_status("sender_disconnected")
        self.assertIsNone(bridge.incoming)
        self.assertIsNone(bridge.outgoing)
        bridge.native_status("connected")
        self.assertFalse(bridge.publish(old, 2, b"old-conversion"))
        self.assertTrue(bridge.publish(bridge.generation, 2, b"new-conversion"))
        bridge.finish_output()
        output = io.BytesIO()
        bridge.write_output(output)
        messages = decode_packets(output.getvalue())
        self.assertEqual([body for kind, body in messages if kind == 2], [b"new-conversion"])
        self.assertEqual([json.loads(body)["code"] for kind, body in messages if kind == 1],
            ["connecting", "streaming", "listening", "connecting", "streaming"])

    def test_backpressure_replaces_only_latest_picture_and_idle_never_replays(self):
        bridge = receiver.Bridge()
        bridge.native_status("connected")
        for index in range(100):
            bridge.submit(bytes([index]))
            bridge.publish(bridge.generation, 3, bytes([index]))
        self.assertEqual(bridge.incoming, (bridge.generation, bytes([99])))
        self.assertEqual(bridge.outgoing, (bridge.generation, 3, bytes([99])))
        bridge.finish_output()
        output = io.BytesIO()
        bridge.write_output(output)
        self.assertEqual([payload for kind, payload in decode_packets(output.getvalue()) if kind == 3], [bytes([99])])

    def test_status_overflow_fails_closed_instead_of_losing_boundary(self):
        bridge = receiver.Bridge()
        for _ in range(20):
            bridge.native_status("connected")
            bridge.native_status("sender_disconnected")
        self.assertTrue(bridge.failed)
        self.assertTrue(bridge.stopped.is_set())
        self.assertEqual(bridge.statuses, ["unavailable"])

    def test_unexpected_native_eof_or_bad_magic_fails_closed(self):
        for data, status in ((b"IPM1", "disconnected"), (b"oops", "unavailable")):
            bridge = receiver.Bridge()
            receiver.receive_native(io.BytesIO(data), bridge)
            self.assertTrue(bridge.failed)
            self.assertEqual(bridge.state, status)

    def test_stdin_eof_and_stop_both_end_session(self):
        for contents in (b"", b"stop\n"):
            read, write = os.pipe()
            try:
                os.write(write, contents)
                os.close(write)
                bridge = receiver.Bridge()
                receiver.watch_stdin(read, bridge)
                self.assertTrue(bridge.stopped.is_set())
            finally:
                os.close(read)


class LifecycleTests(unittest.TestCase):
    def options(self):
        return SimpleNamespace(receiver=SOURCE.parent / "fixture.exe", name="iPhone Control",
            max_height=1600, fps=30, mode="human", state_dir=SOURCE.parent / "private-fixture-state")

    def test_pin_is_environment_only_and_native_noise_is_discarded(self):
        calls, events = [], []
        class Input(io.BytesIO):
            def write(self, data):
                events.append(("stdin", data))
                return super().write(data)
        class Process:
            stdin, stdout = Input(), io.BytesIO(b"IPM1")
            def poll(self): return None
            def wait(self, timeout): events.append(("wait", timeout)); return 0
        class Job:
            assigned = True
            def assign(self, process): events.append("assigned")
            def close(self): events.append("job_closed")
        def popen(command, **kwargs):
            calls.append((command, kwargs))
            return Process()
        with patch.dict(os.environ, {"IPHONE_CONTROL_AIRPLAY_PIN": "123456"}):
            receiver.run_child(self.options(), receiver.Bridge(), popen=popen, job_factory=Job)
        command, options = calls[0]
        self.assertNotIn("123456", command)
        self.assertEqual(options["env"]["IPHONE_CONTROL_AIRPLAY_PIN"], "123456")
        self.assertEqual(options["env"]["IPHONE_CONTROL_PIPE"], "1")
        self.assertEqual(options["stderr"], subprocess.DEVNULL)
        self.assertEqual(command.count("-h265"), 1)
        self.assertEqual(command.count("-avdec"), 1)
        self.assertEqual(command[command.index("-s") + 1], "1600x1600")
        self.assertEqual(command[command.index("-fps") + 1], "30")
        self.assertIn(("stdin", b"stop\n"), events)
        self.assertIn("job_closed", events)

    def test_native_plugins_and_registry_stay_in_explicit_runtime_and_private_state(self):
        options = self.options()
        with patch.dict(os.environ, {"GST_PLUGIN_PATH_1_0": "other-plugins", "GST_DEBUG_DUMP_DOT_DIR": "other-dumps"}):
            environment = receiver.native_environment(options)
        self.assertEqual(environment["GST_PLUGIN_PATH_1_0"], str(options.receiver.parent / "lib/gstreamer-1.0"))
        self.assertEqual(environment["GST_PLUGIN_SYSTEM_PATH_1_0"], environment["GST_PLUGIN_PATH_1_0"])
        self.assertEqual(environment["GST_REGISTRY_1_0"], str(options.state_dir / "gstreamer-registry.bin"))
        self.assertEqual(environment["GST_PLUGIN_SCANNER_1_0"],
            str(options.receiver.parent / "libexec/gstreamer-1.0/gst-plugin-scanner.exe"))
        self.assertNotIn("GST_DEBUG_DUMP_DOT_DIR", environment)

    def test_native_diagnostics_remain_explicit_and_environment_only(self):
        options = self.options()
        with patch.dict(os.environ, {}, clear=True):
            self.assertNotIn("IPHONE_CONTROL_AIRPLAY_DIAGNOSTICS", receiver.native_environment(options))
        diagnostic_path = str(options.state_dir / "diagnostic-fixture.jsonl")
        with patch.dict(os.environ, {"IPHONE_CONTROL_AIRPLAY_DIAGNOSTICS": diagnostic_path}, clear=True):
            environment = receiver.native_environment(options)
        self.assertEqual(environment["IPHONE_CONTROL_AIRPLAY_DIAGNOSTICS"], diagnostic_path)
        self.assertNotIn(diagnostic_path, receiver.native_command(options))
        self.assertEqual(environment["GST_DEBUG"], "0")

    def test_missing_or_invalid_pin_never_launches_listener(self):
        for pin in ("", "123", "123456789", "secret", "1234\n"):
            with patch.dict(os.environ, {"IPHONE_CONTROL_AIRPLAY_PIN": pin}):
                bridge = receiver.Bridge()
                receiver.run_child(self.options(), bridge, popen=lambda *args, **kwargs: self.fail("launched"))
                self.assertTrue(bridge.failed)

    def test_stopped_parent_never_launches_listener(self):
        bridge = receiver.Bridge()
        bridge.stop()
        receiver.run_child(self.options(), bridge, popen=lambda *args, **kwargs: self.fail("launched"))

    def test_hung_child_job_tree_is_closed_after_bounded_grace(self):
        events = []
        class Process:
            stdin, stdout = io.BytesIO(), io.BytesIO()
            attempts = 0
            def poll(self): return None
            def wait(self, timeout):
                events.append(("wait", timeout))
                self.attempts += 1
                if self.attempts == 1:
                    raise subprocess.TimeoutExpired("fixture", timeout)
                return 0
            def kill(self): events.append("kill")
        class Job:
            assigned = True
            def close(self): events.append("tree_closed")
        receiver.stop_owned_process(Process(), Job())
        self.assertEqual(events[:4], [("wait", 3), "tree_closed", "kill", ("wait", 1)])

    @unittest.skipUnless(os.name == "nt", "Windows job semantics")
    def test_windows_job_closes_harmless_fake_child_without_any_listener(self):
        job = receiver.OwnedProcessJob()
        process = subprocess.Popen([sys.executable, "-c", "import time; time.sleep(30)"],
            stdin=subprocess.DEVNULL, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL,
            creationflags=subprocess.CREATE_NO_WINDOW)
        try:
            job.assign(process)
            self.assertTrue(job.assigned)
            job.close()
            process.wait(timeout=3)
            self.assertIsNotNone(process.poll())
        finally:
            job.close()
            if process.poll() is None:
                process.kill()
                process.wait(timeout=3)


if __name__ == "__main__":
    unittest.main()
