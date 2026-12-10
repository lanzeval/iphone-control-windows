#!/usr/bin/env python3
"""Stage only the UCRT64 libraries imported by the separate AirPlay receiver.

No network access, system installation, registration, or listener startup.
SPDX-License-Identifier: GPL-3.0-or-later
"""
from __future__ import annotations
import argparse
import hashlib
import json
import os
from pathlib import Path
import re
import shutil
import subprocess
import zipfile

PLUGINS = (
    "coreelements", "app", "playback", "typefindfunctions", "videoconvertscale",
    "videorate", "jpeg", "videoparsersbad", "libav", "videofilter", "autodetect",
)

def fields(path: Path) -> dict[str, list[str]]:
    result: dict[str, list[str]] = {}
    key = ""
    for line in path.read_text(encoding="utf-8").splitlines():
        if line.startswith("%") and line.endswith("%"):
            key = line.strip("%"); result[key] = []
        elif line and key:
            result[key].append(line)
    return result

def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--msys", required=True, type=Path)
    parser.add_argument("--executable", required=True, type=Path)
    parser.add_argument("--output", required=True, type=Path)
    args = parser.parse_args()
    msys, output = args.msys.resolve(), args.output.resolve()
    output.mkdir(parents=True, exist_ok=True)
    bindir = msys / "ucrt64/bin"
    objdump = bindir / "objdump.exe"
    system32 = Path(os.environ.get("SystemRoot", "C:/Windows")) / "System32"
    libraries = {p.name.lower(): p for p in bindir.glob("*.dll")}
    queue: list[tuple[Path, Path]] = [(args.executable.resolve(), Path("uxplay.exe"))]
    for plugin in PLUGINS:
        relative = Path("lib/gstreamer-1.0") / f"libgst{plugin}.dll"
        queue.append((msys / "ucrt64" / relative, relative))
    scanner = Path("libexec/gstreamer-1.0/gst-plugin-scanner.exe")
    queue.append((msys / "ucrt64" / scanner, scanner))
    copied: dict[str, Path] = {}
    while queue:
        source, relative = queue.pop(0)
        if str(relative).lower() in copied:
            continue
        if not source.is_file():
            raise RuntimeError(f"Missing required runtime component: {source.name}")
        destination = output / relative
        destination.parent.mkdir(parents=True, exist_ok=True)
        shutil.copy2(source, destination)
        copied[str(relative).lower()] = source
        details = subprocess.run([str(objdump), "-p", str(source)], check=True,
                                 stdout=subprocess.PIPE, stderr=subprocess.PIPE, text=True).stdout
        for name in re.findall(r"DLL Name:\s*(\S+)", details):
            if name.lower() in libraries:
                queue.append((libraries[name.lower()], Path(name)))
            elif name.lower().startswith(("api-ms-", "ext-ms-")) or (system32 / name).is_file():
                continue
            else:
                raise RuntimeError(f"Unresolved imported library: {name}")
    owned = {str(p.relative_to(msys)).replace("\\", "/")
             for p in copied.values() if p.is_relative_to(msys)}
    packages = []
    license_paths: set[Path] = set()
    for directory in sorted((msys / "var/lib/pacman/local").iterdir()):
        if not (directory / "files").is_file():
            continue
        file_list = fields(directory / "files").get("FILES", [])
        if not owned.intersection(file_list):
            continue
        description = fields(directory / "desc")
        package = {key.lower(): description.get(key, []) for key in ("NAME", "VERSION", "BASE", "URL", "LICENSE")}
        packages.append(package)
        for item in file_list:
            source = msys / item
            if "/share/licenses/" in item and source.is_file():
                relative = Path(item.split("/share/licenses/", 1)[1])
                target = output / "licenses" / relative
                target.parent.mkdir(parents=True, exist_ok=True)
                shutil.copy2(source, target)
                license_paths.add(target)
    native = Path(__file__).resolve().parent
    uxplay_license = output / "licenses/UxPlay/LICENSE"
    uxplay_license.parent.mkdir(parents=True, exist_ok=True)
    shutil.copy2(native / "LICENSE", uxplay_license)
    license_paths.add(uxplay_license)
    license_files = [{"path": str(p.relative_to(output)).replace("\\", "/"),
                      "sha256": hashlib.sha256(p.read_bytes()).hexdigest(), "size": p.stat().st_size}
                     for p in sorted(license_paths)]
    inventory = []
    for relative in sorted(copied):
        target = output / relative
        inventory.append({"path": relative.replace("\\", "/"),
                          "sha256": hashlib.sha256(target.read_bytes()).hexdigest(),
                          "size": target.stat().st_size})
    (output / "runtime-manifest.json").write_text(json.dumps({
        "schema": 1, "files": inventory, "packages": packages, "license_files": license_files,
        "source_build_recipes": "https://github.com/msys2/MINGW-packages",
        "distribution_note": "Before publishing binaries, provide the corresponding sources and build recipes required by each dependency license. This manifest is not a substitute for corresponding source."
    }, indent=2) + "\n", encoding="utf-8")
    upstream = json.loads((native / "upstream.json").read_text(encoding="utf-8"))
    source_archive = native / upstream["source_archive"]["path"]
    if hashlib.sha256(source_archive.read_bytes()).hexdigest() != upstream["source_archive"]["sha256"]:
        raise RuntimeError("Upstream source archive failed SHA-256 verification")
    source_dir = output / "sources"
    source_dir.mkdir(exist_ok=True)
    upstream_copy = source_dir / source_archive.name
    shutil.copy2(source_archive, upstream_copy)
    bridge_bundle = source_dir / "iphone-control-airplay-bridge.zip"
    with zipfile.ZipFile(bridge_bundle, "w", compression=zipfile.ZIP_DEFLATED) as bundle:
        for filename in ("phone_pipe.c", "phone_pipe.h", "phone_diagnostics.h", "uxplay-bridge.patch", "upstream.json",
                         "Build.ps1", "stage_runtime.py", "LICENSE", "README.md",
                         "tests/CMakeLists.txt", "tests/phone_pipe_test.c", "tests/test_pipe.py",
                         "tests/renderer_boundary.cpp", "tests/test_renderer_boundary.py", "tests/test_diagnostics.py",
                         "tests/auth_regression.c", "tests/test_auth_regression.py"):
            info = zipfile.ZipInfo(filename, date_time=(2026, 1, 1, 0, 0, 0))
            info.compress_type = zipfile.ZIP_DEFLATED
            bundle.writestr(info, (native / filename).read_bytes())
    artifacts = [{"path": str(p.relative_to(output)).replace("\\", "/"),
                  "sha256": hashlib.sha256(p.read_bytes()).hexdigest(), "size": p.stat().st_size}
                 for p in (upstream_copy, bridge_bundle)]
    components = [{"name": "UxPlay", "version": upstream["commit"], "complete": True,
                   "sources": [artifacts[0]["path"], artifacts[1]["path"]],
                   "recipes": [artifacts[1]["path"]]}]
    components.extend({"name": p["name"][0], "version": p["version"][0],
                       "complete": False, "sources": [], "recipes": []}
                      for p in packages)
    (output / "source-availability.json").write_text(json.dumps({
        "schema": 1, "complete": False, "uxplayCommit": upstream["commit"],
        "artifacts": artifacts, "components": components,
    }, indent=2) + "\n", encoding="utf-8")
    print(json.dumps({"files": len(inventory), "packages": len(packages),
                      "bytes": sum(item["size"] for item in inventory)}))

if __name__ == "__main__":
    main()
