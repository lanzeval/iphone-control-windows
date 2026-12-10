#!/usr/bin/env python3
"""Stage and independently reverify the AirPlay corresponding-source bundle.

Source archives are never executed. Offline verification requires the existing
trusted MSYS2 keyring and exact cached signed binary packages used for the build.
SPDX-License-Identifier: GPL-3.0-or-later
"""
from __future__ import annotations
import argparse
from concurrent.futures import ThreadPoolExecutor
from datetime import datetime, timezone
import hashlib
import gzip
import io
import json
from pathlib import Path
import shutil
import stat

from gather_sources import Collector, check_recipe, read_fields, sha256, unique, validate_members
from gather_rust_sources import RECIPES, LOCK_MEMBERS, SUPPLEMENTAL_CHECKSUMS, read_lock, add_crate


def no_links(path: Path):
    for part in [path, *path.parents]:
        if part.is_symlink() or (part.exists() and getattr(part.lstat(), "st_file_attributes", 0)
                                 & getattr(stat, "FILE_ATTRIBUTE_REPARSE_POINT", 0)):
            raise ValueError("Source staging paths must not contain links")


def contained(root: Path, relative: str) -> Path:
    parts = relative.split("/")
    if (not relative.startswith("sources/") or "\\" in relative or ":" in relative
            or any(part in ("", ".", "..") or part.endswith((" ", ".")) for part in parts)
            or any(ord(char) < 32 for char in relative)):
        raise ValueError("Source artifact path is outside its bundle")
    path = root / relative
    no_links(path)
    return path


def artifact(path: Path, root: Path) -> dict:
    return {"path": path.relative_to(root).as_posix(), "sha256": sha256(path), "size": path.stat().st_size}


def check_binary_payloads(mtree: bytes, expected: dict) -> set:
    """Match shipped bytes to file hashes inside the signed binary package."""
    with gzip.GzipFile(fileobj=io.BytesIO(mtree)) as stream:
        raw = stream.read(32 * 1024**2 + 1)
    if len(raw) > 32 * 1024**2:
        raise ValueError("Binary package file metadata is too large")
    found = set()
    for line in raw.decode("utf-8").splitlines():
        tokens = line.split()
        # stage_runtime normalizes Windows filenames to lowercase in its manifest.
        if not tokens or tokens[0].removeprefix("./").lower() not in expected:
            continue
        path = tokens[0].removeprefix("./").lower()
        fields = dict(token.split("=", 1) for token in tokens[1:] if "=" in token)
        record = expected[path]
        if (path in found or fields.get("sha256digest") != record["sha256"]
                or fields.get("size") != str(record["size"])):
            raise ValueError("Shipped binary differs from its signed package payload")
        found.add(path)
    return found


def verify_staged(runtime: Path, msys: Path) -> dict:
    no_links(runtime)
    provenance = json.loads((runtime / "sources/source-acquisition.json").read_text())
    if provenance["schema"] != 1 or sha256(runtime / "runtime-manifest.json") != provenance["runtime_manifest_sha256"]:
        raise ValueError("Acquisition report belongs to a different native runtime")
    manifest = json.loads((runtime / "runtime-manifest.json").read_text())
    expected = {(p["name"][0], p["version"][0]) for p in manifest["packages"]}
    expected_payloads = {("ucrt64/" if "/" in row["path"] else "ucrt64/bin/") + row["path"]: row
                         for row in manifest["files"] if row["path"] != "uxplay.exe"}
    for row in manifest["files"]:
        if sha256(runtime / row["path"]) != row["sha256"]:
            raise ValueError("Runtime binary differs from its manifest")
    collector = Collector(msys, runtime / "sources", 2 * 1024**3)
    covered, covered_payloads = set(), set()

    def verify_source(row):
        archive, signature = contained(runtime, row["path"]), contained(runtime, row["signature_path"])
        expected_name = row["base"] + "-" + row["version"].replace(":", "~") + ".src.tar."
        if (row["path"] not in ["sources/msys2/" + expected_name + suffix for suffix in ("zst", "gz")]
                or row["signature_path"] != row["path"] + ".sig" or not row["packages"]):
            raise ValueError("Source archive is not bound to an exact package identity")
        if sha256(archive) != row["sha256"] or archive.stat().st_size != row["size"] or sha256(signature) != row["signature_sha256"]:
            raise ValueError("Source archive/signature changed after acquisition")
        if row["url"] != "https://repo.msys2.org/mingw/sources/" + archive.name:
            raise ValueError("Unexpected source origin")
        if collector.signature(archive, signature) != row["source_signer"]:
            raise ValueError("Source signer changed")
        members = collector.run("tar.exe", ["-tf", str(archive)]).decode().splitlines()
        validate_members(row["base"], members)
        recipe = collector.run("tar.exe", ["-xOf", str(archive), row["base"] + "/PKGBUILD"])
        info = collector.run("tar.exe", ["-xOf", str(archive), row["base"] + "/.SRCINFO"])
        if hashlib.sha256(recipe).hexdigest() != row["recipe_sha256"]:
            raise ValueError("Source recipe hash changed")
        package_ids, payloads = [], []
        for package in row["packages"]:
            identity = (package["name"], package["version"])
            if identity not in expected:
                raise ValueError("Acquisition includes an unexpected binary package")
            binary = msys / "var/cache/pacman/pkg" / f"{identity[0]}-{identity[1].replace(':', '~')}-any.pkg.tar.zst"
            if sha256(binary) != package["binary_sha256"] or collector.signature(binary, binary.with_name(binary.name + ".sig")) != package["binary_signer"]:
                raise ValueError("Signed binary provenance changed")
            build = read_fields(collector.run("tar.exe", ["-xOf", str(binary), ".BUILDINFO"]).decode())
            if unique(build, "pkgname") != identity[0] or unique(build, "pkgbuild_sha256sum") != package["pkgbuild_sha256"]:
                raise ValueError("Binary package metadata mismatch")
            environment = {key: values for key, values in build.items()
                           if key in ("format", "pkgname", "pkgbase", "pkgver", "pkgarch", "pkgbuild_sha256sum",
                                      "buildtool", "buildtoolver", "buildenv", "options", "installed")}
            if package["build_environment"] != environment:
                raise ValueError("Build environment differs from signed binary metadata")
            reviews = check_recipe(row["base"], row["version"], recipe, info, build, members)
            if reviews and RECIPES.get(row["base"]) != row["recipe_sha256"]:
                raise ValueError("Unknown extra-source recipe requires review")
            package_ids.append(identity)
            payloads.extend(check_binary_payloads(collector.run("tar.exe", ["-xOf", str(binary), ".MTREE"]), expected_payloads))
        return package_ids, payloads

    with ThreadPoolExecutor(max_workers=4) as pool:
        for ids, payloads in pool.map(verify_source, provenance["archives"]):
            for identity in ids:
                if identity in covered:
                    raise ValueError("Duplicate source package mapping")
                covered.add(identity)
            for path in payloads:
                if path in covered_payloads:
                    raise ValueError("Binary file is mapped to duplicate package payloads")
                covered_payloads.add(path)
    if covered != expected:
        raise ValueError("Source acquisition does not cover every shipped package")
    if covered_payloads != set(expected_payloads):
        raise ValueError("Signed binary packages do not cover shipped native dependency files: "
                         + ", ".join(sorted(set(expected_payloads) - covered_payloads)))
    crates = {}
    expected_locks = {"sources/cargo-locks/" + base + "/" + member
                      for base, members in LOCK_MEMBERS.items() for member in members}
    if {row["path"] for row in provenance["locks"]} != expected_locks or len(provenance["locks"]) != len(expected_locks):
        raise ValueError("Cargo lock coverage is incomplete or duplicated")
    for lock in provenance["locks"]:
        path = contained(runtime, lock["path"])
        raw = path.read_bytes()
        if hashlib.sha256(raw).hexdigest() != lock["sha256"] or len(raw) != lock["size"]:
            raise ValueError("Cargo lock changed")
        # Re-extract each original lock from its authenticated outer source archive.
        outer = next(row for row in provenance["archives"] if Path(row["path"]).name == lock["source_archive"])
        nested = collector.run("tar.exe", ["-xOf", str(contained(runtime, outer["path"])), lock["nested_archive"]], 64 * 1024**2)
        import tarfile
        with tarfile.open(fileobj=io.BytesIO(nested), mode="r:*") as tar:
            original = tar.extractfile(lock["member"]).read()
        if original != raw:
            raise ValueError("Cargo lock is not from the signed source archive")
        read_lock(crates, raw, lock["path"])
    registry = json.loads((runtime / "sources/cargo-registry-supplement.json").read_text())
    if registry["schema"] != 1 or registry["recipe_sha256"] != RECIPES["mingw-w64-librsvg"]:
        raise ValueError("Supplement is not tied to the reviewed librsvg recipe")
    if (len(registry["records"]) != len(SUPPLEMENTAL_CHECKSUMS)
            or {(x["record"]["name"], x["record"]["vers"]) for x in registry["records"]} != set(SUPPLEMENTAL_CHECKSUMS)):
        raise ValueError("Supplemental crate coverage changed")
    for item in registry["records"]:
        row = item["record"]
        if row["cksum"] != SUPPLEMENTAL_CHECKSUMS[(row["name"], row["vers"])]:
            raise ValueError("Supplemental crate checksum is not the reviewed official value")
        if item["url"] != "https://index.crates.io/" + row["name"][:2] + "/" + row["name"][2:4] + "/" + row["name"]:
            raise ValueError("Supplemental crate has an unexpected registry origin")
        add_crate(crates, row["name"], row["vers"], row["cksum"], "sources/cargo-registry-supplement.json")
    supplied = set()
    for item in provenance["cargo"]:
        identity = item["name"], item["version"]
        if identity in supplied or identity not in crates or crates[identity]["sha256"] != item["sha256"]:
            raise ValueError("Cargo artifact is not pinned by a bundled lock or reviewed registry record")
        if (item["path"] != f"sources/cargo/{identity[0]}-{identity[1]}.crate"
                or sorted(item["lockfiles"]) != sorted(crates[identity]["lockfiles"])):
            raise ValueError("Cargo path or lock references differ from verified source records")
        path = contained(runtime, item["path"])
        expected_url = f"https://static.crates.io/crates/{identity[0]}/{identity[0]}-{identity[1]}.crate"
        if item["url"] != expected_url or sha256(path) != item["sha256"] or path.stat().st_size != item["size"]:
            raise ValueError("Cargo archive integrity/origin mismatch")
        supplied.add(identity)
    if supplied != set(crates):
        raise ValueError("Pinned Rust dependency sources are missing")
    return {"verified": True, "sourceArchives": len(provenance["archives"]), "packages": len(covered),
            "dependencyFiles": len(covered_payloads), "crates": len(supplied),
            "acquisitionSha256": sha256(runtime / "sources/source-acquisition.json")}


def stage(runtime: Path, cache: Path, msys: Path):
    no_links(runtime); no_links(cache)
    audit = json.loads((cache / "source-audit.json").read_text())
    rust = json.loads((cache / "cargo-audit.json").read_text())
    if not audit["all_archives_verified"] or audit["errors"] or not rust["complete"] or rust["errors"]:
        raise ValueError("Acquisition is incomplete")
    if audit["runtime_manifest_sha256"] != sha256(runtime / "runtime-manifest.json"):
        raise ValueError("Acquisition belongs to a different native runtime")
    for row in audit["verified"]:
        if row["review_required"] and RECIPES.get(row["base"]) != row["recipe_sha256"]:
            raise ValueError("Unreviewed source downloads in a package recipe")
    backup = cache / ("runtime-source-backup-" + datetime.now(timezone.utc).strftime("%Y%m%dT%H%M%SZ"))
    backup.mkdir()
    shutil.copy2(runtime / "source-availability.json", backup / "source-availability.json")
    if (runtime / "package-manifest.json").exists():
        raise ValueError("Stage sources in an original runtime, not an already locked copied package")
    archives, added = [], []
    def copy(source: Path, relative: str):
        no_links(source)
        target = contained(runtime, relative)
        target.parent.mkdir(parents=True, exist_ok=True)
        if not target.exists() or sha256(source) != sha256(target):
            shutil.copy2(source, target)
        added.append(target)
    for row in audit["verified"]:
        path = "sources/msys2/" + row["archive"]
        signature = "sources/msys2/" + row["signature"]
        if sha256(cache / row["archive"]) != row["sha256"]:
            raise ValueError("Cache archive changed")
        copy(cache / row["archive"], path); copy(cache / row["signature"], signature)
        archives.append({"base": row["base"], "version": row["version"], "path": path, "size": row["bytes"],
            "sha256": row["sha256"], "url": row["source_url"], "signature_path": signature,
            "signature_sha256": row["signature_sha256"], "source_signer": row["source_signer"],
            "recipe_sha256": row["recipe_sha256"], "packages": row["packages"]})
    for item in rust["crates"]:
        copy(cache / "cargo" / Path(item["path"]).name, item["path"])
    for item in rust["locks"]:
        copy(cache / item["path"].removeprefix("sources/"), item["path"])
    copy(cache / "cargo-registry-supplement.json", "sources/cargo-registry-supplement.json")
    copy(Path(__file__).with_name("restore_cargo_vendor.py"), "sources/restore_cargo_vendor.py")
    report = {"schema": 1, "runtime_manifest_sha256": audit["runtime_manifest_sha256"],
              "archives": archives, "cargo": rust["crates"], "locks": rust["locks"]}
    report_path = runtime / "sources/source-acquisition.json"
    report_path.write_text(json.dumps(report, indent=2) + "\n", encoding="utf-8")
    added.append(report_path)
    readme = runtime / "sources/README.md"
    readme.write_text("""# Corresponding source and build recipes

MSYS2 source archives contain the exact PKGBUILD, .SRCINFO, patches and declared upstream source used by the signed cached binary packages. The acquisition report binds each archive to its verified signer, immutable hash, package version and original binary PKGBUILD hash. Build environment versions are recorded in each package entry. UxPlay and the original IPC bridge are supplied separately in this directory.

Extract the source package in a compatible MSYS2 environment and follow its PKGBUILD with makepkg-mingw. Install the build tools recorded in the package metadata. The source package recipe is code: review it before executing it. An offline rebuild of every dependency was not performed by this source collection step.

For libdovi, librsvg and rav1e, the cargo directory additionally supplies the checksum-pinned Rust dependency source archives, including their license files. Original Cargo.lock files are under cargo-locks. Run `python restore_cargo_vendor.py --output NEW_VENDOR_DIRECTORY` with Python 3.12 or later to restore a Cargo directory source, then configure Cargo source replacement to that directory and use offline builds. Preserve the original PKGBUILD actions. In particular, librsvg first downgrades windows-sys to 0.60.2; its added windows-targets 0.53.5 and target support crates 0.53.1 are also included. These versions predate the package build. After that explicit offline lock update, use locked/frozen Cargo commands. The registry supplement records their original checksum/dependency metadata.

Cargo source replacement configuration, in a build-local .cargo/config.toml (replace the path):

```toml
[source.crates-io]
replace-with = "supplied-sources"
[source.supplied-sources]
directory = "ABSOLUTE_PATH_TO_VENDOR_DIRECTORY"
[net]
offline = true
```

Do not remove upstream copyright/license notices. This bundle records source acquisition and integrity evidence; it is not a warranty of reproducible binary output or a legal clearance certificate.
""", encoding="utf-8")
    added.append(readme)
    result = verify_staged(runtime, msys)
    availability = json.loads((runtime / "source-availability.json").read_text())
    previous = {item["path"]: item for item in availability["artifacts"]}
    previous.update({p.relative_to(runtime).as_posix(): artifact(p, runtime) for p in added})
    availability["artifacts"] = [previous[key] for key in sorted(previous)]
    mapping = {package["name"]: row for row in archives for package in row["packages"]}
    for component in availability["components"]:
        if component["name"] == "UxPlay":
            continue
        row = mapping[component["name"]]
        if component["version"] != row["version"]:
            raise ValueError("Source component version mismatch")
        component.update({"complete": True, "sources": [row["path"]], "recipes": [row["path"], "sources/README.md"]})
        if row["base"] in RECIPES:
            component["sources"] += [item["path"] for item in rust["crates"]] + [item["path"] for item in rust["locks"]]
            component["recipes"] += ["sources/restore_cargo_vendor.py", "sources/cargo-registry-supplement.json"]
    availability["complete"] = True
    temporary = runtime / "source-availability.json.new"
    temporary.write_text(json.dumps(availability, indent=2) + "\n", encoding="utf-8")
    temporary.replace(runtime / "source-availability.json")
    return result


def main():
    p = argparse.ArgumentParser(description=__doc__)
    p.add_argument("--runtime", type=Path)
    p.add_argument("--verify-staged", type=Path)
    p.add_argument("--msys", type=Path, required=True)
    p.add_argument("--cache", type=Path)
    args = p.parse_args()
    if args.verify_staged:
        result = verify_staged(args.verify_staged.resolve(), args.msys.resolve())
    elif args.runtime and args.cache:
        result = stage(args.runtime.resolve(), args.cache.resolve(), args.msys.resolve())
    else:
        p.error("Specify --verify-staged or --runtime and --cache")
    print(json.dumps(result))


if __name__ == "__main__":
    main()
