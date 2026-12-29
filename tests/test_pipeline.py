"""Run with python -B -m unittest discover -s tests. No game files required."""

from pathlib import Path
import sys
import tempfile
import unittest
import zipfile


ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT / "script"))
sys.path.insert(0, str(ROOT / "tools"))
from build import publish, traditional_value, write_member
from inputs import encode_utf16, read_traditional
from prepare_export import render
from psb import Atom, FormatError


class FourLanguageTests(unittest.TestCase):
    def setUp(self):
        tmp = tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        self.folder = Path(tmp.name)
        self.tc = self.folder / "tc.txt"

    def test_line_lengths_use_utf16_units(self):
        self.tc.write_bytes(encode_utf16("D0-1-2|2|-:5:🍀:ab\r\nend|1|0\r\n"))
        self.assertEqual(read_traditional(self.tc), {"D0-1-2": [Atom(b"\x01"), "🍀:ab"]})

    def test_corrupt_streams_stop_the_build(self):
        row = "D0-0-0|2|-:1:a\n"
        for body in [row, row + "end|0|0", row * 2 + "end|2|0",
                     "D0-0-0|2|-:1:🍀\nend|1|0", row + "end|1|0\ntrailing"]:
            with self.subTest(body=body):
                self.tc.write_bytes(encode_utf16(body))
                with self.assertRaises(FormatError):
                    read_traditional(self.tc)

    def test_option_order_and_values(self):
        self.tc.write_bytes(encode_utf16("O0-1-2|3|4:show4:find4:read\nend|0|1"))
        values = read_traditional(self.tc)["O0-1-2"]
        item = traditional_value("O", "O0-1-2", values)
        self.assertEqual(list(item.items()), [
            ("searchtext", "find"), ("speechtext", "read"), ("text", "show")])

    def test_unknown_export_file_set_rejected(self):
        (self.folder / "b01.txt.scn").write_bytes(b"sample")
        with self.assertRaises(ValueError):
            render(2, self.folder)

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
