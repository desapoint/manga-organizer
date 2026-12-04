"""Exercise release selection and the public Mihon catalogue without talking to GitHub."""
import importlib.util
import json
import tempfile
import unittest
from pathlib import Path
from unittest.mock import Mock, patch

ROOT = Path(__file__).resolve().parents[1]
SPEC = importlib.util.spec_from_file_location("mihon_store", ROOT / "extensions" / "mihon" / "store.py")
store = importlib.util.module_from_spec(SPEC)
SPEC.loader.exec_module(store)

REPO = "desapoint/yomifold-server"
SITE = "https://desapoint.github.io/yomifold-server/"
SIGNER = "a" * 64


class ExtensionStoreTest(unittest.TestCase):
    def test_selects_the_latest_public_extension_across_release_pages(self):
        releases = [[
            {"draft": False, "tag_name": "v9.9.9"},
            {"draft": False, "tag_name": "mihon-1.6.10-20261204155000"},
            {"draft": True, "tag_name": "mihon-1.7.1"},
        ], [{"draft": False, "tag_name": "mihon-1.6.9"}]]
        with patch.object(store, "output", return_value=json.dumps(releases)):
            self.assertEqual(store.current_release(REPO), "mihon-1.6.10-20261204155000")

    def test_catalogue_lists_the_signed_apk_with_mihon_metadata(self):
        catalogue = store.build_store(REPO, SITE, 1, "1.6.1", SIGNER)
        source = store.extension_entry(catalogue)
        self.assertEqual(catalogue["signingKey"], SIGNER)
        self.assertEqual(source["extensionLib"], "1.6")
        self.assertEqual(source["sources"][0]["id"], 0x594F4D4953455256)
        self.assertEqual(source["resources"]["apkUrl"],
                         "https://github.com/desapoint/yomifold-server/releases/download/mihon-1.6.1/yomifold-mihon.apk")

    def test_prevents_replacing_a_release_or_changing_its_certificate(self):
        previous = store.build_store(REPO, SITE, 2, "1.6.2", SIGNER)
        args = Mock(repository=REPO, site_url=SITE, directory=Path("signed"))
        with patch.object(store, "current_release", return_value="mihon-1.6.2"), \
                patch.object(store, "published_store", return_value=previous), \
                patch.object(store.subprocess, "run") as run:
            with patch.object(store, "inspect_apk", return_value=(2, "1.6.2", SIGNER)):
                store.publish(args)
            with patch.object(store, "inspect_apk", return_value=(2, "1.6.3", SIGNER)):
                with self.assertRaisesRegex(ValueError, "version name and code"):
                    store.publish(args)
            with patch.object(store, "inspect_apk", return_value=(3, "1.6.3", "b" * 64)):
                with self.assertRaisesRegex(ValueError, "signing certificate"):
                    store.publish(args)
            run.assert_not_called()

    def test_stages_public_files_and_only_a_published_catalogue(self):
        with tempfile.TemporaryDirectory() as temp:
            args = Mock(repository=REPO, site_url=SITE, directory=Path(temp) / "pre-release")
            with patch.object(store, "current_release", return_value=None):
                store.stage_site(args)
            self.assertTrue((args.directory / "index.html").is_file())
            self.assertTrue((args.directory / "yomifold.png").is_file())
            self.assertFalse((args.directory / store.STORE_FILENAME).exists())
            args.directory = Path(temp) / "published"
            tag = "mihon-1.6.2-20261204155000"
            release = store.build_store(REPO, SITE, 2, "1.6.2", SIGNER, tag)
            with patch.object(store, "current_release", return_value=tag), \
                    patch.object(store, "published_store", return_value=release):
                store.stage_site(args)
            self.assertEqual(json.loads((args.directory / store.STORE_FILENAME).read_text()), release)


if __name__ == "__main__":
    unittest.main()
