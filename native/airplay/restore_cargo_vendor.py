#!/usr/bin/env python3
"""Restore verified crate sources into a new Cargo vendor directory, offline.

Run from the corresponding-source bundle with Python3.12 or later. This does
not execute Cargo, package recipes or downloaded build scripts.
SPDX-License-Identifier: GPL-3.0-or-later
"""
import argparse
import hashlib
import json
from pathlib import Path
import re
import stat
import tarfile


def no_links(path: Path):
    for part in [path, *path.parents]:
        if part.is_symlink() or (part.exists() and getattr(part.lstat(), "st_file_attributes", 0)
                                 & getattr(stat, "FILE_ATTRIBUTE_REPARSE_POINT", 0)):
            raise ValueError("Vendor paths must not contain links")


def restore(sources: Path, output: Path):
    no_links(sources); no_links(output)
    if output.exists():
        raise ValueError("Use a new, empty vendor destination")
    report_path = sources / "source-acquisition.json"
    no_links(report_path)
    report = json.loads(report_path.read_text())
    if report["schema"] != 1:
        raise ValueError("Unrecognized acquisition report")
    output.mkdir(parents=True)
    seen = set()
    for crate in report["cargo"]:
        if (not re.fullmatch(r"[A-Za-z0-9_-]+", crate["name"])
                or not re.fullmatch(r"[0-9][A-Za-z0-9_.+-]*", crate["version"])
                or not re.fullmatch(r"[0-9a-f]{64}", crate["sha256"])):
            raise ValueError("Invalid crate identity/checksum")
        rootname = crate["name"] + "-" + crate["version"]
        if crate["path"] != "sources/cargo/" + rootname + ".crate" or rootname in seen:
            raise ValueError("Unexpected or duplicate crate path")
        seen.add(rootname)
        path = sources / "cargo" / (rootname + ".crate")
        no_links(path)
        with path.open("rb") as stream:
            if hashlib.file_digest(stream, "sha256").hexdigest() != crate["sha256"]:
                raise ValueError("Crate checksum mismatch")
        with tarfile.open(path, "r:gz") as archive:
            members = set()
            for member in archive.getmembers():
                if (not (member.isfile() or member.isdir()) or ".." in Path(member.name).parts
                        or not member.name.startswith(rootname + "/") or "\\" in member.name
                        or ":" in member.name or any(ord(char) < 32 for char in member.name)
                        or member.name in members):
                    raise ValueError("Unsafe crate archive member")
                members.add(member.name)
            archive.extractall(output, filter="data")
        root = output / rootname
        files = {}
        for file in sorted(root.rglob("*")):
            if file.is_file() and file.name != ".cargo-checksum.json":
                with file.open("rb") as stream:
                    files[file.relative_to(root).as_posix()] = hashlib.file_digest(stream, "sha256").hexdigest()
        (root / ".cargo-checksum.json").write_text(json.dumps({"files": files, "package": crate["sha256"]}, sort_keys=True))


def main():
    p = argparse.ArgumentParser(description=__doc__)
    p.add_argument("--sources", type=Path, default=Path(__file__).resolve().parent)
    p.add_argument("--output", type=Path, required=True)
    args = p.parse_args()
    restore(args.sources, args.output)
    print("Vendor source directory created. Configure Cargo source replacement to this directory; use offline/frozen builds.")


if __name__ == "__main__":
    main()
