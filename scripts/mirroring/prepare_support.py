# SPDX-License-Identifier: GPL-3.0-or-later
"""Explicit installation of verified developer display support; never run by Start."""
import argparse
import asyncio
import hashlib
import importlib.metadata
import json
import logging
import os
from pathlib import Path
import plistlib
import ssl
import tempfile
import time

REVISION = "f0a9fb8ef81df9217fb2d2bcb4e3351af903408b"
BUILD = "27A5228h"
MANIFEST_SHA256 = "27385d7582b03b36bb3104e22b520aee0c47d72fecb4e8ecfe12ef5d966c7012"
APPLE_ROOT_SHA256 = "b0b1730ecbc7ff4505142c49f1295e6eda6bcaed7e2c68c5be91b5a11001f024"
APPLE_ROOT_URL = "https://www.apple.com/appleca/AppleIncRootCertificate.cer"
TSS_URL = "https://gs.apple.com/TSS/controller?action=2"
BASE = f"https://raw.githubusercontent.com/doronz88/DeveloperDiskImage/{REVISION}/PersonalizedImages/Xcode_iOS_DDI_Cryptex/"
FILES = {
    "Cryptex1,GenericDmg": "Image.dmg",
    "Cryptex1,GenericTrustCache": "Image.dmg.trustcache",
    "Cryptex1,CryptexInfoPlist": "Image.dmg.cryptex_info",
    "Cryptex1,GenericVolume": "Image.dmg.root_hash",
}
DOWNLOAD_URLS = {APPLE_ROOT_URL, BASE + "BuildManifest.plist"} | {BASE + name for name in FILES.values()}


class SetupError(Exception):
    """Only fixed, non-identifying status codes may be used as messages."""


def emit(code, **values):
    print(json.dumps({"code": code, **values}, separators=(",", ":")), flush=True)


def assert_regular_path(path):
    if path.is_symlink() or path.is_junction():
        raise SetupError("filesystem_link_not_allowed")
    if path.exists() and not path.is_file():
        raise SetupError("unexpected_cache_entry")


def make_directory(path):
    for ancestor in (path, *path.parents):
        if ancestor.is_symlink() or ancestor.is_junction():
            raise SetupError("filesystem_link_not_allowed")
    path.mkdir(parents=True, exist_ok=True)


def write_atomic(path, data):
    assert_regular_path(path)
    with tempfile.NamedTemporaryFile(dir=path.parent, suffix=".part", delete=False) as temporary:
        temporary.write(data)
        temporary_path = Path(temporary.name)
    os.replace(temporary_path, path)


def download(url, limit):
    if url not in DOWNLOAD_URLS:
        raise SetupError("unexpected_download_url")
    import requests
    started = time.monotonic()
    data = bytearray()
    with requests.get(url, stream=True, timeout=(15, 30), allow_redirects=False, verify=True) as response:
        response.raise_for_status()
        if response.status_code != 200:
            raise SetupError("unexpected_download_status")
        for chunk in response.iter_content(1024 * 1024):
            data.extend(chunk)
            if len(data) > limit or time.monotonic() - started > 300:
                raise SetupError("download_bound_exceeded")
    return bytes(data)


def cache_or_download(path, url, limit):
    assert_regular_path(path)
    if path.exists():
        if path.stat().st_size > limit:
            raise SetupError("cache_bound_exceeded")
        return path.read_bytes()
    return download(url, limit)


def validate_manifest(data):
    if hashlib.sha256(data).hexdigest() != MANIFEST_SHA256:
        raise SetupError("manifest_integrity_failed")
    manifest = plistlib.loads(data)
    if manifest.get("ProductBuildVersion") != BUILD:
        raise SetupError("unexpected_image_build")
    identities = [item for item in manifest.get("BuildIdentities", [])
                  if item.get("Info", {}).get("Variant", "").endswith("Developer Disk Image Cryptex")]
    if len(identities) != 1:
        raise SetupError("unexpected_image_identity")
    identity = identities[0]
    for key, filename in FILES.items():
        entry = identity.get("Manifest", {}).get(key, {})
        digest = entry.get("Digest")
        if entry.get("Info", {}).get("Path") != filename or not isinstance(digest, bytes) or len(digest) != 48:
            raise SetupError("unexpected_image_component")
    return identity


def verify_component(data, digest):
    if hashlib.sha384(data).digest() != digest:
        raise SetupError("image_integrity_failed")


def prepare_assets(root):
    from pymobiledevice3.services.cryptexd import load_cryptex1_assets
    folder = root / "developer-image"
    make_directory(folder)
    manifest_path = folder / "BuildManifest.plist"
    manifest_bytes = cache_or_download(manifest_path, BASE + "BuildManifest.plist", 4 * 1024 * 1024)
    identity = validate_manifest(manifest_bytes)
    for key, filename in FILES.items():
        path = folder / filename
        data = cache_or_download(path, BASE + filename, 1024 * 1024 * 1024)
        verify_component(data, identity["Manifest"][key]["Digest"])
        if not path.exists():
            write_atomic(path, data)
        emit("component_verified", component=filename, bytes=len(data))
    write_atomic(manifest_path, manifest_bytes)
    return load_cryptex1_assets(folder)


def request_apple_ticket(request, root):
    import requests
    # Trust only Apple's published, pinned root for TSS. No OS trust changes.
    # Do not use upstream's HTTP endpoint or disable certificate verification.
    root_der = download(APPLE_ROOT_URL, 65536)
    if hashlib.sha256(root_der).hexdigest() != APPLE_ROOT_SHA256:
        raise SetupError("unexpected_apple_root")
    root_path = root / "apple-root.pem"
    write_atomic(root_path, ssl.DER_cert_to_PEM_cert(root_der).encode("ascii"))
    payload = plistlib.dumps(request.tags())
    started = time.monotonic()
    with requests.post(TSS_URL, data=payload,
                       headers={"Content-Type": 'text/xml; charset="utf-8"', "User-Agent": "InetURL/1.0", "Cache-Control": "no-cache"},
                       timeout=(15, 45), allow_redirects=False, verify=str(root_path), stream=True) as response:
        response.raise_for_status()
        if response.status_code != 200:
            raise SetupError("unexpected_signing_status")
        content = bytearray()
        for chunk in response.iter_content(65536):
            content.extend(chunk)
            if len(content) > 4 * 1024 * 1024 or time.monotonic() - started > 120:
                raise SetupError("signing_response_bound_exceeded")
    content = bytes(content)
    if b"MESSAGE=SUCCESS&" not in content or b"REQUEST_STRING=" not in content:
        raise SetupError("apple_signing_refused")
    signed = plistlib.loads(content.split(b"REQUEST_STRING=", 1)[1])
    ticket = signed.get("Cryptex1,Ticket") or signed.get("ApImg4Ticket")
    if not isinstance(ticket, bytes) or not ticket or len(ticket) > 1024 * 1024:
        raise SetupError("invalid_apple_ticket")
    return ticket


async def prepare_device(root):
    if importlib.metadata.version("pymobiledevice3") != "11.50.0":
        raise SetupError("unsupported_dependency_version")
    from pymobiledevice3.usbmux import list_devices
    from pymobiledevice3.lockdown import create_using_usbmux
    from pymobiledevice3.remote.userspace_tunnel import UserspaceRsdTunnel
    from pymobiledevice3.services.cryptexd import CryptexdService, DDI_CRYPTEX_IDENTIFIER
    from pymobiledevice3.services.mobile_image_mounter import PersonalizedImageMounter, LATEST_DDI_BUILD_ID
    from pymobiledevice3.restore.tss import TSSRequest
    from pymobiledevice3.remote.core_device.display_service import DisplayService
    if LATEST_DDI_BUILD_ID != BUILD:
        raise SetupError("unsupported_dependency_image_build")
    devices = [device for device in await list_devices() if device.is_usb]
    if len(devices) != 1:
        raise SetupError("requires_exactly_one_usb_device")
    serial = devices[0].serial
    async with await create_using_usbmux(serial=serial, connection_type="USB", autopair=False,
                                        pairing_records_cache_folder=root / "state") as lockdown:
        if not lockdown.paired or not await lockdown.get_developer_mode_status():
            raise SetupError("existing_pairing_and_developer_mode_required")
        if not lockdown.product_version.startswith("27."):
            raise SetupError("unsupported_ios_version")
    emit("preflight_ready")
    async with UserspaceRsdTunnel(serial=serial, autopair=False, remotepairing_fallback=False) as rsd:
        service = CryptexdService(rsd)
        installed = await service.copy_installed()
        if any(item.identifier == DDI_CRYPTEX_IDENTIFIER for item in installed):
            emit("developer_image_already_installed")
        else:
            async with PersonalizedImageMounter(rsd) as mounter:
                if await mounter.is_image_mounted(PersonalizedImageMounter.IMAGE_TYPE):
                    raise SetupError("other_developer_image_already_mounted")
            assets = await asyncio.to_thread(prepare_assets, root)
            emit("image_integrity_verified", build=BUILD)
            request = TSSRequest()
            request.add_cryptex1_tags(assets.build_identity, await service.read_personalization_identifiers(),
                                     await service.cryptex_nonce(assets.nonce_domain))
            emit("requesting_apple_signature")
            ticket = await asyncio.to_thread(request_apple_ticket, request, root)
            emit("apple_signature_received")
            await service.install(assets.image, assets.trustcache, ticket, assets.info, assets.volumehash, assets.cryptex1_properties)
            installed = await service.copy_installed()
            if not any(item.identifier == DDI_CRYPTEX_IDENTIFIER for item in installed):
                raise SetupError("developer_image_install_not_confirmed")
            emit("developer_image_installed")
    async with UserspaceRsdTunnel(serial=serial, autopair=False, remotepairing_fallback=False) as rsd:
        present = DisplayService.SERVICE_NAME in (rsd.peer_info or {}).get("Services", {})
        emit("display_readiness", displayServicePresent=present)
        if not present:
            raise SetupError("display_service_unavailable_after_preparation")


def run():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--install", action="store_true", help="explicitly install developer support if it is missing")
    parser.add_argument("--state-dir", required=True, type=Path, help="private local runtime directory")
    args = parser.parse_args()
    if not args.install:
        parser.error("--install is required; ordinary mirroring does not prepare device support")
    root = args.state_dir.absolute()
    logging.disable(logging.CRITICAL)

    async def bounded():
        try:
            make_directory(root)
            make_directory(root / "state")
            make_directory(root / "tmp")
            os.environ["TEMP"] = os.environ["TMP"] = str(root / "tmp")
            os.environ["USBMUXD_SOCKET_ADDRESS"] = "127.0.0.1:27015"
            import pymobiledevice3.common as common
            common._HOMEFOLDER = root / "state"
            await asyncio.wait_for(prepare_device(root), timeout=600)
        except Exception as error:
            emit("setup_failed", reason=str(error) if type(error) is SetupError else "dependency_or_transport_failure",
                 errorType=type(error).__name__)
            return 1
        return 0
    try:
        return asyncio.run(bounded())
    except KeyboardInterrupt:
        emit("setup_cancelled")
        return 130


if __name__ == "__main__":
    raise SystemExit(run())
