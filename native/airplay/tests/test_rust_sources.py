"""Offline source identity and safe Cargo vendor restoration regressions."""
import hashlib
import gzip
import io
import json
from pathlib import Path
import sys
import tarfile
import tempfile
import unittest

sys.path.insert(0, str(Path(__file__).parents[1]))
import gather_rust_sources as rust
import restore_cargo_vendor as vendor
import stage_sources as stage


class RustSourceTests(unittest.TestCase):
    def test_shipped_bytes_are_bound_to_signed_binary_payload(self):
        path = "ucrt64/bin/code.dll"
        expected = {path: {"sha256": "a" * 64, "size": 123}}
        raw = ("./" + path + " time=123 size=123 sha256digest=" + "a" * 64 + "\n").encode()
        self.assertEqual({path}, stage.check_binary_payloads(gzip.compress(raw), expected))
        self.assertEqual({path}, stage.check_binary_payloads(gzip.compress(raw.replace(b"code.dll", b"Code.dll")), expected))
        for altered in [raw.replace(b"size=123", b"size=124"), raw.replace(b"a" * 64, b"b" * 64), raw + raw]:
            with self.assertRaisesRegex(ValueError, "signed package payload"):
                stage.check_binary_payloads(gzip.compress(altered), expected)

    def test_lock_rejects_uncollected_git_dependencies(self):
        raw = b'[[package]]\nname="code"\nversion="1.0.0"\nsource="git+https://example.invalid/code"\n'
        with self.assertRaisesRegex(ValueError, "Non-registry"):
            rust.read_lock({}, raw, "Cargo.lock")

    def test_immutable_crate_checksum_collision_fails(self):
        crates = {}
        rust.add_crate(crates, "code", "1.0.0", "a" * 64, "one/Cargo.lock")
        rust.add_crate(crates, "code", "1.0.0", "a" * 64, "two/Cargo.lock")
        self.assertEqual(2, len(crates["code", "1.0.0"]["lockfiles"]))
        with self.assertRaisesRegex(ValueError, "Conflicting"):
            rust.add_crate(crates, "code", "1.0.0", "b" * 64, "three/Cargo.lock")

    def test_tampered_cached_crate_is_not_reused(self):
        with tempfile.TemporaryDirectory() as directory:
            path = Path(directory)
            (path / "code-1.0.0.crate").write_bytes(b"tampered")
            with self.assertRaisesRegex(ValueError, "Cached crate differs"):
                rust.fetch_crate({"name": "code", "version": "1.0.0", "sha256": "a" * 64}, path)

    def test_source_paths_reject_windows_escape_aliases(self):
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            for path in ["sources/../escape", "sources/file:stream", "sources//file", "sources/./file",
                         "sources/dir./file", "sources/file ", "sources/file\n", "sources\\file", "other/file"]:
                with self.subTest(path=path), self.assertRaises(ValueError):
                    stage.contained(root, path)
            self.assertEqual(root / "sources/cargo/code-1.0.0.crate", stage.contained(root, "sources/cargo/code-1.0.0.crate"))

    def fixture(self, root, name="code-1.0.0/Cargo.toml", *, symlink=False):
        sources = root / "sources"
        (sources / "cargo").mkdir(parents=True)
        archive = sources / "cargo/code-1.0.0.crate"
        with tarfile.open(archive, "w:gz") as output:
            member = tarfile.TarInfo(name)
            body = b'[package]\nname="code"\nversion="1.0.0"\n'
            if symlink:
                member.type = tarfile.SYMTYPE
                member.linkname = "../../escape"
                output.addfile(member)
            else:
                member.size = len(body)
                output.addfile(member, io.BytesIO(body))
        checksum = hashlib.sha256(archive.read_bytes()).hexdigest()
        (sources / "source-acquisition.json").write_text(json.dumps({"schema": 1, "cargo": [{
            "name": "code", "version": "1.0.0", "sha256": checksum,
            "path": "sources/cargo/code-1.0.0.crate"}]}))
        return sources, archive, checksum

    def test_vendor_output_has_content_and_cargo_checksums(self):
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            sources, archive, checksum = self.fixture(root)
            output = root / "vendor"
            vendor.restore(sources, output)
            manifest = output / "code-1.0.0/Cargo.toml"
            result = json.loads((output / "code-1.0.0/.cargo-checksum.json").read_text())
            self.assertEqual(checksum, result["package"])
            self.assertEqual({"Cargo.toml": hashlib.sha256(manifest.read_bytes()).hexdigest()}, result["files"])
            with self.assertRaisesRegex(ValueError, "new, empty"):
                vendor.restore(sources, output)

    def test_vendor_rejects_tampered_payload_before_extracting(self):
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            sources, archive, _ = self.fixture(root)
            archive.write_bytes(b"not original")
            with self.assertRaisesRegex(ValueError, "checksum"):
                vendor.restore(sources, root / "vendor")
            self.assertFalse((root / "vendor/code-1.0.0").exists())

    def test_vendor_rejects_traversal_alternate_stream_and_links(self):
        for name, symlink in [("code-1.0.0/../../escape", False), ("code-1.0.0/file:stream", False),
                              ("code-1.0.0/link", True), ("another-1.0.0/file", False)]:
            with self.subTest(name=name), tempfile.TemporaryDirectory() as directory:
                root = Path(directory)
                sources, _, _ = self.fixture(root, name, symlink=symlink)
                with self.assertRaisesRegex(ValueError, "Unsafe"):
                    vendor.restore(sources, root / "vendor")
                self.assertFalse((root / "escape").exists())


if __name__ == "__main__":
    unittest.main()
