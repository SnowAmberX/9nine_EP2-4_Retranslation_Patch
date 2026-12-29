"""Run with python -B -m unittest discover -s tests. No game files required."""

from pathlib import Path
import sys
import tempfile
import unittest
import zipfile


ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT / "script"))
sys.path.insert(0, str(ROOT / "tools"))
from build import publish, write_member
from delta import pack_delta
from dialogue import copy_dialogue, copy_options
from inputs import script_names
from prepare_export import render
from psb import Atom, FormatError
from collections import Counter
import hashlib
import struct


class FourLanguageTests(unittest.TestCase):
    def setUp(self):
        tmp = tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        self.folder = Path(tmp.name)

    def test_original_stays_at_source(self):
        secret = b"private local only"
        translated = "sample C".encode()
        binary, final = pack_delta(secret, [(0, len(secret)), translated])
        self.assertEqual(final, secret + translated)
        self.assertNotIn(secret, binary)
        self.assertEqual(struct.unpack_from("<4sii32s32s", binary), (
            b"S9D1", len(secret), len(final), hashlib.sha256(secret).digest(), hashlib.sha256(final).digest()))
        self.assertEqual(binary[76:], struct.pack("<iii", len(secret), 0, -len(translated)) + translated + bytes(4))

    def test_reject_out_of_bounds(self):
        for item in ((-1, 2), (1, 5), (3, 2)):
            with self.subTest(item=item), self.assertRaises(FormatError):
                pack_delta(b"data", [item])

    def test_append_dialogue_preserves_originals(self):
        src = ["A", "B", r"X\nY", None]
        blocks = [["J", "one"], ["E", "two"], ["T", "three"]]
        row = ["speaker", None, blocks.copy(), None]
        copy_dialogue("fixture", src, row, Counter())
        self.assertEqual(row[2], blocks + [["B", r"X\nY", "XY", "XY"]])
        with self.assertRaises(FormatError):
            copy_dialogue("fixture", src, row, Counter())

    def test_append_options_keeps_targets_and_text(self):
        def fixture(option):
            return {"scenes": [{"label": "scene", "selects": [option]}]}
        original = [{"searchtext": s, "speechtext": s, "text": s} for s in ("A", "B", "C")]
        common = {"selidx": Atom(b"\x04"), "target": "test"}
        dst = {**common, "text": "A", "language": original.copy()}
        src = {**common, "text": "D"}
        copy_options("example", fixture(src), fixture(dst), Counter())
        self.assertEqual(dst["language"][:3], original)
        self.assertEqual(dst["language"][3], {"searchtext": "D", "speechtext": "D", "text": "D"})
        self.assertEqual(dst["target"], "test")

    def test_reject_unknown_local_inputs(self):
        (self.folder / "sakura.exe").write_bytes(b"MZ" + bytes(128))
        with self.assertRaises(FormatError):
            render(2, self.folder)
        with self.assertRaises(FormatError):
            script_names(b"sample", 4)

    def test_publication_preserves_unknown_files(self):
        output = self.folder / "2.zip"
        pending = self.folder / "temp.zip"
        digests = {}
        with zipfile.ZipFile(pending, "x") as archive:
            write_member(archive, "asset", b"example", digests)
        output.write_bytes(b"local file")
        with self.assertRaises(FormatError):
            publish(pending, output, digests)
        self.assertEqual(output.read_bytes(), b"local file")


if __name__ == "__main__":
    unittest.main()
