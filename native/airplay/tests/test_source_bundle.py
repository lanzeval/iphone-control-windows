"""Offline tests for source provenance and archive coverage checks."""
import hashlib
import importlib.util
from pathlib import Path
import unittest

SPEC = importlib.util.spec_from_file_location("gather_sources", Path(__file__).parents[1] / "gather_sources.py")
gather = importlib.util.module_from_spec(SPEC)
SPEC.loader.exec_module(gather)


class SourceBundleTests(unittest.TestCase):
    def setUp(self):
        self.recipe = b"pkgver=1.0\nsource=('https://example.invalid/code.tar.gz')\n"
        self.info = b"pkgbase = sample\npkgver = 1.0\npkgrel = 2\nsource = https://example.invalid/code.tar.gz\n"
        self.build = {"pkgbase": ["sample"], "pkgver": ["1.0-2"],
                      "pkgbuild_sha256sum": [hashlib.sha256(self.recipe).hexdigest()]}
        self.members = ["sample/", "sample/PKGBUILD", "sample/.SRCINFO", "sample/code.tar.gz"]

    def test_valid_recipe_must_match_signed_binary_hash(self):
        gather.validate_members("sample", self.members)
        self.assertEqual([], gather.check_recipe("sample", "1.0-2", self.recipe, self.info, self.build, self.members))
        with self.assertRaisesRegex(ValueError, "PKGBUILD hash"):
            gather.check_recipe("sample", "1.0-2", self.recipe + b"# altered", self.info, self.build, self.members)

    def test_matching_filename_is_not_enough_when_binary_version_differs(self):
        self.build["pkgver"] = ["2.0-1"]
        with self.assertRaisesRegex(ValueError, "provenance"):
            gather.check_recipe("sample", "1.0-2", self.recipe, self.info, self.build, self.members)

    def test_missing_payload_is_not_marked_complete(self):
        with self.assertRaisesRegex(ValueError, "declared source is absent"):
            gather.check_recipe("sample", "1.0-2", self.recipe, self.info, self.build, self.members[:-1])

    def test_duplicate_unsafe_or_wrong_root_members_are_rejected(self):
        for extra in ["../escape", "sample/../escape", "/sample/absolute", "other/code.tar.gz",
                      "sample/back\\slash", "sample/new\nline", "sample/PKGBUILD"]:
            with self.subTest(extra=extra), self.assertRaises(ValueError):
                gather.validate_members("sample", self.members + [extra])

    def test_both_recipe_and_source_info_required(self):
        with self.assertRaisesRegex(ValueError, "lacks"):
            gather.validate_members("sample", self.members[2:])

    def test_epoch_version_is_checked(self):
        self.info += b"epoch = 1\n"
        self.build["pkgver"] = ["1~1.0-2"]
        self.assertEqual([], gather.check_recipe("sample", "1~1.0-2", self.recipe, self.info, self.build, self.members))

    def test_renamed_source_and_embedded_vcs_tree_are_supported(self):
        self.info += b"source = snapshot::git+https://example.invalid/code.git#commit=abc\n"
        self.members += ["sample/snapshot/", "sample/snapshot/objects/pack/data.pack"]
        self.assertEqual([], gather.check_recipe("sample", "1.0-2", self.recipe, self.info, self.build, self.members))

    def test_extra_code_downloads_require_review(self):
        self.recipe += b"cargo fetch --locked\ngit submodule update --init\n# cargo vendor is documentation\n"
        self.build["pkgbuild_sha256sum"] = [hashlib.sha256(self.recipe).hexdigest()]
        self.assertEqual(2, len(gather.check_recipe("sample", "1.0-2", self.recipe, self.info, self.build, self.members)))

    def test_duplicate_metadata_is_rejected(self):
        self.build["pkgbase"] = ["sample", "other"]
        with self.assertRaisesRegex(ValueError, "Expected one"):
            gather.check_recipe("sample", "1.0-2", self.recipe, self.info, self.build, self.members)


if __name__ == "__main__":
    unittest.main()
