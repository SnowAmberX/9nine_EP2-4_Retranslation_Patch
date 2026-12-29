"""Attach localized JSON records without changing the Steam language columns."""

import re

from psb import Atom, FormatError


FORMAT_CONTROL = re.compile(r"\\n|%(?:D\$[A-Za-z][A-Za-z0-9]*|p(?:-?\d+)?|fuser|d);|%[A-Za-z][A-Za-z0-9]*[ \t][^%;\r\n]*;")
OPTION_FIELDS = {"searchtext", "speechtext", "text"}


def require(test, message):
    if not test:
        raise FormatError(message)


def plain(text):
    return FORMAT_CONTROL.sub("", text)


def dialogue_rows(root):
    for scene, node in enumerate(root["scenes"]):
        for row, record in enumerate(node.get("texts", [])):
            yield scene, row, record


def option_rows(root):
    for scene, node in enumerate(root["scenes"]):
        for row, record in enumerate(node.get("selects", [])):
            if isinstance(record.get("text"), str) or "language" in record:
                yield scene, row, record


def check_location(record, scene, row, fields, where):
    require(isinstance(record, dict) and record.keys() == fields, f"{where}: 译文记录字段无效")
    require(type(record["scene"]) is int and type(record["row"]) is int
            and (record["scene"], record["row"]) == (scene, row), f"{where}: 译文定位或排序与 Steam 剧本不符")


def check_text(text, where):
    require(isinstance(text, str) and bool(text) and "\0" not in text, f"{where}: 译文文本无效")


def apply_translation(name, original, translation):
    target = original.root
    require(original.version == 3 and target["name"] == name.removesuffix(".scn"),
            f"{name}: Steam 剧本名称或 PSB 版本无效")
    require(isinstance(translation, dict) and translation.keys() == {"dialogues", "options"},
            f"{name}: 译文对象须仅含 dialogues 和 options")
    require(isinstance(translation["dialogues"], list) and isinstance(translation["options"], list),
            f"{name}: dialogues 和 options 须为数组")

    dialogues, choices = list(dialogue_rows(target)), list(option_rows(target))
    require(len(dialogues) == len(translation["dialogues"]) and len(choices) == len(translation["options"]),
            f"{name}: 译文对白或选项数量与 Steam 剧本不符")
    appends = []
    for (scene, row, original_row), record in zip(dialogues, translation["dialogues"], strict=True):
        where = f"{name}: 对白 {scene}/{row}"
        check_location(record, scene, row, {"scene", "row", "speaker", "text"}, where)
        check_text(record["text"], where)
        speaker = record["speaker"]
        if speaker is None:
            speaker = Atom(b"\x01")
        else:
            check_text(speaker, where)
        require(isinstance(original_row, list) and len(original_row) >= 3, f"{where}: Steam 对白结构无效")
        columns = original_row[2]
        require(isinstance(columns, list) and len(columns) == 3 and isinstance(columns[2], list)
                and len(columns[2]) in (2, 4), f"{where}: Steam 对白语言列或第三列字段数无效")
        text = record["text"]
        unformatted = plain(text)
        localized = [speaker, text]
        if len(columns[2]) == 4 or text != unformatted:
            localized.extend((unformatted, unformatted))
        appends.append((columns, localized))

    for (scene, row, original_row), record in zip(choices, translation["options"], strict=True):
        where = f"{name}: 选项 {scene}/{row}"
        check_location(record, scene, row, {"scene", "row", "text"}, where)
        text = record["text"]
        check_text(text, where)
        columns = original_row.get("language")
        require(isinstance(original_row.get("text"), str) and isinstance(columns, list) and len(columns) == 3
                and isinstance(columns[2], dict) and columns[2].keys() == OPTION_FIELDS,
                f"{where}: Steam 选项语言列或第三列字段无效")
        unformatted = plain(text)
        appends.append((columns, {"searchtext": unformatted, "speechtext": unformatted, "text": text}))

    for columns, localized in appends:
        columns.append(localized)
    return target
