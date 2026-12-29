"""Run with python -B -m unittest discover -s tests. No game files required."""

from copy import deepcopy
import hashlib
import json
from pathlib import Path
import struct
import sys
import tempfile
from types import SimpleNamespace
import unittest
from unittest.mock import patch
import zipfile


ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT / "script"))
sys.path.insert(0, str(ROOT / "tools"))
from build import publish, write_member
from delta import pack_delta
from dialogue import apply_translation
from import_sakura import extract_translation, patch_names, read_patch
from inputs import read_json, render_chart, translation_names
from prepare_export import render
from psb import Atom, FormatError


def language_fixture():
    original_text = [["J", "one"], ["E", "two"], ["T", "three"]]
    original_options = [{"searchtext": s, "speechtext": s, "text": s} for s in ("A", "B", "C")]
    scene = {
        "label": "scene",
        "texts": [["speaker", None, deepcopy(original_text), None]],
        "selects": [
            {"selidx": Atom(b"\x04"), "target": "silent"},
            {"selidx": Atom(b"\x05"), "target": "test", "text": "A", "language": deepcopy(original_options)},
        ],
    }
    return SimpleNamespace(version=3, root={"name": "sample.txt", "scenes": [scene]})


def translation_fixture():
    return {
        "dialogues": [{"scene": 0, "row": 0, "speaker": "B", "text": r"X\nY"}],
        "options": [{"scene": 0, "row": 1, "text": "D"}],
    }


def apply_fixture(original, data):
    return apply_translation("sample.txt.scn", original, data)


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
        original = language_fixture()
        previous = deepcopy(original.root["scenes"][0]["texts"][0][2])
        merged = apply_fixture(original, translation_fixture())
        self.assertEqual(merged["scenes"][0]["texts"][0][2], previous + [["B", r"X\nY", "XY", "XY"]])
        with self.assertRaises(FormatError):
            apply_fixture(original, translation_fixture())

    def test_append_options_keeps_targets_and_original_index(self):
        original = language_fixture()
        previous = deepcopy(original.root["scenes"][0]["selects"])
        merged = apply_fixture(original, translation_fixture())
        current = merged["scenes"][0]["selects"]
        self.assertEqual(current[0], previous[0])
        self.assertEqual(current[1]["language"][:3], previous[1]["language"])
        self.assertEqual(list(current[1]["language"][3].items()),
                         [("searchtext", "D"), ("speechtext", "D"), ("text", "D")])
        self.assertEqual(current[1]["target"], "test")

    def test_null_speaker_and_original_third_slot_arity(self):
        original = language_fixture()
        original.root["scenes"][0]["texts"][0][2][2].extend(("three", "three"))
        data = translation_fixture()
        data["dialogues"][0].update(speaker=None, text="C")
        applied = apply_fixture(original, data)
        self.assertEqual(applied["scenes"][0]["texts"][0][2][3], [Atom(b"\x01"), "C", "C", "C"])

    def test_json_validation_rejects_wrong_location_and_field_types(self):
        for bucket, key, value in (
            ("options", "row", 0), ("dialogues", "scene", False),
            ("dialogues", "text", ""), ("dialogues", "speaker", ""), ("options", "text", None),
            ("dialogues", "extra", "not in schema"),
        ):
            with self.subTest(bucket=bucket, key=key, value=value):
                original = language_fixture()
                data = translation_fixture()
                data[bucket][0][key] = value
                before = deepcopy(original.root)
                with self.assertRaises(FormatError):
                    apply_fixture(original, data)
                self.assertEqual(original.root, before)

    def test_json_validation_rejects_wrong_counts_and_column_shape(self):
        for option in ("missing row", "wrong third arity", "wrong option keys"):
            with self.subTest(option=option):
                original = language_fixture()
                data = translation_fixture()
                scene = original.root["scenes"][0]
                if option == "missing row":
                    data["dialogues"] = []
                elif option == "wrong third arity":
                    scene["texts"][0][2][2].append("invalid")
                else:
                    scene["selects"][1]["language"][2].pop("speechtext")
                with self.assertRaises(FormatError):
                    apply_fixture(original, data)

    def test_read_json_rejects_duplicate_fields(self):
        path = self.folder / "example.json"
        path.write_text('{"dialogues":[],"dialogues":[],"options":[]}', encoding="utf-8")
        with self.assertRaises(FormatError):
            read_json(path)

    def test_optional_source_import_uses_shared_translation_path(self):
        original = language_fixture()
        source = {"name": "sample.txt", "scenes": [{
            "label": "scene", "texts": [["A", "B", r"X\nY", None]],
            "selects": [{"selidx": Atom(b"\x04"), "target": "silent"},
                        {"selidx": Atom(b"\x05"), "target": "test", "text": "D"}],
        }]}
        exported = extract_translation("sample.txt.scn", source, original)
        self.assertEqual(exported, translation_fixture())
        self.assertEqual(list(exported["dialogues"][0]), ["scene", "row", "speaker", "text"])
        self.assertEqual(list(exported["options"][0]), ["scene", "row", "text"])
        self.assertEqual(apply_fixture(original, exported), apply_fixture(language_fixture(), translation_fixture()))

    def test_prepare_prefers_local_json_and_does_not_fallback_when_invalid(self):
        translations = self.folder / "translations"
        folder = translations / "2"
        folder.mkdir(parents=True)
        inputs = self.folder / "inputs"
        (folder / "sample.txt.json").write_text(json.dumps(translation_fixture()), encoding="utf-8")
        order = (1, hashlib.sha256(b"sample.txt.scn\n").hexdigest())
        with patch.dict("inputs.ORDER", {2: order}), patch("prepare_export.read_patch") as read_archive:
            self.assertEqual(translation_names(folder, 2), ["sample.txt.scn"])
            script = render(2, translations, inputs).decode("utf-16")
            self.assertIn('["sample.txt.scn","syslangtext_cn.ini","help_conf_cn.txt","help_exch_cn.txt"]', script)
            (folder / "unknown.json").write_text("{}", encoding="utf-8")
            with self.assertRaises(FormatError):
                render(2, translations, inputs)
            read_archive.assert_not_called()

    def test_prepare_falls_back_to_verified_local_archive(self):
        translations = self.folder / "translations"
        inputs = self.folder / "inputs"
        for part, filename in ((2, "sakura.exe"), (4, "update.pck")):
            with self.subTest(part=part):
                archive = inputs / str(part) / filename
                archive.parent.mkdir(parents=True)
                prefix = b"MZ" + bytes(4_200_000 - 2) if part == 2 else b""
                payload = prefix + "sample.txt.scn".encode("utf-16-le")
                archive.write_bytes(payload)
                order = (1, hashlib.sha256(b"sample.txt.scn\n").hexdigest())
                digest = hashlib.sha256(payload).hexdigest()
                with patch.dict("inputs.ORDER", {part: order}), patch.dict("import_sakura.PATCH_HASH", {part: digest}):
                    script = render(part, translations, inputs).decode("utf-16")
                self.assertIn('["sample.txt.scn","syslangtext_cn.ini","help_conf_cn.txt","help_exch_cn.txt"]', script)

    def test_prepare_requires_self_supplied_translation_and_lists_paths(self):
        translations = self.folder / "translations"
        inputs = self.folder / "inputs"
        with self.assertRaisesRegex(FormatError, "缺少自备译文") as failure:
            render(4, translations, inputs)
        self.assertIn(str(translations / "4"), str(failure.exception))
        self.assertIn(str(inputs / "4" / "update.pck"), str(failure.exception))

    def test_render_chart_has_bom_group_separators_and_final_crlf(self):
        groups = [[f"*branch{i}|标题", "\t\u3000例"] for i in range(82)]
        rendered = render_chart(groups)
        expected = "\r\n\r\n".join("\r\n".join(group) for group in groups) + "\r\n"
        self.assertEqual(rendered, b"\xff\xfe" + expected.encode("utf-16-le"))
        groups[0].append("@invalid")
        with self.assertRaises(FormatError):
            render_chart(groups)

    def test_reject_unknown_local_inputs(self):
        (self.folder / "sakura.exe").write_bytes(b"MZ" + bytes(128))
        with self.assertRaises(FormatError):
            read_patch(self.folder, 2)
        with self.assertRaises(FormatError):
            patch_names(b"sample", 4)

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
