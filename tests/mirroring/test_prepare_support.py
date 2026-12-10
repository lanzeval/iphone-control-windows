"""Offline developer-support validation tests; no phone or network access."""
import builtins
import copy
import hashlib
import importlib.util
from pathlib import Path
import plistlib
import subprocess
import sys
import tempfile
import unittest
from unittest.mock import patch

SOURCE = Path(__file__).resolve().parents[2] / "scripts" / "mirroring" / "prepare_support.py"
SPEC = importlib.util.spec_from_file_location("prepare_support", SOURCE)
support = importlib.util.module_from_spec(SPEC)
SPEC.loader.exec_module(support)


def valid_manifest():
    return {
        "ProductBuildVersion": support.BUILD,
        "BuildIdentities": [{
            "Info": {"Variant": "iOS Customer Developer Disk Image Cryptex"},
            "Manifest": {
                key: {"Digest": hashlib.sha384(filename.encode()).digest(), "Info": {"Path": filename}}
                for key, filename in support.FILES.items()
            },
        }],
    }


class PrepareSupportTests(unittest.TestCase):
    def validate_with_matching_pin(self, manifest):
        data = plistlib.dumps(manifest)
        with patch.object(support, "MANIFEST_SHA256", hashlib.sha256(data).hexdigest()):
            return support.validate_manifest(data)

    def test_valid_pinned_manifest_returns_exact_identity(self):
        manifest = valid_manifest()
        self.assertEqual(self.validate_with_matching_pin(manifest), manifest["BuildIdentities"][0])

    def test_wrong_sha256_rejected_before_parsing(self):
        with self.assertRaisesRegex(support.SetupError, "^manifest_integrity_failed$"):
            support.validate_manifest(b"not even a property list")

    def test_wrong_build_rejected_despite_matching_digest(self):
        manifest = valid_manifest()
        manifest["ProductBuildVersion"] = "unexpected-build"
        with self.assertRaisesRegex(support.SetupError, "^unexpected_image_build$"):
            self.validate_with_matching_pin(manifest)

    def test_missing_duplicate_or_wrong_identity_rejected(self):
        base = valid_manifest()
        identity = base["BuildIdentities"][0]
        wrong = copy.deepcopy(identity)
        wrong["Info"]["Variant"] = "Unrelated Image"
        for identities in ([], [identity, identity], [wrong]):
            with self.subTest(count=len(identities)):
                manifest = {**base, "BuildIdentities": identities}
                with self.assertRaisesRegex(support.SetupError, "^unexpected_image_identity$"):
                    self.validate_with_matching_pin(manifest)

    def test_each_missing_component_rejected(self):
        for key in support.FILES:
            with self.subTest(component=key):
                manifest = valid_manifest()
                del manifest["BuildIdentities"][0]["Manifest"][key]
                with self.assertRaisesRegex(support.SetupError, "^unexpected_image_component$"):
                    self.validate_with_matching_pin(manifest)

    def test_unexpected_component_paths_rejected(self):
        for path in ("../Image.dmg", "/Image.dmg", "C:/Image.dmg", "other.dmg", ""):
            with self.subTest(path=path):
                manifest = valid_manifest()
                manifest["BuildIdentities"][0]["Manifest"]["Cryptex1,GenericDmg"]["Info"]["Path"] = path
                with self.assertRaisesRegex(support.SetupError, "^unexpected_image_component$"):
                    self.validate_with_matching_pin(manifest)

    def test_missing_wrong_type_and_wrong_length_digests_rejected(self):
        for value in (None, b"", b"x" * 47, b"x" * 49, "x" * 48):
            with self.subTest(type=type(value).__name__, length=len(value) if value is not None else 0):
                manifest = valid_manifest()
                component = manifest["BuildIdentities"][0]["Manifest"]["Cryptex1,GenericDmg"]
                if value is None:
                    del component["Digest"]
                else:
                    component["Digest"] = value
                with self.assertRaisesRegex(support.SetupError, "^unexpected_image_component$"):
                    self.validate_with_matching_pin(manifest)

    def test_sha384_verifies_payload_and_rejects_tampering(self):
        data = b"public synthetic developer-image payload"
        digest = hashlib.sha384(data).digest()
        self.assertIsNone(support.verify_component(data, digest))
        with self.assertRaisesRegex(support.SetupError, "^image_integrity_failed$"):
            support.verify_component(data + b"tampered", digest)

    def test_unknown_url_refused_before_requests_import(self):
        real_import = builtins.__import__
        imported_requests = []
        def guarded_import(name, *args, **kwargs):
            if name == "requests" or name.startswith("requests."):
                imported_requests.append(name)
                raise AssertionError("requests must not be imported")
            return real_import(name, *args, **kwargs)
        urls = ("https://example.invalid/image", support.BASE + "../image", support.APPLE_ROOT_URL + "?changed=1",
                support.APPLE_ROOT_URL.replace("https://", "http://"))
        with patch("builtins.__import__", side_effect=guarded_import):
            for url in urls:
                with self.subTest(url=url):
                    with self.assertRaisesRegex(support.SetupError, "^unexpected_download_url$"):
                        support.download(url, 1024)
        self.assertEqual(imported_requests, [])

    def test_install_flag_required_without_creating_or_changing_state(self):
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            absent = root / "absent-state"
            existing = root / "existing-state"
            existing.mkdir()
            sentinel = existing / "unchanged.txt"
            sentinel.write_bytes(b"unchanged")
            for state in (absent, existing):
                with self.subTest(existing=state == existing):
                    # -S prevents third-party imports; argument rejection must happen first.
                    result = subprocess.run([sys.executable, "-I", "-S", str(SOURCE), "--state-dir", str(state)],
                        capture_output=True, text=True, timeout=10, check=False)
                    self.assertEqual(result.returncode, 2)
                    self.assertIn("--install is required", result.stderr)
                    self.assertEqual(result.stdout, "")
                    self.assertFalse(absent.exists())
                    self.assertEqual(sorted(path.name for path in existing.iterdir()), ["unchanged.txt"])
                    self.assertEqual(sentinel.read_bytes(), b"unchanged")


if __name__ == "__main__":
    unittest.main()
