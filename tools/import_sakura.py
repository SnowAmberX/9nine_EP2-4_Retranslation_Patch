"""Optionally import a verified local Sakura patch into a new JSON-only directory."""

import argparse
import codecs
from collections import defaultdict
import hashlib
import json
from pathlib import Path
import re
import struct
import sys
import zlib

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "script"))
from dialogue import apply_translation, dialogue_rows, option_rows, require
from inputs import CHART_HEADER, EXPECTED, check_order, decode_utf16, read_original, render_chart, translation_filename
from psb import Atom, FormatError, Psb, uint_at


NAME_PATTERN = re.compile(rb"(?:[A-Za-z0-9_-]\x00)+" + re.escape(".txt.scn".encode("utf-16-le")))
CHART_HEADS = {
    "so": (),
    "my": ("九次", "九日", "九重色"),
    "sr": ("天色", "天歌", "天籁音"),
    "hk": ("春色", "春恋", "春熙风"),
    "na": ("雪色", "雪花", "雪之痕"),
}
CHART_SIZE = 0xA432
PATCH_HASH = {
    2: "a84170eb97904b8d7d10c197a9db51ed1f71f81ffbd1e8c2b55ccb840044eef0",
    3: "eeb816cd101faa462ac659fd56d9df331c02f3138dccadf590fd210af6e56441",
    4: "1db38f016b65d406dd26d3e79a235be4a0b403e4fa2a4d1bf7c3d1445b107099",
}
UNUSED_SOURCE_ROWS = {
    "d08a.txt.scn": (425, 426, 427, 428, 430),
    "d09b.txt.scn": (219,),
    "d14.txt.scn": (370,),
}


def read_patch(folder, part):
    path = folder / ("update.pck" if part == 4 else "sakura.exe")
    require(path.stat().st_size <= 256 * 1024 * 1024, f"{path.name} 超出支持的大小")
    data = path.read_bytes()
    if part != 4:
        require(data.startswith(b"MZ"), f"EP{part} 需要已经准备好的原版 EXE 文件")
    require(hashlib.sha256(data).hexdigest() == PATCH_HASH[part], f"EP{part} 樱空输入与已验证版本不同")
    return data


def patch_names(data, part):
    start = 0 if part == 4 else 4_200_000
    names = sorted(hit.group().decode("utf-16-le") for hit in NAME_PATTERN.finditer(data, start))
    check_order(names, part)
    return names


def read_scripts(data, part, expected_names):
    start = 0 if part == 4 else 4_200_000
    names = [hit.group().decode("utf-16-le") for hit in NAME_PATTERN.finditer(data, start)]
    require(len(names) == len(expected_names) and set(names) == set(expected_names),
            "樱空补丁与 Steam 游戏的剧本名不一致，请检查部数和版本")
    position = start
    scripts = {}
    total = 0
    view = memoryview(data)
    while (position := data.find(b"mdf\0", position)) >= 0:
        size = uint_at(data, position + 4, 4)
        if 0 < size <= 100_000_000 and data[position + 8:position + 9] == b"\x78":
            decompressor = zlib.decompressobj()
            try:
                script = decompressor.decompress(view[position + 8:], size + 1)
            except zlib.error as error:
                raise FormatError(f"偏移 {position} 不是受支持的明文 MDF 压缩块") from error
            if decompressor.eof and len(script) == size and script.startswith(b"PSB\0"):
                index = len(scripts)
                require(index < len(names), "樱空补丁的明文剧本块多于目录项")
                total += size
                require(total <= 256 * 1024 * 1024, "展开后的剧本总大小超出支持范围")
                scripts[names[index]] = script
                position = len(data) - len(decompressor.unused_data)
                continue
        position += 4
    require(len(scripts) == len(names), f"只找到 {len(scripts)} 份明文剧本，预期 {len(names)} 份")
    return scripts


def extract_chart(data):
    marker = "*so|".encode("utf-16-le")
    index = data.find(marker)
    require(index >= 0 and data.find(marker, index + len(marker)) == -1, "EP4 流程图缺少唯一的 *so| 标记")
    start = data.rfind(codecs.BOM_UTF16_LE, 0, index)
    require(start >= 0 and index < start + CHART_SIZE and start + CHART_SIZE <= len(data)
            and (index - start) % 2 == 0, "EP4 流程图的 UTF-16LE 区段无效")
    original = decode_utf16(data[start:start + CHART_SIZE], "EP4 原始流程图")
    titles = {"so": "苏菲的世界", "my": "都", "sr": "天", "hk": "春风", "na": "希亚"}

    groups = []
    for line in original.splitlines():
        if not line.strip() or line.lstrip().startswith((";", "@", "//", "[")):
            continue
        if CHART_HEADER.match(line):
            groups.append([line])
        else:
            require(bool(groups), "EP4 流程图在首组标题前包含意外内容")
            groups[-1].append(line)
    require(len(groups) == 82, "EP4 流程图分组数量不符")

    seen = set()
    for group in groups:
        key = CHART_HEADER.match(group[0])[1]
        if key not in CHART_HEADS:
            continue
        require(key not in seen, f"EP4 流程图重复分支标题 *{key}|")
        seen.add(key)
        group[0] = "*" + key + "|" + titles[key]
        for index, title in enumerate(CHART_HEADS[key], 1):
            prefix = "\t" + "\u3000" * index
            require(len(group) > index and group[index].startswith(prefix), f"EP4 流程图 *{key}| 缩进不符")
            group[index] = prefix + title
    require(seen == CHART_HEADS.keys(), "EP4 原始流程图缺少已知的分支标题")
    render_chart(groups)
    return groups


def voice(row):
    return tuple(entry["voice"] for entry in row[3]) if isinstance(row[3], list) else ()


def rows(root):
    return [(scene["label"], row) for scene in root["scenes"] for row in scene.get("texts", [])]


def unique_by_key(items, keys):
    groups = defaultdict(list)
    for item, key in zip(items, keys, strict=True):
        if key:
            groups[key].append(item)
    return {key: members[0] for key, members in groups.items() if len(members) == 1}


def align(name, source, target):
    original = rows(source)
    converted = rows(target)
    omitted = set(UNUSED_SOURCE_ROWS.get(name, ()))
    indices = [index for index in range(len(original)) if index not in omitted]
    if name == "c02c.txt.scn":
        extra = [row for label, row in converted if label == "*C02c_all"]
        rest = [row for label, row in converted if label != "*C02c_all"]
        require(len(extra) == 17 and converted[:17] == [("*C02c_all", row) for row in extra],
                f"{name}: changed branch layout")
        voice_to_source = unique_by_key(indices, [voice(original[index][1]) for index in indices])
        voice_to_target = unique_by_key(rest, [voice(row) for row in rest])
        reused = []
        for row in extra:
            key = voice(row)
            require(key in voice_to_source and key in voice_to_target and row[2][0][1] == voice_to_target[key][2][0][1],
                    f"{name}: repeated voiced line differs")
            reused.append(voice_to_source[key])
        indices = reused + indices
    if name == "d21c.txt.scn":
        all_ages = [row for label, row in converted if label == "*d21c_all_age"]
        adult = [row for label, row in converted if label == "*d21c_adult"]
        require(len(original) == 131 and len(all_ages) == len(adult) == 117
                and all(a[2][0] == b[2][0] and voice(a) == voice(b) for a, b in zip(all_ages, adult, strict=True))
                and [row for _, row in converted[14:131]] == all_ages
                and [row for _, row in converted[131:]] == adult,
                f"{name}: repeated branches differ")
        indices.extend(range(14, 131))
    require(len(indices) == len(converted), f"{name}: incompatible dialogue counts")
    return original, converted, indices


def extract_translation(name, source, original):
    target = original.root
    require(original.version == 3 and source["name"] == target["name"] == name.removesuffix(".scn"),
            f"{name}: invalid script identity or game version")
    source_rows, target_rows, indices = align(name, source, target)

    dialogues = []
    for (scene, row, destination), (_, aligned), source_index in zip(
            dialogue_rows(target), target_rows, indices, strict=True):
        require(destination is aligned, f"{name}: incompatible dialogue order")
        item = source_rows[source_index][1]
        require(isinstance(item[2], str) and voice(item) == voice(destination), f"{name}: dialogue voice or text mismatch")
        speaker = item[1] if isinstance(item[1], str) else item[0]
        require(isinstance(speaker, str) or speaker == Atom(b"\x01"), f"{name}: unsupported speaker field")
        dialogues.append({"scene": scene, "row": row, "speaker": speaker if isinstance(speaker, str) else None,
                          "text": item[2]})

    def identity(root, scene, choice):
        return root["scenes"][scene]["label"], choice["selidx"]

    source_choices = {}
    for scene, _, choice in option_rows(source):
        key = identity(source, scene, choice)
        require(key not in source_choices, f"{name}: duplicate source option identity")
        source_choices[key] = choice

    options = []
    for scene, row, destination in option_rows(target):
        item = source_choices.pop(identity(target, scene, destination), None)
        require(item is not None, f"{name}: incompatible textual option identities")
        fields = (item.keys() | destination.keys()) - {"language", "text"}
        require(all(item.get(field) == destination.get(field) for field in fields),
                f"{name}: option execution fields differ")
        options.append({"scene": scene, "row": row, "text": item["text"]})
    require(not source_choices, f"{name}: unmatched source options")
    return {"dialogues": dialogues, "options": options}


def episode_data(folder, part):
    patch = read_patch(folder, part)
    names = patch_names(patch, part)
    scripts = read_scripts(patch, part, names)
    result = {}
    dialogues = options = 0
    for name in names:
        original = read_original(folder, name)
        data = extract_translation(name, Psb(scripts.pop(name)).root, original)
        apply_translation(name, original, data)
        result[translation_filename(name)] = data
        dialogues += len(data["dialogues"])
        options += len(data["options"])
    require((len(names), dialogues, options) == EXPECTED[part],
            f"EP{part}: 对白或选项数量与支持的版本不符")
    if part == 4:
        result["chartlist.json"] = extract_chart(patch)
    return result


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--inputs", type=Path, required=True, help="本地樱空补丁与 Steam 原文导出目录")
    parser.add_argument("--out", type=Path, required=True, help="新目录，内含各部简中 JSON，不覆盖现有内容")
    parser.add_argument("--parts", type=int, nargs="+", choices=EXPECTED, default=list(EXPECTED))
    args = parser.parse_args()
    if len(set(args.parts)) != len(args.parts):
        parser.error("--parts 不接受重复部数")
    if args.out.exists() or args.out.is_symlink():
        parser.error("--out 必须是新目录")

    try:
        data = {part: episode_data(args.inputs / str(part), part) for part in args.parts}
        args.out.mkdir(parents=True, exist_ok=False)
        for part, records in data.items():
            target = args.out / str(part)
            target.mkdir()
            for name, content in records.items():
                with (target / name).open("x", encoding="utf-8", newline="\n") as out:
                    out.write(json.dumps(content, ensure_ascii=False, indent=2) + "\n")
            print(f"EP{part}: {len(records)} 个 JSON 文件")
    except (OSError, FormatError, UnicodeError, IndexError, KeyError, TypeError, struct.error, RecursionError) as error:
        print(f"导入失败：{error}", file=sys.stderr)
        return 1
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
