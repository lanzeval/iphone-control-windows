"""Offline framing/reassembly tests; never connect to a phone."""
import importlib.util
import asyncio
import io
import json
from pathlib import Path
import struct
import threading
import tempfile
import unittest
from types import SimpleNamespace
from unittest.mock import patch

SOURCE = Path(__file__).resolve().parents[2] / "scripts" / "mirroring" / "receiver.py"
SPEC = importlib.util.spec_from_file_location("receiver", SOURCE)
receiver = importlib.util.module_from_spec(SPEC)
SPEC.loader.exec_module(receiver)


def packet(sequence, payload, marker=True, timestamp=24000):
    return struct.pack("!BBHII", 128, 100 | (128 if marker else 0), sequence, timestamp, 1) + payload


class ReceiverTests(unittest.TestCase):
    def test_status_diagnostics_never_include_arbitrary_data(self):
        output = io.BytesIO()
        writer = receiver.PacketWriter(output, lambda: None)
        writer.status("disconnected", reason="private exception", counters={
            "packets": 4, "decodedFrames": "private text", "deviceName": "private name", "gaps": -1})
        writer.close()
        raw = output.getvalue()
        _, length = struct.unpack("<BI", raw[4:9])
        message = json.loads(raw[9:9 + length])
        self.assertEqual(message, {"code": "disconnected", "counters": {"packets": 4, "gaps": 0}})

    def test_single_nal_and_exact_trailer(self):
        r = receiver.HevcReassembler()
        nal = bytes([19 << 1, 1, 42])
        units, key = r.feed(packet(1, nal + receiver.TRAILER))
        self.assertEqual(units, [nal])
        self.assertTrue(key)

    def test_fragment_reassembly(self):
        r = receiver.HevcReassembler()
        self.assertIsNone(r.feed(packet(3, bytes([49 << 1, 1, 128 | 19, 42]), marker=False)))
        units, key = r.feed(packet(4, bytes([49 << 1, 1, 64 | 19, 43])))
        self.assertEqual(units, [bytes([19 << 1, 1, 42, 43])])
        self.assertTrue(key)

    def test_missing_fragment_discards_access_unit(self):
        r = receiver.HevcReassembler()
        r.feed(packet(3, bytes([49 << 1, 1, 128 | 19, 42]), marker=False))
        units, key = r.feed(packet(5, bytes([49 << 1, 1, 64 | 19, 43])))
        self.assertEqual(units, [])
        self.assertFalse(key)
        self.assertTrue(r.gap)

    def test_duplicate_and_late_packets_do_not_advance(self):
        r = receiver.HevcReassembler()
        p = packet(9, bytes([2, 1, 42]))
        r.feed(p)
        self.assertIsNone(r.feed(p))
        self.assertIsNone(r.feed(packet(8, bytes([2, 1, 42]))))
        self.assertEqual(r.packets, 1)

    def test_sequence_wrap_reports_extended_sequence(self):
        r = receiver.HevcReassembler()
        r.feed(packet(65535, bytes([2, 1, 42])))
        r.feed(packet(0, bytes([2, 1, 42])))
        self.assertEqual(r.highest_seq, 65536)
        self.assertFalse(r.gap)

    def test_malformed_aggregation_and_extension_are_rejected(self):
        r = receiver.HevcReassembler()
        self.assertEqual(r.feed(packet(0, bytes([48 << 1, 1, 0, 50, 1])))[0], [])
        self.assertIsNone(r.feed(bytes([144, 100]) + b"\0" * 10))

    def test_rtcp_is_ignored(self):
        r = receiver.HevcReassembler()
        self.assertIsNone(r.feed(struct.pack("!BBHII", 128, 200, 2, 1, 2)))
        self.assertEqual(r.packets, 0)

    def test_frame_bound(self):
        r = receiver.HevcReassembler()
        r.size = receiver.MAX_FRAME
        with self.assertRaises(ValueError):
            r.feed(packet(0, bytes([2, 1, 42])))

    def test_decoded_dimensions_bounded_before_pixel_conversion(self):
        for dimensions in ((0, 20), (20, 8193), (8192, 8192)):
            with self.subTest(dimensions=dimensions), self.assertRaises(ValueError):
                receiver.validate_dimensions(*dimensions)
        receiver.validate_dimensions(1320, 2868)

    def test_packet_writer_sanitizes_status_and_frames(self):
        output = io.BytesIO()
        writer = receiver.PacketWriter(output, lambda: None)
        writer.status("private exception text")
        writer.close()
        raw = output.getvalue()
        self.assertEqual(raw[:4], b"IPM1")
        kind, length = struct.unpack("<BI", raw[4:9])
        self.assertEqual(kind, 1)
        self.assertEqual(raw[9:9 + length], b'{"code":"unavailable"}')

    def test_backpressure_keeps_only_latest_pending_png(self):
        waiting, release = threading.Event(), threading.Event()
        class SlowOutput:
            def write(self, data):
                if data == b"IPM1":
                    waiting.set()
                    release.wait(2)
            def flush(self):
                pass
        writer = receiver.PacketWriter(SlowOutput(), lambda: None)
        self.assertTrue(waiting.wait(1))
        for i in range(100):
            writer.frame(bytes([i]))
        self.assertEqual(writer.latest, (2, bytes([99])))
        release.set()
        writer.close()


class FeedbackTests(unittest.TestCase):
    def tick(self):
        # These coroutines await only the in-memory fake transport, with no I/O.
        coroutine = self.feedback.tick()
        try:
            with self.assertRaises(StopIteration):
                coroutine.send(None)
        finally:
            coroutine.close()

    def setUp(self):
        self.now = 0.0
        self.health = receiver.StreamHealth(clock=lambda: self.now)
        self.reassembler = receiver.HevcReassembler()
        self.packets = []
        packets = self.packets
        class FakeTransport:
            async def sendto(self, data, ip, port):
                packets.append(data)
        self.feedback = receiver.Feedback(FakeTransport(), "::1",
            {"SourcePort": 1234, "RemoteSSRC": 1, "LocalSSRC": 2}, self.reassembler, self.health)

    def test_quiet_stream_requests_picture_without_incoming_packets(self):
        self.now = 1.49
        self.tick()
        self.assertEqual(self.packets, [])
        self.now = 1.5
        self.tick()
        self.assertEqual(self.packets, [struct.pack("!BBHII", 129, 206, 2, 1, 2)])
        self.assertEqual(self.feedback.key_requests, 1)

    def test_idle_retries_rate_limited_and_pause_after_fresh_frame(self):
        for self.now in (1.5, 1.6, 2.4, 2.5):
            self.tick()
        self.assertEqual(self.feedback.key_requests, 2)
        self.health.decoded_frame()
        self.now = 3.9
        self.tick()
        self.assertEqual(self.feedback.key_requests, 2)
        self.now = 4.01
        self.tick()
        self.assertEqual(self.feedback.key_requests, 2)

    def test_active_video_does_not_force_keyframes(self):
        self.reassembler.feed(packet(1, bytes([2, 1, 42])))
        for tick in range(1, 101):
            self.now = tick * 0.05
            self.health.decoded_frame()
            self.tick()
        self.assertEqual(self.feedback.key_requests, 0)
        self.assertTrue(any(data[1] == 201 for data in self.packets))
        self.assertTrue(any(data[1] == 204 for data in self.packets))

    def test_counters_measure_real_frames_without_refreshing_old_picture(self):
        self.health.decoded_frame()
        self.now = 2
        self.tick()
        counters = self.health.snapshot(self.reassembler, self.feedback)
        self.assertEqual(counters["decodedFrames"], 1)
        self.assertEqual(counters["frameIdleMs"], 2000)
        self.assertEqual(counters["keyRequests"], 0)
        self.assertEqual(set(counters), receiver.COUNTER_NAMES)

    def test_fresh_still_updates_observation_age_without_faking_video_progress(self):
        self.health.decoded_frame()
        self.now = 2
        self.assertTrue(self.health.needs_still())
        self.health.still_frame()
        self.assertEqual(self.health.frame_age(), 2)
        self.assertEqual(self.health.fresh_age(), 0)
        self.assertFalse(self.health.needs_still())
        self.now = 3
        self.assertTrue(self.health.needs_still())
        counters = self.health.snapshot(self.reassembler, self.feedback)
        self.assertEqual(counters["decodedFrames"], 1)
        self.assertEqual(counters["stillFrames"], 1)

    def test_failed_still_or_key_request_does_not_refresh_observation(self):
        self.now = 11
        self.health.still_errors += 1
        self.tick()
        self.assertGreater(self.health.fresh_age(), receiver.FRAME_TIMEOUT_SECONDS)


class HumanVideoTests(unittest.TestCase):
    def test_rtcp_keeps_static_preview_alive_without_refreshing_image_age(self):
        now = [0.0]
        health = receiver.StreamHealth(clock=lambda: now[0])
        health.decoded_frame()
        for second in range(1, 61):
            now[0] = second
            message = struct.pack("!BBHI", 128, 200, 6, 42) + bytes(20)
            valid, ended = receiver.rtcp_health(message, 42)
            self.assertTrue(valid)
            self.assertFalse(ended)
            health.last_packet = now[0]
            self.assertTrue(receiver.video_is_alive(health, True))
        self.assertEqual(health.frame_age(), 60)
        self.assertEqual(health.decoded, 1)
        now[0] += 10.1
        self.assertFalse(receiver.video_is_alive(health, True))

    def test_rtcp_does_not_excuse_missing_initial_picture(self):
        now = [0.0]
        health = receiver.StreamHealth(clock=lambda: now[0])
        now[0] = health.last_packet = 11
        self.assertFalse(receiver.video_is_alive(health, False))

    def test_rtcp_requires_complete_packets_and_stream_identity(self):
        packet = struct.pack("!BBHI", 128, 200, 6, 42) + bytes(20)
        self.assertEqual(receiver.rtcp_health(packet, 43), (False, False))
        self.assertEqual(receiver.rtcp_health(packet[:-1], 42), (False, False))
        self.assertEqual(receiver.rtcp_health(packet + b"junk", 42), (False, False))
        self.assertEqual(receiver.rtcp_health(struct.pack("!BBHI", 128, 200, 1, 42), 42), (False, False))
        self.assertEqual(receiver.rtcp_health(struct.pack("!BBHI", 129, 203, 1, 42), 42), (True, True))

    def test_rtp_from_another_stream_cannot_refresh_liveness_or_enter_decoder(self):
        data = packet(1, bytes([2, 1, 42]))
        self.assertTrue(receiver.rtp_matches(data, 1))
        self.assertFalse(receiver.rtp_matches(data, 2))
        self.assertFalse(receiver.rtp_matches(data[:11], 1))
        self.assertFalse(receiver.rtp_matches(struct.pack("!BBHII", 128, 204, 2, 1, 1), 1))

    def test_human_jpeg_is_bounded_valid_and_has_no_source_metadata(self):
        import av
        from PIL import Image
        frame = av.VideoFrame.from_image(Image.new("RGB", (1320, 2868), "blue"))
        encoded = receiver.encode_jpeg(frame, 1080)
        self.assertTrue(encoded.startswith(b"\xff\xd8"))
        self.assertTrue(encoded.endswith(b"\xff\xd9"))
        self.assertLess(len(encoded), receiver.MAX_FRAME)
        with Image.open(io.BytesIO(encoded)) as image:
            image.load()
            self.assertEqual(max(image.size), 1080)
            self.assertEqual(image.format, "JPEG")
            self.assertFalse(image.getexif())

    def test_writer_jpeg_is_distinct_from_agent_png(self):
        waiting, release = threading.Event(), threading.Event()
        class SlowOutput:
            def write(self, data):
                if data == b"IPM1":
                    waiting.set()
                    release.wait(2)
            def flush(self):
                pass
        writer = receiver.PacketWriter(SlowOutput(), lambda: None)
        self.assertTrue(waiting.wait(1))
        writer.frame(b"jpeg", kind=3)
        self.assertEqual(writer.latest, (3, b"jpeg"))
        with self.assertRaises(ValueError):
            writer.frame(b"invalid", kind=4)
        release.set()
        writer.close()


class WirelessTests(unittest.TestCase):
    @staticmethod
    def complete(coroutine):
        try:
            coroutine.send(None)
        except StopIteration as result:
            return result.value
        finally:
            coroutine.close()
        raise AssertionError("fake operation unexpectedly suspended")

    def test_target_stays_in_explicit_private_state_and_invalid_data_is_rejected(self):
        with tempfile.TemporaryDirectory() as directory:
            state = Path(directory)
            self.assertIsNone(receiver.load_wireless_target(state))
            receiver.store_wireless_target(state, "TEST-0123456789")
            self.assertEqual(receiver.load_wireless_target(state), "TEST-0123456789")
            for value in ({"version": 2, "target": "TEST-0123456789"}, [], {"version": 1, "target": "../file"}):
                (state / "wireless-target.json").write_text(json.dumps(value))
                self.assertIsNone(receiver.load_wireless_target(state))
            (state / "wireless-target.json").write_text(" " * 1025)
            self.assertIsNone(receiver.load_wireless_target(state))

    def test_discovery_rejects_other_and_unpaired_devices_and_closes_browse(self):
        events, calls = [], []
        class Device:
            def __init__(self, udid, paired):
                self.udid, self.paired = udid, paired
            async def close(self):
                events.append(self.udid)
        target = Device("TEST-0123456789", True)
        async def discover(**kwargs):
            calls.append(kwargs)
            try:
                yield "private-address", Device("WRONG-0123456789", True)
                yield "private-address", Device(target.udid, False)
                yield "private-address", target
            finally:
                events.append("browse_closed")
        found = self.complete(receiver.find_wireless_lockdown(target.udid, discover))
        self.assertIs(found, target)
        self.assertEqual(calls, [{"udid": target.udid, "only_paired": True, "timeout": 8}])
        self.assertEqual(events, ["WRONG-0123456789", target.udid, "browse_closed"])

    def test_explicit_prepare_verifies_setting_before_saving_target(self):
        for initially_enabled, readback in ((False, True), (True, True), (False, False)):
            with self.subTest(initially_enabled=initially_enabled, readback=readback), tempfile.TemporaryDirectory() as directory:
                calls, statuses = [], []
                class Device:
                    udid = "TEST-0123456789"
                    async def get_enable_wifi_connections(self):
                        calls.append("get")
                        return initially_enabled if len(calls) == 1 else readback
                    async def set_enable_wifi_connections(self, value):
                        calls.append(("set", value))
                class Writer:
                    def status(self, code):
                        statuses.append(code)
                async def wait(awaitable, timeout):
                    return await awaitable
                with patch.object(receiver.asyncio, "wait_for", side_effect=wait):
                    code = self.complete(receiver.prepare_wireless(Device(), Writer(), Path(directory)))
                self.assertEqual(code, 0 if readback else 1)
                self.assertEqual(statuses, ["wireless_ready" if readback else "wireless_setup_required"])
                self.assertEqual(("set", True) in calls, not initially_enabled)
                self.assertEqual(receiver.load_wireless_target(Path(directory)) is not None, readback)


class KeepAwakeTests(unittest.TestCase):
    def setUp(self):
        self.events = []
        self.services = []
        events, services = self.events, self.services
        class Context:
            def __init__(self, owner):
                self.owner = owner
            async def __aenter__(self):
                events.append(("acquired", self.owner))
                if self.owner.fail:
                    raise ConnectionError()
            async def __aexit__(self, *unused):
                events.append(("exited", self.owner))
        class Service:
            def __init__(self, rsd):
                self.fail = False
                services.append(self)
            def create_power_assertion(self, type_, name, timeout, details):
                self.assertion = (type_, name, timeout, details)
                return Context(self)
            async def close(self):
                events.append(("closed", self))
        self.service_factory = Service
        self.keep_awake = receiver.ScopedKeepAwake(object(), Service)

    def run_inline(self, coroutine):
        async def immediate_wait(awaitable, timeout):
            return await awaitable
        with patch.object(receiver.asyncio, "wait_for", side_effect=immediate_wait):
            try:
                with self.assertRaises(StopIteration):
                    coroutine.send(None)
            finally:
                coroutine.close()

    def test_renewal_acquires_replacement_before_closing_prior_service(self):
        self.run_inline(self.keep_awake.renew())
        first = self.services[0]
        self.run_inline(self.keep_awake.renew())
        second = self.services[1]
        self.assertEqual(self.events, [("acquired", first), ("acquired", second), ("exited", first), ("closed", first)])
        self.assertEqual(first.assertion[0], "PreventUserIdleSystemSleep")
        self.assertEqual(first.assertion[2], 10)
        self.assertEqual(self.keep_awake.RENEW_SECONDS, 5)

    def test_stop_closes_active_service_once_and_forgets_it(self):
        self.run_inline(self.keep_awake.renew())
        self.run_inline(self.keep_awake.close())
        self.run_inline(self.keep_awake.close())
        self.assertIsNone(self.keep_awake.active)
        self.assertEqual([event[0] for event in self.events], ["acquired", "exited", "closed"])

    def test_failed_acquisition_still_closes_candidate_connection(self):
        def failing_factory(rsd):
            service = self.service_factory(rsd)
            service.fail = True
            return service
        self.keep_awake.service_factory = failing_factory
        with self.assertRaises(ConnectionError):
            self.run_inline(self.keep_awake.renew())
        self.assertIsNone(self.keep_awake.active)
        self.assertEqual([event[0] for event in self.events], ["acquired", "exited", "closed"])


class FreshStillTests(unittest.TestCase):
    def test_channel_reused_but_every_capture_requests_new_device_image(self):
        events = []
        class Provider:
            def __init__(self, rsd):
                self.rsd = rsd
            async def connect(self):
                events.append("provider_connect")
            async def close(self):
                events.append("provider_close")
        class Screenshot:
            def __init__(self, provider):
                self.calls = 0
            async def connect(self):
                events.append("channel_connect")
            async def get_screenshot(self):
                self.calls += 1
                events.append("capture")
                return bytes([self.calls])
            async def close(self):
                events.append("channel_close")
        source = receiver.FreshStillSource(object(), Provider, Screenshot)
        async def immediate_wait(awaitable, timeout):
            return await awaitable
        def complete(coroutine):
            try:
                coroutine.send(None)
            except StopIteration as result:
                return result.value
            finally:
                coroutine.close()
            self.fail("fake service unexpectedly suspended")
        with patch.object(receiver.asyncio, "wait_for", side_effect=immediate_wait):
            self.assertEqual(complete(source.capture()), b"\1")
            self.assertEqual(complete(source.capture()), b"\2")
            complete(source.close())
        self.assertIsNone(source.provider)
        self.assertIsNone(source.screenshot)
        self.assertEqual(events, ["provider_connect", "channel_connect", "capture", "capture", "channel_close", "provider_close"])


class StillStreamTests(unittest.TestCase):
    def drive(self, *, captures_fail=False, assertion_fails=False):
        now = [0.0]
        events, pictures, statuses = [], [], []
        class AssertionContext:
            async def __aenter__(self):
                if assertion_fails:
                    raise OSError()
            async def __aexit__(self, *unused):
                pass
        class Assertion:
            def __init__(self, rsd):
                pass
            def create_power_assertion(self, *args):
                return AssertionContext()
            async def close(self):
                events.append("assertion_closed")
        class Provider:
            def __init__(self, rsd):
                pass
            async def connect(self):
                events.append("provider_connected")
            async def close(self):
                events.append("provider_closed")
        class Screenshot:
            def __init__(self, provider):
                self.count = 0
            async def connect(self):
                pass
            async def get_screenshot(self):
                events.append("new_capture")
                if captures_fail:
                    raise TimeoutError()
                self.count += 1
                return bytes([self.count])
            async def close(self):
                events.append("channel_closed")
        class Writer:
            def frame(self, data):
                pictures.append(data)
            def status(self, code, **details):
                statuses.append(code)
        class DormantTask:
            def cancel(self):
                events.append("renewal_cancelled")
            def __await__(self):
                if False:
                    yield
                return None
        def create_task(coroutine):
            coroutine.close()  # Renewal scheduling is not part of this deterministic test.
            return DormantTask()
        async def immediate_wait(awaitable, timeout):
            return await awaitable
        async def immediate_gather(*awaitables, **unused):
            return [await value for value in awaitables]
        async def convert(data):
            return b"new-png-" + data
        async def pause(delay):
            now[0] += delay
            if len(pictures) == 3:
                raise asyncio.CancelledError()
        operation = receiver.receive_still_stream(object(), Writer(), SimpleNamespace(fps=15, max_height=1600),
            Assertion, Provider, Screenshot, clock=lambda: now[0], pause=pause, convert=convert)
        with patch.object(receiver.asyncio, "wait_for", side_effect=immediate_wait), \
             patch.object(receiver.asyncio, "create_task", side_effect=create_task), \
             patch.object(receiver.asyncio, "gather", side_effect=immediate_gather):
            expected = receiver.StreamFailure if captures_fail else asyncio.CancelledError
            try:
                with self.assertRaises(expected) as caught:
                    operation.send(None)
            finally:
                operation.close()
        return pictures, statuses, events, caught.exception

    def test_each_frame_is_new_and_stop_closes_channel_provider_and_assertion(self):
        pictures, statuses, events, _ = self.drive()
        self.assertEqual(pictures, [b"new-png-\1", b"new-png-\2", b"new-png-\3"])
        self.assertEqual(statuses, ["streaming"])
        self.assertEqual(events.count("provider_connected"), 1)
        self.assertIn("renewal_cancelled", events)
        self.assertIn("channel_closed", events)
        self.assertIn("provider_closed", events)
        self.assertIn("assertion_closed", events)

    def test_repeated_capture_failure_expires_without_republishing_pixels(self):
        pictures, statuses, events, error = self.drive(captures_fail=True)
        self.assertEqual(pictures, [])
        self.assertEqual(statuses, [])
        self.assertEqual(error.reason, "capture_timeout")
        self.assertGreater(error.counters["stillErrors"], 0)
        self.assertGreaterEqual(error.counters["frameIdleMs"], 10000)
        self.assertIn("provider_closed", events)

    def test_failed_keep_awake_does_not_stop_fresh_capture(self):
        pictures, _, events, _ = self.drive(assertion_fails=True)
        self.assertEqual(len(pictures), 3)
        self.assertIn("assertion_closed", events)


if __name__ == "__main__":
    unittest.main()
