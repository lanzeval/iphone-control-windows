#!/usr/bin/env python3
# SPDX-License-Identifier: GPL-3.0-or-later
# RTP/HEVC and Apple RTCP feedback adapted from pymobiledevice3 11.50.0.
# See NOTICE.md and COPYING. No screen contents are written to disk.
"""Local USB/Wi-Fi screen receiver. IPM1 stdout; stdin stop or EOF ends it."""
from __future__ import annotations

import argparse
import asyncio
import contextlib
import importlib.metadata
import io
import json
import logging
import os
from pathlib import Path
import re
import struct
import sys
import tempfile
import threading
import time
from collections import deque

MAX_FRAME = 8 * 1024 * 1024
TRAILER = bytes.fromhex("04f00ac0000003000004ec0ab003")
STATUS_CODES = frozenset({"starting", "connecting", "streaming", "device_not_found",
    "multiple_devices", "pairing_required", "developer_mode_required",
    "developer_support_required", "missing_dependency", "disconnected", "unavailable",
    "wireless_ready", "wireless_setup_required", "wireless_device_not_found"})
DIAGNOSTIC_REASONS = frozenset({"heartbeat", "video_timeout", "capture_timeout", "transport_error", "stream_task_error", "keep_awake_unavailable", "stopped"})
COUNTER_NAMES = frozenset({"packets", "decodedFrames", "encodedFrames", "decodeErrors", "gaps",
    "keyRequests", "frameIdleMs", "videoIdleMs", "packetIdleMs", "keepAwakeRenewals", "keepAwakeErrors",
    "stillFrames", "stillErrors"})
IDLE_REFRESH_SECONDS = 1.5
FRAME_TIMEOUT_SECONDS = 10.0


class StreamHealth:
    """Counters and monotonic ages only; never device data or exception strings."""
    def __init__(self, clock=time.monotonic):
        self.clock = clock
        self.last_frame = self.last_packet = clock()
        self.last_fresh = self.last_frame
        self.decoded = self.encoded = self.decode_errors = self.gaps = 0
        self.stills = self.still_errors = 0
        self.keep_awake = None

    def frame_age(self):
        return max(0.0, self.clock() - self.last_frame)

    def decoded_frame(self):
        self.last_frame = self.clock()
        self.last_fresh = self.last_frame
        self.decoded += 1

    def fresh_age(self):
        return max(0.0, self.clock() - self.last_fresh)

    def still_frame(self):
        self.last_fresh = self.clock()
        self.stills += 1

    def needs_still(self):
        return self.frame_age() >= IDLE_REFRESH_SECONDS and self.fresh_age() >= 1.0

    def snapshot(self, receiver, feedback):
        return {"packets": receiver.packets, "decodedFrames": self.decoded,
            "encodedFrames": self.encoded, "decodeErrors": self.decode_errors, "gaps": self.gaps,
            "keyRequests": feedback.key_requests, "frameIdleMs": int(self.fresh_age() * 1000),
            "videoIdleMs": int(self.frame_age() * 1000), "stillFrames": self.stills, "stillErrors": self.still_errors,
            "packetIdleMs": int(max(0.0, self.clock() - self.last_packet) * 1000),
            "keepAwakeRenewals": self.keep_awake.renewals if self.keep_awake is not None else 0,
            "keepAwakeErrors": self.keep_awake.errors if self.keep_awake is not None else 0}


class StreamFailure(ConnectionError):
    def __init__(self, reason, counters):
        super().__init__()
        self.reason = reason if reason in DIAGNOSTIC_REASONS else "stream_task_error"
        self.counters = counters


class KeepAwakeFailure(Exception):
    pass


class ScopedKeepAwake:
    """Short-lived power assertions; no Auto-Lock setting is changed.

    The service has no documented explicit release command. We close its connection
    on replacement/stop and request a ten-second timeout as a device-side backstop.
    Immediate release is not assumed; expiration is best effort on the device.
    """
    TIMEOUT_SECONDS = 10
    RENEW_SECONDS = 5

    def __init__(self, rsd, service_factory):
        self.rsd, self.service_factory = rsd, service_factory
        self.active = None
        self.renewals = 0
        self.errors = 0

    @staticmethod
    async def release(pair):
        if pair is None:
            return
        service, context = pair
        try:
            with contextlib.suppress(Exception):
                await asyncio.wait_for(context.__aexit__(None, None, None), 0.5)
        finally:
            with contextlib.suppress(Exception):
                await asyncio.wait_for(service.close(), 0.5)

    async def renew(self):
        service = self.service_factory(self.rsd)
        context = service.create_power_assertion("PreventUserIdleSystemSleep", "iPhoneControl.Mirroring",
            self.TIMEOUT_SECONDS, "Keep the display awake during the active mirroring session")
        try:
            await asyncio.wait_for(context.__aenter__(), 2)
        except BaseException:
            await self.release((service, context))
            raise
        previous, self.active = self.active, (service, context)
        self.renewals += 1
        await self.release(previous)

    async def run(self):
        while True:
            await asyncio.sleep(self.RENEW_SECONDS)
            try:
                await self.renew()
            except Exception:
                self.errors += 1  # Best effort: never stop an otherwise healthy view.

    async def close(self):
        previous, self.active = self.active, None
        await self.release(previous)


class FreshStillSource:
    """Reuses a screenshot-only DVT channel on the exact same RSD/USB device."""
    def __init__(self, rsd, provider_factory, screenshot_factory):
        self.rsd, self.provider_factory, self.screenshot_factory = rsd, provider_factory, screenshot_factory
        self.provider = self.screenshot = None

    async def connect(self):
        if self.screenshot is not None:
            return
        self.provider = self.provider_factory(self.rsd)
        try:
            await self.provider.connect()
            self.screenshot = self.screenshot_factory(self.provider)
            await self.screenshot.connect()
        except BaseException:
            await self.close()
            raise

    async def capture(self):
        await self.connect()
        data = await self.screenshot.get_screenshot()
        if not isinstance(data, bytes) or not 1 <= len(data) <= 32 * 1024 * 1024:
            raise ValueError("invalid still size")
        return data

    async def close(self):
        screenshot, provider = self.screenshot, self.provider
        self.screenshot = self.provider = None
        for item in (screenshot, provider):
            if item is not None:
                with contextlib.suppress(Exception):
                    await asyncio.wait_for(item.close(), 0.5)


class PacketWriter:
    """One pending image replaces its predecessor; a slow reader never queues video."""
    def __init__(self, output, failed):
        self.output, self.failed = output, failed
        self.condition = threading.Condition()
        self.statuses = deque(maxlen=8)
        self.latest = None
        self.closed = False
        self.thread = threading.Thread(target=self._run, daemon=True)
        self.thread.start()

    def status(self, code, *, reason=None, counters=None):
        if code not in STATUS_CODES:
            code = "unavailable"
        message = {"code": code}
        if reason in DIAGNOSTIC_REASONS:
            message["reason"] = reason
        if counters:
            message["counters"] = {key: min(max(value, 0), 2**53 - 1) for key, value in counters.items()
                if key in COUNTER_NAMES and type(value) is int}
        with self.condition:
            self.statuses.append(json.dumps(message, separators=(",", ":")).encode())
            self.condition.notify()

    def frame(self, data, kind=2):
        if kind not in (2, 3):
            raise ValueError("invalid image kind")
        if len(data) > MAX_FRAME:
            raise ValueError("oversize frame")
        with self.condition:
            if not self.closed:
                self.latest = (kind, data)
                self.condition.notify()

    def close(self):
        with self.condition:
            self.closed = True
            self.latest = None
            self.condition.notify()
        # A broken/non-reading parent must not prevent stream cleanup or exit.
        self.thread.join(timeout=0.5)

    def _run(self):
        try:
            self.output.write(b"IPM1")
            self.output.flush()
            while True:
                with self.condition:
                    self.condition.wait_for(lambda: self.closed or self.statuses or self.latest is not None)
                    if self.statuses:
                        kind, data = 1, self.statuses.popleft()
                    elif self.closed:
                        return
                    else:
                        kind, data = self.latest
                        self.latest = None
                self.output.write(struct.pack("<BI", kind, len(data)))
                self.output.write(data)
                self.output.flush()
        except (OSError, ValueError):
            self.failed()


class HevcReassembler:
    """Bounded RFC 7798 reassembly; gaps discard the entire access unit."""
    def __init__(self):
        self.fu = bytearray()
        self.units = []
        self.size = 0
        self.last_seq = None
        self.corrupt = False
        self.parameters = {}
        self.highest_seq = 0
        self.packets = 0
        self.timestamp = 0
        self.frame_packets = 0
        self.last_frame_packets = 0
        self.gap = False

    def _nal(self, nal):
        if nal.endswith(TRAILER):
            nal = nal[:-len(TRAILER)]
        if len(nal) < 2:
            self.corrupt = True
            return
        self.size += len(nal)
        if self.size > MAX_FRAME or len(self.units) >= 1024:
            raise ValueError("access unit too large")
        kind = (nal[0] >> 1) & 63
        if kind in (32, 33, 34):
            if len(nal) > 65536:
                raise ValueError("parameter set too large")
            self.parameters[kind] = nal
        self.units.append(nal)

    def feed(self, data):
        if len(data) < 12 or data[0] >> 6 != 2 or 64 <= data[1] & 127 <= 95:
            return None
        header = 12 + (data[0] & 15) * 4
        if data[0] & 16:
            if header + 4 > len(data):
                return None
            header += 4 + int.from_bytes(data[header + 2:header + 4], "big") * 4
        padding = data[-1] if data[0] & 32 else 0
        if (data[0] & 32 and not padding) or header + 2 > len(data) - padding:
            return None
        seq = int.from_bytes(data[2:4], "big")
        if self.last_seq is not None:
            advance = (seq - self.last_seq) & 65535
            if advance == 0 or advance >= 32768:
                return None  # Duplicate or late packet cannot corrupt newer data.
            if advance != 1:
                self.fu.clear()
                self.corrupt = self.gap = True
            self.highest_seq += advance
        else:
            self.highest_seq = seq
        self.last_seq = seq
        self.packets += 1
        self.frame_packets += 1
        self.timestamp = int.from_bytes(data[4:8], "big")
        payload = data[header:len(data) - padding]
        kind = (payload[0] >> 1) & 63
        if kind == 48:
            pos = 2
            while pos + 2 <= len(payload):
                size = int.from_bytes(payload[pos:pos + 2], "big")
                pos += 2
                if size < 2 or pos + size > len(payload):
                    self.corrupt = True
                    break
                self._nal(payload[pos:pos + size])
                pos += size
            if pos != len(payload):
                self.corrupt = True
        elif kind == 49:
            if len(payload) < 3:
                self.corrupt = True
            else:
                flags = payload[2]
                if flags & 128:
                    self.fu[:] = bytes([(payload[0] & 129) | ((flags & 63) << 1), payload[1]])
                elif not self.fu:
                    self.corrupt = True
                if self.fu:
                    self.fu.extend(payload[3:])
                    if len(self.fu) > MAX_FRAME:
                        raise ValueError("fragment too large")
                    if flags & 64:
                        self._nal(bytes(self.fu))
                        self.fu.clear()
        elif kind < 48:
            self._nal(payload)
        else:
            self.corrupt = True
        if not data[1] & 128:
            return None
        self.last_frame_packets, self.frame_packets = self.frame_packets, 0
        units = self.units if not self.corrupt and not self.fu else []
        key = any((nal[0] >> 1) & 63 in (19, 20, 21) for nal in units)
        self.units, self.size, self.corrupt = [], 0, False
        self.fu.clear()
        return units, key


class Feedback:
    """Apple RCTL pacing plus RFC 3550 receiver reports and recovery PLI."""
    def __init__(self, transport, sender_ip, config, receiver, health=None):
        self.transport, self.ip, self.receiver = transport, sender_ip, receiver
        self.port = int(config.get("SourcePort", 0))
        self.local = int(config.get("RemoteSSRC", 0)) & 0xFFFFFFFF
        self.remote = int(config.get("LocalSSRC", 0)) & 0xFFFFFFFF
        self.health = health or StreamHealth()
        self.last_pli = float("-inf")
        self.key_requests = 0
        self.next_rr = 0.0
        if not 1 <= self.port <= 65535 or not self.local or not self.remote:
            raise ValueError("missing feedback endpoint")

    async def send(self, packet):
        await self.transport.sendto(packet, self.ip, self.port)

    async def receipt(self):
        await self.send(struct.pack("!BBHIII", 128, 204, 3, self.local, 5, self.receiver.timestamp))

    async def request_key(self):
        now = self.health.clock()
        if now - self.last_pli >= 1:
            self.last_pli = now
            await self.send(struct.pack("!BBHII", 129, 206, 2, self.local, self.remote))
            self.key_requests += 1

    async def tick(self):
        # Static video may legitimately stop producing pictures. Feedback maintains
        # the session; PLI is only for initial/recovery pictures, not false freshness.
        if not self.health.decoded and self.health.frame_age() >= IDLE_REFRESH_SECONDS:
            await self.request_key()
        r = self.receiver
        if not r.packets:
            return
        ts = r.timestamp
        await self.send(struct.pack("!BBHI4sIIIII", 128, 204, 7, self.local, b"RCTL", 0x85000004,
            ((ts >> 8) & 65535) << 16, r.last_frame_packets,
            ((ts // 24) & 65535) << 16, ((r.packets & 65535) << 16) | 0xEA61))
        if self.health.clock() >= self.next_rr:
            self.next_rr = self.health.clock() + 1
            rr = struct.pack("!BBHIIIIIII", 129, 201, 7, self.local, self.remote, 0,
                r.highest_seq & 0xFFFFFFFF, 0, 0, 0)
            sdes = struct.pack("!BBHI4s", 129, 202, 2, self.local, b"\x01\0\0\0")
            await self.send(rr + sdes)

    async def run(self):
        while True:
            await asyncio.sleep(0.05)
            await self.tick()


def validate_dimensions(width, height):
    if not 1 <= width <= 8192 or not 1 <= height <= 8192 or width * height > 24_000_000:
        raise ValueError("invalid frame dimensions")


def encode_image(image, max_height):
    validate_dimensions(image.width, image.height)
    # The longer edge is bounded too, so rotation cannot create giant PNG packets.
    image.thumbnail((max_height, max_height))
    output = io.BytesIO()
    image.save(output, format="PNG", compress_level=1)
    data = output.getvalue()
    if len(data) > MAX_FRAME:
        raise ValueError("oversize PNG")
    return data


def encode_png(frame, max_height):
    validate_dimensions(frame.width, frame.height)
    return encode_image(frame.to_image(), max_height)


def encode_still_png(data, max_height):
    from PIL import Image
    with Image.open(io.BytesIO(data)) as image:
        if image.format not in ("PNG", "TIFF"):
            raise ValueError("unsupported still format")
        validate_dimensions(image.width, image.height)
        return encode_image(image, max_height)


def encode_jpeg(frame, max_height):
    validate_dimensions(frame.width, frame.height)
    # Resize in libswscale before copying pixels into Pillow. JPEG avoids PNG's
    # compression cost on the human preview path; agents never receive this path.
    scale = min(1.0, max_height / max(frame.width, frame.height))
    width, height = max(1, round(frame.width * scale)), max(1, round(frame.height * scale))
    image = frame.reformat(width=width, height=height, format="rgb24").to_image()
    output = io.BytesIO()
    image.save(output, format="JPEG", quality=82, subsampling=0, optimize=False)
    data = output.getvalue()
    if len(data) > MAX_FRAME or not data.startswith(b"\xff\xd8") or not data.endswith(b"\xff\xd9"):
        raise ValueError("invalid JPEG")
    return data


def rtcp_health(data, expected_ssrc):
    """Accept complete RTCP compound packets from this stream, not arbitrary UDP."""
    pos, matched, ended = 0, False, False
    while pos < len(data):
        if pos + 8 > len(data) or data[pos] >> 6 != 2 or not 200 <= data[pos + 1] <= 207:
            return False, False
        size = (int.from_bytes(data[pos + 2:pos + 4], "big") + 1) * 4
        kind, count = data[pos + 1], data[pos] & 31
        minimum = {200: 28 + count * 24, 201: 8 + count * 24,
            202: 8, 203: max(8, 4 + count * 4), 204: 12,
            205: 12, 206: 12, 207: 8}[kind]
        if size < minimum or pos + size > len(data):
            return False, False
        if int.from_bytes(data[pos + 4:pos + 8], "big") == expected_ssrc:
            matched = True
            ended |= data[pos + 1] == 203
        pos += size
    return matched, ended


def rtp_matches(data, expected_ssrc):
    return (len(data) >= 12 and data[0] >> 6 == 2 and not 64 <= data[1] & 127 <= 95
        and int.from_bytes(data[8:12], "big") == expected_ssrc)


def video_is_alive(health, streaming):
    # Before the first image, require an actual picture. Afterward an unchanged
    # display stays healthy while authenticated stream traffic continues.
    age = health.clock() - health.last_packet if streaming else health.frame_age()
    return age <= FRAME_TIMEOUT_SECONDS


async def receive_video(service, rsd, writer, options, av, UserspaceUdp, PowerAssertionService):
    transport = UserspaceUdp()  # Explicitly no host UDP/listener fallback.
    attempted = False
    feedback_task = encode_task = keep_awake_task = None
    keep_awake = ScopedKeepAwake(rsd, PowerAssertionService)
    latest = None
    available = asyncio.Event()
    receiver = HevcReassembler()
    decoder = None
    need_key = True
    health = None
    feedback = None
    streaming = False

    def publish(data):
        nonlocal streaming
        if not streaming:
            streaming = True
            writer.status("streaming")
        writer.frame(data, kind=3)

    async def encode_latest():
        nonlocal latest
        while True:
            await available.wait()
            available.clear()
            frame, latest = latest, None
            if frame is None:
                continue
            began = time.monotonic()
            data = await asyncio.to_thread(encode_jpeg, frame, options.max_height)
            health.encoded += 1
            publish(data)
            await asyncio.sleep(max(0, 1 / options.fps - (time.monotonic() - began)))

    try:
        try:
            await keep_awake.renew()
        except Exception:
            keep_awake.errors += 1
        keep_awake_task = asyncio.create_task(keep_awake.run())
        attempted = True
        answer = await asyncio.wait_for(service.start_video_stream(transport.local_ip, transport.port,
            rsd.service.address[0], timeout=10, fec_enabled=False, ltrp_enabled=False), 15)
        health = StreamHealth()
        health.keep_awake = keep_awake
        feedback = Feedback(transport, rsd.service.address[0], answer["connection"]["streamConfig"], receiver, health)
        feedback_task = asyncio.create_task(feedback.run())
        encode_task = asyncio.create_task(encode_latest())
        next_diagnostic = health.clock() + 5
        while True:
            if not video_is_alive(health, streaming):
                raise StreamFailure("video_timeout", health.snapshot(receiver, feedback))
            if streaming and health.clock() >= next_diagnostic:
                next_diagnostic = health.clock() + 5
                writer.status("streaming", reason="heartbeat", counters=health.snapshot(receiver, feedback))
            for task in (feedback_task, encode_task, keep_awake_task):
                if task.done():
                    task.result()
                    raise RuntimeError("stream task ended")
            try:
                data = await asyncio.wait_for(transport.recv(), 1)
            except TimeoutError:
                continue
            valid_rtcp, ended = rtcp_health(data, feedback.remote)
            if ended:
                raise StreamFailure("transport_error", health.snapshot(receiver, feedback))
            packets_before = receiver.packets
            result = receiver.feed(data) if rtp_matches(data, feedback.remote) else None
            if valid_rtcp or receiver.packets != packets_before:
                health.last_packet = health.clock()
            if receiver.gap:
                receiver.gap = False
                health.gaps += 1
                need_key = True
            if result is None:
                continue
            await feedback.receipt()
            units, key = result
            if need_key and (not key or len(receiver.parameters) != 3):
                await feedback.request_key()
                continue
            if not units:
                need_key = True
                await feedback.request_key()
                continue
            if need_key:
                decoder = av.CodecContext.create("hevc", "r")
                decoder.thread_count = 2
                units = [receiver.parameters[k] for k in (32, 33, 34)] + units
                need_key = False
            try:
                frames = decoder.decode(av.Packet(b"".join(b"\0\0\0\1" + unit for unit in units)))
            except av.error.FFmpegError:
                health.decode_errors += 1
                need_key = True
                await feedback.request_key()
                continue
            for frame in frames:
                health.decoded_frame()
                latest = frame
                available.set()
            if frames:
                # A continuous in-memory UDP backlog must not starve feedback or
                # the latest-frame encoder on the same asyncio event loop.
                await asyncio.sleep(0)
    except StreamFailure:
        raise
    except Exception as error:
        if isinstance(error, KeepAwakeFailure):
            raise StreamFailure("keep_awake_unavailable", health.snapshot(receiver, feedback) if health and feedback else {}) from None
        if health is not None and feedback is not None:
            reason = "transport_error" if isinstance(error, (ConnectionError, OSError, TimeoutError)) else "stream_task_error"
            raise StreamFailure(reason, health.snapshot(receiver, feedback)) from None
        raise
    finally:
        for task in (feedback_task, encode_task, keep_awake_task):
            if task is not None:
                task.cancel()
        for task in (feedback_task, encode_task, keep_awake_task):
            if task is not None:
                with contextlib.suppress(asyncio.CancelledError, Exception):
                    await task
        latest = None
        await keep_awake.close()
        if attempted:
            with contextlib.suppress(Exception):
                await asyncio.wait_for(service.stop_media_stream(stop_all=True), 3)
        transport.close()


async def receive_still_stream(rsd, writer, options, PowerAssertionService, DvtProvider, Screenshot,
                               *, clock=time.monotonic, pause=asyncio.sleep, convert=None):
    """Request each current picture over one persistent DVT channel.

    DVT is deliberately the only active image source. A quiet display must still
    yield a new screenshot response; old image bytes are never republished.
    """
    keep_awake = ScopedKeepAwake(rsd, PowerAssertionService)
    source = FreshStillSource(rsd, DvtProvider, Screenshot)
    keep_awake_task = None
    health = StreamHealth(clock)
    streaming = False
    next_diagnostic = clock() + 5

    def counters():
        return {"stillFrames": health.stills, "stillErrors": health.still_errors,
            "encodedFrames": health.encoded, "frameIdleMs": int(health.fresh_age() * 1000),
            "keepAwakeRenewals": keep_awake.renewals, "keepAwakeErrors": keep_awake.errors}

    async def default_convert(data):
        return await asyncio.to_thread(encode_still_png, data, options.max_height)

    convert = convert or default_convert
    try:
        try:
            await keep_awake.renew()
        except Exception:
            keep_awake.errors += 1
        keep_awake_task = asyncio.create_task(keep_awake.run())
        while True:
            began = clock()
            if health.fresh_age() > FRAME_TIMEOUT_SECONDS:
                raise StreamFailure("capture_timeout", counters())
            try:
                data = await asyncio.wait_for(source.capture(), 2.5)
                png = await convert(data)
                if len(png) > MAX_FRAME:
                    raise ValueError("oversize PNG")
                writer.frame(png)
                health.encoded += 1
                health.still_frame()
                if not streaming:
                    streaming = True
                    writer.status("streaming")
            except Exception:
                health.still_errors += 1
                await source.close()
                await pause(0.5)
            if streaming and clock() >= next_diagnostic:
                next_diagnostic = clock() + 5
                writer.status("streaming", reason="heartbeat", counters=counters())
            # No overlapping requests or work queue: capture/encode/write-latest,
            # then pace. A slow decoder or parent cannot accumulate screenshots.
            await pause(max(0.01, (1 / options.fps) - (clock() - began)))
    finally:
        if keep_awake_task is not None:
            keep_awake_task.cancel()
            with contextlib.suppress(asyncio.CancelledError, Exception):
                await keep_awake_task
        await asyncio.gather(keep_awake.close(), source.close(), return_exceptions=True)


def load_wireless_target(state):
    """Only explicit Prepare Wi-Fi writes this local, ignored selection."""
    path = state / "wireless-target.json"
    try:
        if path.stat().st_size > 1024:
            return None
        value = json.loads(path.read_text(encoding="utf-8"))
        target = value.get("target")
        if value.get("version") == 1 and isinstance(target, str) and re.fullmatch(r"[A-Za-z0-9-]{8,128}", target):
            return target
    except (OSError, ValueError, AttributeError):
        pass
    return None


def store_wireless_target(state, target):
    if not isinstance(target, str) or not re.fullmatch(r"[A-Za-z0-9-]{8,128}", target):
        raise ValueError("invalid local target")
    temporary = state / "wireless-target.tmp"
    temporary.write_text(json.dumps({"version": 1, "target": target}), encoding="utf-8")
    temporary.replace(state / "wireless-target.json")


async def find_wireless_lockdown(target, discover):
    """Discovery offers only existing records and rejects any mismatched device."""
    generator = discover(udid=target, only_paired=True, timeout=8)
    try:
        async for _, lockdown in generator:
            if lockdown.paired and lockdown.udid == target:
                return lockdown
            await lockdown.close()
        return None
    finally:
        await generator.aclose()


def paired_tunnel(lockdown):
    """Pinned upstream tunnel lifecycle, with an explicitly selected paired client.

    The upstream convenience wrapper begins with usbmux even for Wi-Fi. Select
    the lockdown transport ourselves, then reuse its singleton, UDP and teardown
    behavior. No remote pairing fallback, OS tunnel, listener or firewall change.
    """
    import pymobiledevice3.remote.userspace_tunnel as userspace
    import pymobiledevice3.remote.tunnel_service as tunnels

    class SelectedTunnel(userspace.UserspaceRsdTunnel):
        async def _aopen_locked(self):
            if userspace._active_tunnel is not None:
                raise RuntimeError("tunnel already active")
            stack = contextlib.AsyncExitStack()
            stack.push_async_callback(lockdown.close)
            tunnels.USE_USERSPACE_TUNNEL = True
            try:
                provider = await tunnels.CoreDeviceTunnelProxy.create(lockdown)
                stack.push_async_callback(provider.close)
                result = await stack.enter_async_context(provider.start_tcp_tunnel())
                self.tun = result.client.tun
                self.tun.set_peer(result.address)
                dial = await stack.enter_async_context(userspace.UserspaceDialPlane(self.tun, result.address))
                rsd = userspace.RemoteServiceDiscoveryService((result.address, result.port),
                    open_connection=dial.dial, auxiliary_metadata=result.auxiliary_metadata)
                stack.push_async_callback(rsd.close)
                await rsd.connect()
            except BaseException:
                try:
                    await stack.aclose()
                finally:
                    tunnels.USE_USERSPACE_TUNNEL = False
                    self.tun = None
                raise
            self._exit_stack, self.rsd = stack, rsd
            userspace._active_tunnel, userspace.USERSPACE_ACTIVE = self, True
            self._transport_watcher = asyncio.create_task(self._watch_transport_closed(result.client),
                name="mirror-transport-watcher")
            return rsd

    return SelectedTunnel(serial=lockdown.udid, autopair=False, remotepairing_fallback=False)


async def prepare_wireless(lockdown, writer, state):
    # This is the only settings mutation in this helper and is reachable only
    # through the explicit --prepare-wifi action, never through Start.
    if not await asyncio.wait_for(lockdown.get_enable_wifi_connections(), 5):
        await asyncio.wait_for(lockdown.set_enable_wifi_connections(True), 5)
    if not await asyncio.wait_for(lockdown.get_enable_wifi_connections(), 5):
        writer.status("wireless_setup_required")
        return 1
    store_wireless_target(state, lockdown.udid)
    writer.status("wireless_ready")
    return 0


async def session(writer, options, state):
    try:
        if importlib.metadata.version("pymobiledevice3") != "11.50.0":
            writer.status("missing_dependency")
            return 1
        import pymobiledevice3.common as common
        common._HOMEFOLDER = state / "state"
        from pymobiledevice3.usbmux import list_devices
        from pymobiledevice3.lockdown import create_using_usbmux, get_mobdev2_lockdowns
        from pymobiledevice3.services.power_assertion import PowerAssertionService
    except (ImportError, importlib.metadata.PackageNotFoundError):
        writer.status("missing_dependency")
        return 1
    writer.status("connecting")
    if options.prepare_wifi or options.transport == "usb":
        devices = [device for device in await asyncio.wait_for(list_devices(), 5) if device.is_usb]
        if len(devices) != 1:
            writer.status("multiple_devices" if devices else "device_not_found")
            return 1
        lockdown = await asyncio.wait_for(create_using_usbmux(serial=devices[0].serial, connection_type="USB",
            autopair=False, pairing_records_cache_folder=state / "state"), 8)
    else:
        target = load_wireless_target(state)
        if target is None:
            writer.status("wireless_setup_required")
            return 1
        lockdown = await asyncio.wait_for(find_wireless_lockdown(target, get_mobdev2_lockdowns), 20)
        if lockdown is None:
            writer.status("wireless_device_not_found")
            return 1
    try:
        if not lockdown.paired:
            writer.status("pairing_required")
            return 1
        if options.prepare_wifi:
            return await prepare_wireless(lockdown, writer, state)
        if not await asyncio.wait_for(lockdown.get_developer_mode_status(), 5):
            writer.status("developer_mode_required")
            return 1
        tunnel = paired_tunnel(lockdown)
        try:
            rsd = await asyncio.wait_for(tunnel.aopen(), 15)
            if options.mode == "human":
                import av
                from pymobiledevice3.remote.userspace_tunnel import UserspaceUdp
                from pymobiledevice3.remote.core_device.display_service import DisplayService
                if DisplayService.SERVICE_NAME not in (rsd.peer_info or {}).get("Services", {}):
                    writer.status("developer_support_required")
                    return 1
                async with DisplayService(rsd) as service:
                    await receive_video(service, rsd, writer, options, av, UserspaceUdp, PowerAssertionService)
            else:
                from pymobiledevice3.services.dvt.instruments.dvt_provider import DvtProvider
                from pymobiledevice3.services.dvt.instruments.screenshot import Screenshot
                if DvtProvider.RSD_SERVICE_NAME not in (rsd.peer_info or {}).get("Services", {}):
                    writer.status("developer_support_required")
                    return 1
                await receive_still_stream(rsd, writer, options, PowerAssertionService, DvtProvider, Screenshot)
        finally:
            with contextlib.suppress(Exception):
                await asyncio.wait_for(tunnel.aclose(), 4)
    finally:
        with contextlib.suppress(Exception):
            await asyncio.wait_for(lockdown.close(), 1)


async def run(writer, stop, options, state):
    work = asyncio.create_task(session(writer, options, state))
    stopped = asyncio.create_task(stop.wait())
    try:
        done, _ = await asyncio.wait((work, stopped), return_when=asyncio.FIRST_COMPLETED)
        if stopped in done:
            work.cancel()
            with contextlib.suppress(asyncio.CancelledError, Exception):
                await work
            return 0
        else:
            try:
                return await work or 0
            except Exception as error:
                # Never serialize dependency errors: they can contain device identities.
                name = type(error).__name__
                if isinstance(error, StreamFailure):
                    writer.status("disconnected", reason=error.reason, counters=error.counters)
                elif name in {"NotPairedError", "PairingError", "InvalidHostIDError", "PairingDialogResponsePendingError"}:
                    writer.status("pairing_required")
                elif isinstance(error, (ImportError, importlib.metadata.PackageNotFoundError)):
                    writer.status("missing_dependency")
                elif isinstance(error, (ConnectionError, OSError, TimeoutError)):
                    writer.status("disconnected")
                else:
                    writer.status("unavailable")
                return 1
    finally:
        stopped.cancel()


def main():
    logging.disable(logging.CRITICAL)
    parser = argparse.ArgumentParser(description="Local USB/Wi-Fi screen receiver")
    parser.add_argument("--mode", choices=("human", "agent"), default="agent")
    parser.add_argument("--transport", choices=("usb", "wifi"), default="usb")
    parser.add_argument("--prepare-wifi", action="store_true", help="Explicitly enable Wi-Fi access for the one paired USB iPhone")
    parser.add_argument("--max-height", type=int, default=1600, choices=range(320, 1601), metavar="320..1600")
    parser.add_argument("--fps", type=int, default=15, choices=range(1, 61), metavar="1..60")
    parser.add_argument("--state-dir", type=Path, help="Absolute path to private local runtime state")
    options = parser.parse_args()
    if options.state_dir is not None and not options.state_dir.is_absolute():
        parser.error("--state-dir must be absolute")
    if options.prepare_wifi and options.state_dir is None:
        parser.error("--prepare-wifi requires --state-dir")
    output, input_descriptor = sys.stdout.buffer, sys.stdin.fileno()
    # Dependency libraries cannot accidentally add text to the binary protocol or logs.
    quiet = open(os.devnull, "w")
    sys.stdout = sys.stderr = quiet
    os.environ["USBMUXD_SOCKET_ADDRESS"] = "127.0.0.1:27015"
    loop = asyncio.new_event_loop()
    asyncio.set_event_loop(loop)
    stop = asyncio.Event()

    def request_stop():
        with contextlib.suppress(RuntimeError):
            loop.call_soon_threadsafe(stop.set)

    def stdin_watch():
        # Raw reads avoid holding Python's buffered-stdin lock during interpreter
        # shutdown if the stream fails while the parent's stdin pipe remains open.
        pending = bytearray()
        try:
            while True:
                chunk = os.read(input_descriptor, 16)
                if not chunk:
                    request_stop()
                    return
                pending.extend(chunk)
                if b"\n" in pending:
                    line, _, rest = pending.partition(b"\n")
                    pending[:] = rest
                    if line.strip().lower() == b"stop":
                        request_stop()
                        return
                if len(pending) >= 16:
                    request_stop()
                    return
        except OSError:
            request_stop()

    writer = PacketWriter(output, request_stop)
    writer.status("starting")
    threading.Thread(target=stdin_watch, daemon=True).start()
    result = 1
    try:
        # Pairing is read from the existing OS store. Temporary service TLS material is
        # confined here and removed when this receiver exits; media is never saved.
        with contextlib.ExitStack() as cleanup:
            state = options.state_dir or Path(cleanup.enter_context(tempfile.TemporaryDirectory(prefix="iphone-control-mirror-")))
            state.mkdir(parents=True, exist_ok=True)
            temporary = state / "tmp"
            temporary.mkdir(exist_ok=True)
            os.environ["TEMP"] = os.environ["TMP"] = str(temporary)
            tempfile.tempdir = str(temporary)
            result = loop.run_until_complete(run(writer, stop, options, state))
            loop.run_until_complete(loop.shutdown_asyncgens())
            loop.run_until_complete(loop.shutdown_default_executor(timeout=1))
    except BaseException:
        writer.status("unavailable")
    finally:
        writer.close()
        loop.close()
    return result


if __name__ == "__main__":
    raise SystemExit(main())
