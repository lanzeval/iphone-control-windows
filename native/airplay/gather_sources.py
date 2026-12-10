#!/usr/bin/env python3
"""Collect exact signed MSYS2 source packages without executing their recipes.

The native binaries are never rebuilt or changed. A source package is matched to
the signed binary package's PKGBUILD hash, not just a filename/version. Complete
downloads are reusable; staging is explicit and refuses unresolved review items.
SPDX-License-Identifier: GPL-3.0-or-later
"""
from __future__ import annotations

import argparse
from concurrent.futures import ThreadPoolExecutor, as_completed
import hashlib
import json
import os
from pathlib import Path, PurePosixPath
import re
import subprocess
import threading
import urllib.request

ORIGIN = "https://repo.msys2.org/mingw/sources/"
SAFE_NAME = re.compile(r"[A-Za-z0-9_.+~:-]+\Z")
NETWORK_RECIPE = re.compile(r"\b(?:cargo\s+(?:fetch|vendor|update)|git\s+(?:clone|submodule)|(?:curl|wget)\s|FetchContent|ExternalProject_Add)\b", re.I)


def sha256(path: Path) -> str:
    with path.open("rb") as stream:
        return hashlib.file_digest(stream, "sha256").hexdigest()


def read_fields(text: str) -> dict[str, list[str]]:
    fields: dict[str, list[str]] = {}
    for line in text.splitlines():
        key, separator, value = line.strip().partition(" = ")
        if separator:
            fields.setdefault(key, []).append(value)
    return fields


def unique(fields: dict[str, list[str]], key: str) -> str:
    values = fields.get(key, [])
    if len(values) != 1:
        raise ValueError(f"Expected one {key}")
    return values[0]


def validate_members(base: str, members: list[str]) -> None:
    if len(members) > 200000:
        raise ValueError("Source archive has too many members")
    seen = set()
    for member in members:
        path = PurePosixPath(member)
        if (not member or member.startswith("/") or "\\" in member or ".." in path.parts
                or path.parts[0] != base or any(ord(c) < 32 for c in member)):
            raise ValueError("Unsafe or unexpected source archive member")
        if member in seen:
            raise ValueError("Duplicate source archive member")
        seen.add(member)
    if f"{base}/PKGBUILD" not in seen or f"{base}/.SRCINFO" not in seen:
        raise ValueError("Source archive lacks PKGBUILD or .SRCINFO")


def source_name(value: str) -> str:
    if "::" in value:
        return value.split("::", 1)[0]
    name = value.split("#", 1)[0].split("?", 1)[0].rstrip("/").rsplit("/", 1)[-1]
    if value.startswith(("git+", "hg+", "svn+", "bzr+")) and name.endswith(".git"):
        name = name[:-4]
    return name


def check_recipe(base: str, version: str, recipe: bytes, info: bytes,
                 buildinfo: dict[str, list[str]], members: list[str]) -> list[str]:
    if unique(buildinfo, "pkgbase") != base or unique(buildinfo, "pkgver") != version:
        raise ValueError("Cached binary provenance does not match installed package")
    if hashlib.sha256(recipe).hexdigest() != unique(buildinfo, "pkgbuild_sha256sum"):
        raise ValueError("Source recipe differs from the signed binary's PKGBUILD hash")
    fields = read_fields(info.decode("utf-8"))
    if unique(fields, "pkgbase") != base:
        raise ValueError("Source package base does not match")
    declared = unique(fields, "pkgver") + "-" + unique(fields, "pkgrel")
    epoch = fields.get("epoch", [])
    if epoch and epoch != ["0"]:
        declared = epoch[0] + "~" + declared
    if declared != version.replace(":", "~", 1):
        raise ValueError("Source package version does not match")
    sources = [value for key, values in fields.items()
               if key == "source" or key.startswith("source_") for value in values]
    if not sources:
        raise ValueError("Source package declares no sources")
    for value in sources:
        name = source_name(value)
        target = f"{base}/{name}"
        if target not in members and not any(member.startswith(target + "/") for member in members):
            raise ValueError("A declared source is absent from the source archive: " + name)
    # These recipes can download code not represented by .SRCINFO. Never infer
    # corresponding-source completeness from an otherwise valid outer archive.
    lines = [line.strip() for line in recipe.decode("utf-8").splitlines()
             if not line.lstrip().startswith("#") and NETWORK_RECIPE.search(line)]
    return lines


class Collector:
    def __init__(self, msys: Path, cache: Path, max_bytes: int):
        self.msys, self.cache, self.max_bytes = msys.resolve(), cache.resolve(), max_bytes
        self.cache.mkdir(parents=True, exist_ok=True)
        self.env = dict(os.environ)
        self.env["PATH"] = str(self.msys / "usr/bin") + os.pathsep + self.env.get("PATH", "")
        self.bytes = 0
        self.lock = threading.Lock()

    def run(self, exe: str, args: list[str], limit: int = 16 * 1024 * 1024) -> bytes:
        # MSYS executables do not interpret native backslash drive paths for all
        # options (notably GnuPG's home directory and GNU tar archive names).
        args = ["/" + arg[0].lower() + "/" + arg[3:].replace("\\", "/")
                if re.match(r"^[A-Za-z]:[\\/]", arg) else arg for arg in args]
        result = subprocess.run([str(self.msys / "usr/bin" / exe), *args], env=self.env,
                                stdout=subprocess.PIPE, stderr=subprocess.PIPE, timeout=180)
        if result.returncode != 0:
            raise ValueError(f"{exe} verification failed (exit {result.returncode})")
        if len(result.stdout) > limit:
            raise ValueError(f"{exe} returned excessive metadata")
        return result.stdout

    def download(self, filename: str) -> Path:
        if not SAFE_NAME.fullmatch(filename):
            raise ValueError("Invalid source package filename")
        destination = self.cache / filename
        if destination.is_symlink():
            raise ValueError("Source cache must not contain links")
        if destination.exists():
            with self.lock:
                self.bytes += destination.stat().st_size
                if self.bytes > self.max_bytes:
                    raise ValueError("Source download budget exceeded")
            return destination
        temporary = destination.with_name(destination.name + ".part")
        if temporary.is_symlink():
            raise ValueError("Source cache must not contain links")
        with urllib.request.urlopen(ORIGIN + filename, timeout=60) as incoming:
            if not incoming.url.startswith(ORIGIN):
                raise ValueError("Source download redirected outside the official repository")
            with temporary.open("wb") as outgoing:
                while chunk := incoming.read(1024 * 1024):
                    with self.lock:
                        self.bytes += len(chunk)
                        if self.bytes > self.max_bytes:
                            raise ValueError("Source download budget exceeded")
                    outgoing.write(chunk)
        temporary.replace(destination)
        return destination

    def signature(self, archive: Path, signature: Path) -> str:
        status = self.run("gpg.exe", ["--batch", "--no-auto-key-retrieve", "--no-auto-check-trustdb",
            "--homedir", str(self.msys / "etc/pacman.d/gnupg"), "--status-fd", "1", "--verify",
            str(signature), str(archive)])
        text = status.decode("utf-8")
        if any(f"[GNUPG:] {bad}" in text for bad in ("BADSIG", "ERRSIG", "EXPSIG", "EXPKEYSIG", "REVKEYSIG", "NO_PUBKEY")):
            raise ValueError("Signature is invalid, expired, revoked or unknown")
        if not any(f"[GNUPG:] {trust}" in text for trust in ("TRUST_FULLY", "TRUST_ULTIMATE")):
            raise ValueError("Signature key is not trusted by the existing MSYS2 keyring")
        match = re.search(r"\[GNUPG:\] VALIDSIG ([0-9A-F]{40,64})\b", text)
        if not match:
            raise ValueError("Signature lacks a valid fingerprint")
        return match[1]

    def collect(self, group: list[dict], filename: str) -> dict:
        base, version = group[0]["base"][0], group[0]["version"][0]
        archive = self.download(filename)
        signature = self.download(filename + ".sig")
        fingerprint = self.signature(archive, signature)
        members = self.run("tar.exe", ["-tf", str(archive)]).decode("utf-8").splitlines()
        validate_members(base, members)
        recipe = self.run("tar.exe", ["-xOf", str(archive), base + "/PKGBUILD"], 1024 * 1024)
        source_info = self.run("tar.exe", ["-xOf", str(archive), base + "/.SRCINFO"], 1024 * 1024)
        packages = []
        reviews = []
        for package in group:
            name = package["name"][0]
            binary = self.msys / "var/cache/pacman/pkg" / f"{name}-{version.replace(':', '~')}-any.pkg.tar.zst"
            if not binary.is_file() or binary.is_symlink():
                raise ValueError("Exact binary package missing from cache: " + name)
            binary_fingerprint = self.signature(binary, binary.with_name(binary.name + ".sig"))
            raw_buildinfo = self.run("tar.exe", ["-xOf", str(binary), ".BUILDINFO"], 1024 * 1024)
            buildinfo = read_fields(raw_buildinfo.decode("utf-8"))
            if unique(buildinfo, "pkgname") != name:
                raise ValueError("Binary package name mismatch")
            reviews = check_recipe(base, version, recipe, source_info, buildinfo, members)
            # Keep upstream build environment/version evidence, but omit builder
            # paths and names that are unnecessary for this artifact mapping.
            packages.append({"name": name, "version": version, "binary_sha256": sha256(binary),
                "binary_signer": binary_fingerprint, "pkgbuild_sha256": unique(buildinfo, "pkgbuild_sha256sum"),
                "build_environment": {key: values for key, values in buildinfo.items()
                    if key in ("format", "pkgname", "pkgbase", "pkgver", "pkgarch", "pkgbuild_sha256sum",
                               "buildtool", "buildtoolver", "buildenv", "options", "installed")}})
        return {"base": base, "version": version, "archive": filename, "source_url": ORIGIN + filename,
                "sha256": sha256(archive), "bytes": archive.stat().st_size,
                "signature": filename + ".sig", "signature_sha256": sha256(signature), "source_signer": fingerprint,
                "recipe_sha256": hashlib.sha256(recipe).hexdigest(), "declared_sources_present": True,
                "review_required": reviews, "packages": packages}


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--runtime", type=Path, required=True)
    parser.add_argument("--msys", type=Path, required=True)
    parser.add_argument("--cache", type=Path, required=True)
    parser.add_argument("--max-bytes", type=int, default=2 * 1024 ** 3)
    parser.add_argument("--workers", type=int, choices=range(1, 5), default=4)
    args = parser.parse_args()
    runtime = args.runtime.resolve()
    manifest = json.loads((runtime / "runtime-manifest.json").read_text(encoding="utf-8"))
    groups: dict[tuple[str, str], list[dict]] = {}
    for package in manifest["packages"]:
        base, version = package["base"][0], package["version"][0]
        if not SAFE_NAME.fullmatch(base) or not SAFE_NAME.fullmatch(version):
            raise ValueError("Unexpected package name/version")
        groups.setdefault((base, version), []).append(package)
    with urllib.request.urlopen(ORIGIN, timeout=60) as page:
        index = page.read(16 * 1024 * 1024).decode("utf-8")
    available = set(re.findall(r'href="([^"/]+)"', index))
    selected = []
    for (base, version), packages in sorted(groups.items()):
        names = [f"{base}-{version.replace(':', '~')}.src.tar.{extension}" for extension in ("zst", "gz")]
        candidates = [name for name in names if name in available and name + ".sig" in available]
        if len(candidates) != 1:
            raise ValueError("Exact signed source archive not uniquely available: " + base + " " + version)
        selected.append((packages, candidates[0]))
    collector = Collector(args.msys, args.cache, args.max_bytes)
    results, errors = [], []
    with ThreadPoolExecutor(max_workers=args.workers) as pool:
        futures = {pool.submit(collector.collect, packages, name): name for packages, name in selected}
        for future in as_completed(futures):
            name = futures[future]
            try:
                item = future.result()
                results.append(item)
                print(json.dumps({"verified": name, "bytes": item["bytes"], "review_items": len(item["review_required"])}), flush=True)
            except Exception as exc:
                errors.append({"archive": name, "error": str(exc)})
                print(json.dumps({"failed": name, "error": str(exc)}), flush=True)
    results.sort(key=lambda item: (item["base"], item["version"]))
    report = {"schema": 1, "origin": ORIGIN, "runtime_manifest_sha256": sha256(runtime / "runtime-manifest.json"),
              "verified": results, "errors": errors, "archive_count": len(selected),
              "all_archives_verified": len(results) == len(selected),
              "complete": False,
              "note": "Integrity and recipe audit only. Review additional fetched/static dependencies before staging as complete."}
    (collector.cache / "source-audit.json").write_text(json.dumps(report, indent=2) + "\n", encoding="utf-8")
    print(json.dumps({"verified": len(results), "failed": len(errors), "review_required": sum(bool(x["review_required"]) for x in results),
                      "bytes": sum(x["bytes"] for x in results)}), flush=True)
    if errors:
        raise SystemExit(1)


if __name__ == "__main__":
    main()
