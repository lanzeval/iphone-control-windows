#!/usr/bin/env python3
"""Collect checksum-pinned Rust sources omitted by three MSYS2 source archives.

No Cargo/PKGBUILD/build-script execution. Original crate and lock-file bytes are
retained. The librsvg recipe's explicit windows-sys downgrade is covered too.
SPDX-License-Identifier: GPL-3.0-or-later
"""
from __future__ import annotations
import argparse
from concurrent.futures import ThreadPoolExecutor, as_completed
import hashlib
import io
import json
from pathlib import Path
import re
import tarfile
import tomllib
import urllib.request

from gather_sources import Collector, sha256

RECIPES = {
    "mingw-w64-libdovi": "9d9c7ca22ff45570a70a75123885ca3fc402c70ecc92eea356d13f2e115b615d",
    "mingw-w64-librsvg": "0f30dce8a39d1f5b89974b956b20f9dc51a0e6e5439ff4a29dba0b4f83f39d0f",
    "mingw-w64-rav1e": "25fb776e94e0c78d303840121c696a80b8ad8aff798c778bce0d7f3f25ff942b",
}
REGISTRY = "registry+https://github.com/rust-lang/crates.io-index"
LOCK_MEMBERS = {
    "mingw-w64-libdovi": ["dovi_tool-libdovi-3.4.0/Cargo.lock", "dovi_tool-libdovi-3.4.0/dolby_vision/Cargo.lock"],
    "mingw-w64-librsvg": ["librsvg-2.63.4/Cargo.lock"],
    "mingw-w64-rav1e": ["rav1e-0.8.1/Cargo.lock"],
}
# Retrieved from the official immutable crates.io version records, independently
# of the generated acquisition report. Covers the signed recipe's downgrade.
SUPPLEMENTAL_CHECKSUMS = {
    ('windows-sys', '0.60.2'): 'f2f500e4d28234f72040990ec9d39e3a6b950f9f22d3dba18416c35882612bcb',
    ('windows-targets', '0.53.5'): '4945f9f551b88e0d65f3db0bc25c33b8acea4d9e41163edf90dcd0b19f9069f3',
    ('windows_aarch64_gnullvm', '0.53.1'): 'a9d8416fa8b42f5c947f8482c43e7d89e73a173cead56d044f6a56104a6d1b53',
    ('windows_aarch64_msvc', '0.53.1'): 'b9d782e804c2f632e395708e99a94275910eb9100b2114651e04744e9b125006',
    ('windows_i686_gnu', '0.53.1'): '960e6da069d81e09becb0ca57a65220ddff016ff2d6af6a223cf372a506593a3',
    ('windows_i686_gnullvm', '0.53.1'): 'fa7359d10048f68ab8b09fa71c3daccfb0e9b559aed648a8f95469c27057180c',
    ('windows_i686_msvc', '0.53.1'): '1e7ac75179f18232fe9c285163565a57ef8d3c89254a30685b57d83a38d326c2',
    ('windows_x86_64_gnu', '0.53.1'): '9c3842cdd74a865a8066ab39c8a7a473c0778a3f29370b5fd6b4b9aa7df4a499',
    ('windows_x86_64_gnullvm', '0.53.1'): '0ffa179e2d07eee8ad8f57493436566c7cc30ac536a3379fdf008f47f6bb7ae1',
    ('windows_x86_64_msvc', '0.53.1'): 'd6bbff5f0aada427a1e5a6da5f1f98158182f26556f345ac9e04d36d0ebed650',
}
SAFE_CRATE = re.compile(r"[A-Za-z0-9_-]+\Z")
SAFE_VERSION = re.compile(r"[A-Za-z0-9_.+-]+\Z")


def add_crate(crates: dict, name: str, version: str, checksum: str, reference: str) -> None:
    if not SAFE_CRATE.fullmatch(name) or not SAFE_VERSION.fullmatch(version) or not re.fullmatch(r"[0-9a-f]{64}", checksum):
        raise ValueError("Invalid crate identity/checksum")
    key = name, version
    record = crates.setdefault(key, {"name": name, "version": version, "sha256": checksum, "lockfiles": []})
    if record["sha256"] != checksum:
        raise ValueError("Conflicting checksums for immutable crate version")
    if reference not in record["lockfiles"]:
        record["lockfiles"].append(reference)


def read_lock(crates: dict, raw: bytes, reference: str) -> None:
    for package in tomllib.loads(raw.decode("utf-8"))["package"]:
        if "source" not in package:
            continue
        if package["source"] != REGISTRY:
            raise ValueError("Non-registry Rust source needs explicit collection")
        add_crate(crates, package["name"], package["version"], package["checksum"], reference)


def fetch_crate(item: dict, cache: Path) -> dict:
    filename = item["name"] + "-" + item["version"] + ".crate"
    destination = cache / filename
    if destination.is_symlink():
        raise ValueError("Crate cache contains a link")
    url = "https://static.crates.io/crates/" + item["name"] + "/" + filename
    if not destination.exists():
        with urllib.request.urlopen(url, timeout=60) as response:
            if not response.url.startswith("https://static.crates.io/crates/"):
                raise ValueError("Crate redirected outside official storage")
            data = response.read(64 * 1024 * 1024 + 1)
        if len(data) > 64 * 1024 * 1024:
            raise ValueError("Crate exceeds size limit")
        if hashlib.sha256(data).hexdigest() != item["sha256"]:
            raise ValueError("Downloaded crate differs from its lock checksum")
        temporary = destination.with_suffix(".part")
        if temporary.is_symlink():
            raise ValueError("Crate cache contains a link")
        temporary.write_bytes(data)
        temporary.replace(destination)
    if sha256(destination) != item["sha256"]:
        raise ValueError("Cached crate differs from its lock checksum")
    return {**item, "path": "sources/cargo/" + filename, "size": destination.stat().st_size, "url": url}


def main():
    p = argparse.ArgumentParser(description=__doc__)
    p.add_argument("--msys", type=Path, required=True)
    p.add_argument("--cache", type=Path, required=True)
    args = p.parse_args()
    cache = args.cache.resolve()
    audit = json.loads((cache / "source-audit.json").read_text())
    if not audit["all_archives_verified"]:
        raise ValueError("Complete signed-source audit is required first")
    collector = Collector(args.msys, cache, 2 * 1024**3)
    crates, locks = {}, []
    lockroot = cache / "cargo-locks"
    for base, recipe_hash in RECIPES.items():
        item = next(row for row in audit["verified"] if row["base"] == base)
        if item["recipe_sha256"] != recipe_hash or sha256(cache / item["archive"]) != item["sha256"]:
            raise ValueError("Rust recipe changed; update source coverage after review")
        archive = cache / item["archive"]
        members = collector.run("tar.exe", ["-tf", str(archive)]).decode().splitlines()
        for name in members:
            if not name.endswith((".tar.gz", ".tar.xz", ".tar.bz2")):
                continue
            content = collector.run("tar.exe", ["-xOf", str(archive), name], 64 * 1024**2)
            with tarfile.open(fileobj=io.BytesIO(content), mode="r:*") as tar:
                for member in tar.getmembers():
                    if not member.name.endswith("/Cargo.lock") or not member.isfile():
                        continue
                    parts = Path(member.name).parts
                    if ".." in parts or member.name.startswith("/") or "\\" in member.name or member.size > 2 * 1024**2:
                        raise ValueError("Unsafe lockfile path or size")
                    raw = tar.extractfile(member).read()
                    relative = "sources/cargo-locks/" + base + "/" + member.name
                    target = lockroot / base / member.name
                    target.parent.mkdir(parents=True, exist_ok=True)
                    target.write_bytes(raw)
                    locks.append({"path": relative, "sha256": hashlib.sha256(raw).hexdigest(), "size": len(raw),
                                  "source_archive": item["archive"], "nested_archive": name, "member": member.name})
                    read_lock(crates, raw, relative)
    if not all(any("/" + base + "/" in lock["path"] for lock in locks) for base in RECIPES):
        raise ValueError("A Rust component has no bundled lockfile")

    # The signed librsvg recipe runs cargo update -p windows-sys@0.61.2
    # --precise 0.60.2 before --locked fetch. Include the immutable downgraded
    # crate and its added dependency closure, as well as the original lock.
    supplement = list(SUPPLEMENTAL_CHECKSUMS)
    registry_records = []
    for name, version in supplement:
        url = "https://index.crates.io/" + name[:2] + "/" + name[2:4] + "/" + name
        with urllib.request.urlopen(url, timeout=60) as response:
            rows = [json.loads(line) for line in response.read(8 * 1024**2).decode().splitlines()]
        record = next(row for row in rows if row["vers"] == version)
        if record["cksum"] != SUPPLEMENTAL_CHECKSUMS[(name, version)]:
            raise ValueError("Official supplemental crate checksum changed")
        if record["yanked"]:
            raise ValueError("Reviewed supplemental crate version is now yanked; inspect before proceeding")
        # Preserve the registry proof verbatim as a JSON object plus its source URL.
        registry_records.append({"url": url, "record": record})
        add_crate(crates, name, version, record["cksum"], "sources/cargo-registry-supplement.json")
    (cache / "cargo-registry-supplement.json").write_text(json.dumps({"schema": 1,
        "reason": "Signed librsvg PKGBUILD explicitly downgrades windows-sys to0.60.2; added dependency sources are included.",
        "recipe_sha256": RECIPES["mingw-w64-librsvg"], "records": registry_records}, indent=2) + "\n")
    cratecache = cache / "cargo"
    cratecache.mkdir(exist_ok=True)
    results, errors = [], []
    with ThreadPoolExecutor(max_workers=4) as pool:
        futures = {pool.submit(fetch_crate, value, cratecache): key for key, value in crates.items()}
        for future in as_completed(futures):
            try:
                results.append(future.result())
            except Exception as exc:
                errors.append({"crate": futures[future], "error": str(exc)})
            if (len(results) + len(errors)) % 50 == 0:
                print(json.dumps({"verified": len(results), "failed": len(errors), "total": len(crates)}), flush=True)
    report = {"schema": 1, "recipes": RECIPES, "locks": locks, "crates": sorted(results, key=lambda row: row["path"]),
              "errors": errors, "complete": not errors and len(results) == len(crates)}
    (cache / "cargo-audit.json").write_text(json.dumps(report, indent=2) + "\n")
    print(json.dumps({"complete": report["complete"], "crates": len(results), "failed": len(errors),
                      "bytes": sum(row["size"] for row in results)}), flush=True)
    if errors:
        raise SystemExit(1)


if __name__ == "__main__":
    main()
