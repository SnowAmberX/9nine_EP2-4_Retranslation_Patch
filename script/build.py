"""Build personal-use four-language ZIPs from local files with Python 3.10+."""

from collections import Counter
from pathlib import Path
import argparse
import hashlib
import os
import re
import struct
import sys
import tempfile
import zipfile

from dialogue import convert, masked, require
from inputs import chartlist, decode_utf16, encode_utf16, read_patch, read_scripts, read_traditional
from psb import Atom, FormatError, Psb


EXPECTED = {
    2: ("b", 36, 11371, 7),
    3: ("c", 48, 11935, 13),
    4: ("d", 52, 14538, 27),
}
SUPPLIED_TEXT = ("syslangtext_cn.ini", "help_conf_cn.txt", "help_exch_cn.txt")
FONTS = ("SourceHanSansCN-Bold.otf", "SourceHanSansCN-Medium.otf", "LICENSE.txt")
NULL = Atom(b"\x01")


def field_paths(root, script_index):
    for scene_index, scene in enumerate(root["scenes"]):
        for row_index, row in enumerate(scene.get("texts", [])):
            yield "D", f"D{script_index}-{scene_index}-{row_index}", row[2]
        for row_index, choice in enumerate(scene.get("selects", [])):
            if "language" in choice:
                yield "O", f"O{script_index}-{scene_index}-{row_index}", choice["language"]


def traditional_value(kind, key, values):
    if kind == "D":
        require(len(values) in (2, 4) and (isinstance(values[0], str) or values[0] == NULL)
                and all(isinstance(value, str) for value in values[1:]), f"{key}: 繁中对白字段不符")
        return values

    require(len(values) == 3 and all(isinstance(value, str) for value in values),
            f"{key}: 繁中选项字段不符")
    return {"searchtext": values[1], "speechtext": values[2], "text": values[0]}


def with_traditional(name, source, script_index, traditional, seen, counts):
    psb = Psb(source)
    root = psb.root
    control = masked(root)
    previous = {}
    inserted = {}
    key_index = {label: index for index, label in enumerate(psb.names)}

    for kind, key, languages in field_paths(root, script_index):
        require(isinstance(languages, list) and len(languages) == 3 and key in traditional and key not in seen,
                f"{name}: 繁中记录 {key} 没有唯一的三语源条目")
        value = traditional_value(kind, key, traditional[key])
        if kind == "O":
            key_ids = [key_index[field] for field in value]
            require(isinstance(languages[2], dict) and list(value) == list(languages[2])
                    and key_ids == sorted(key_ids), f"{name}: 选项 {key} 的 PSB 键顺序不符")
        previous[key] = languages[:]
        inserted[key] = value
        languages.insert(2, value)
        seen.add(key)
        counts[kind] += 1

    rebuilt = psb.rebuild(root)
    reread = Psb(rebuilt)
    require(reread.root == root and masked(reread.root) == control
            and rebuilt[reread.chunk_offsets:] == source[psb.chunk_offsets:],
            f"{name}: PSB 回读与写入不符")
    for kind, key, languages in field_paths(reread.root, script_index):
        require(len(languages) == 4 and languages[:2] + languages[3:] == previous[key]
                and languages[2] == inserted[key], f"{name}: 语言槽 {key} 回读不符")
        if kind == "O":
            require(list(languages[2]) == list(previous[key][2]), f"{name}: 选项 {key} 回读键顺序不符")
    return rebuilt


def menu_labels(data, name):
    text = decode_utf16(data, name)
    for key, value in {
        "textLanguageMenuItem_cn": "繁體中文(&T)",
        "subLanguageMenuItem_cn": "繁體中文",
    }.items():
        text, changes = re.subn(rf"^({key}[\t ]+)[^\r\n]+", lambda match: match[1] + value, text, flags=re.MULTILINE)
        require(changes == 1, f"{name}: {key} 应有且仅有一行")
    for key, value in {
        "textLanguageMenuItem_sc": "简体中文(&C)",
        "subLanguageMenuItem_sc": "简体中文",
    }.items():
        require(re.findall(rf"^{key}[\t ]+([^\r\n]+)", text, flags=re.MULTILINE) == [value],
                f"{name}: 简中菜单标签 {key} 不匹配")
    return encode_utf16(text)


def support_files(inputs, folder, part, patch):
    template = Path(__file__).with_name("envscript.tjs.in").read_text(encoding="utf-8")
    require(template.count("@@SCENARIO_PATH@@") == 1, "envscript.tjs.in 的流程图占位符无效")
    scenario = '    global.Storages.addAutoPath(patch + "scenario/");' if part == 4 else ""
    script = template.replace("@@SCENARIO_PATH@@", scenario)
    result = {"envscript.tjs": encode_utf16(script.replace("\n", "\r\n"))}
    for name in SUPPLIED_TEXT:
        data = (folder / "template" / "main" / name).read_bytes()
        require(bool(decode_utf16(data, name).strip()), f"{name} 没有界面文本")
        if name == "syslangtext_cn.ini":
            data = menu_labels(data, name)
        result["_patch/main/" + name.replace("_cn.", "_sc.")] = data

    for name in FONTS:
        data = (inputs / "font" / name).read_bytes()
        require(bool(data) and (name == "LICENSE.txt" or data.startswith(b"OTTO")),
                f"{name} 为空或不是预期的 OpenType 字体")
        result["_patch/font/" + name] = data

    if part == 4:
        chinese_chart = (folder / "template" / "scenario" / "chartlist_cn.ks").read_bytes()
        result["_patch/scenario/chartlist_sc.ks"] = chartlist(patch, chinese_chart)
    return result


def script_names(folder, prefix, count):
    template = folder / "template" / "scn"
    names = sorted(item.name for item in template.glob("*.txt.scn") if item.is_file())
    pattern = re.compile(rf"{prefix}[A-Za-z0-9_-]*\.txt\.scn")
    require(len(names) == count and all(pattern.fullmatch(name) for name in names),
            f"{template}: 应提供本部完整的 {count} 份 Steam 模板剧本")
    return template, names


def write_member(archive, name, data, digests):
    # Fixed member timestamps make repeated builds independent of the local clock.
    info = zipfile.ZipInfo(name)
    archive.writestr(info, data, compress_type=zipfile.ZIP_DEFLATED, compresslevel=7)
    digests[name] = (len(data), hashlib.sha256(data).digest())


def has_members(path, digests):
    if not path.is_file() or path.is_symlink():
        return False
    try:
        with zipfile.ZipFile(path) as archive:
            members = archive.infolist()
            if len(members) != len(digests) or {info.filename for info in members} != digests.keys():
                return False
            for info in members:
                size, expected = digests[info.filename]
                if info.file_size != size or info.flag_bits & 1:
                    return False
                if hashlib.sha256(archive.read(info)).digest() != expected:
                    return False
            return True
    except (OSError, ValueError, zipfile.BadZipFile, RuntimeError, NotImplementedError):
        return False


def publish(pending, output, digests):
    if os.path.lexists(output):
        require(has_members(output, digests), f"{output} 已存在且内容不同，请换一个输出目录")
        return "已存在并通过核对"

    try:
        if os.name == "nt":
            # Windows rename fails if another process has created the destination.
            pending.rename(output)
        else:
            # A same-filesystem hard link publishes without replacing an existing destination.
            os.link(pending, output)
    except FileExistsError as error:
        raise FormatError(f"{output} 在构建时被创建，请重新检查输出目录") from error
    return "已生成"


def build_part(inputs, packs, part):
    prefix, script_count, dialogue_count, option_count = EXPECTED[part]
    folder = inputs / str(part)
    template, names = script_names(folder, prefix, script_count)
    patch = read_patch(folder, part)
    scripts = read_scripts(patch, part, names)
    traditional = read_traditional(folder / "tc.txt")
    extras = support_files(inputs, folder, part, patch)
    seen = set()
    totals = Counter()
    simple = Counter()
    digests = {}
    output = packs / f"{part}.zip"

    with tempfile.TemporaryDirectory(prefix=".sakura-", dir=packs) as temporary:
        pending = Path(temporary) / output.name
        with zipfile.ZipFile(pending, mode="x") as archive:
            for script_index, name in enumerate(names):
                stage = convert(name, scripts.pop(name), (template / name).read_bytes(), simple)
                final = with_traditional(name, stage, script_index, traditional, seen, totals)
                write_member(archive, "_patch/scn/" + name, final, digests)
            for name, data in extras.items():
                write_member(archive, name, data, digests)

        require(seen == traditional.keys(), "繁中导出含未对应的记录，请检查模板和导出顺序")
        require((totals["D"], totals["O"]) == (dialogue_count, option_count)
                and (simple["dialogue"], simple["options"]) == (dialogue_count, option_count),
                f"EP{part}: 对白或选项数量与支持的版本不符")
        require(has_members(pending, digests), "新 ZIP 的成员、CRC 或内容哈希回读不符")
        status = publish(pending, output, digests)

    print(f"EP{part} {status} {output} | {script_count} 份剧本，{dialogue_count} 条对白，{option_count} 个选项", flush=True)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--inputs", type=Path, required=True, help="本地原料目录")
    parser.add_argument("--out", type=Path, required=True, help="输出根目录，文件写入 packs/")
    parser.add_argument("--parts", type=int, choices=EXPECTED, nargs="+", default=list(EXPECTED),
                        help="要构建的部数，默认 2 3 4")
    args = parser.parse_args()
    if len(set(args.parts)) != len(args.parts):
        parser.error("--parts 不接受重复部数")

    inputs = args.inputs.resolve()
    packs = args.out.resolve() / "packs"
    if packs.resolve() != packs:
        parser.error("输出 packs/ 不得是指向其他目录的链接")
    if not inputs.is_dir():
        parser.error("--inputs 须指向已准备好的本地目录")
    if packs.is_relative_to(inputs) or inputs.is_relative_to(packs):
        parser.error("原料目录和输出 packs/ 不得重叠")

    failed = []
    for part in args.parts:
        try:
            packs.mkdir(parents=True, exist_ok=True)
            build_part(inputs, packs, part)
        except (OSError, FormatError, UnicodeError, IndexError, KeyError, TypeError,
                struct.error, RecursionError, zipfile.BadZipFile) as error:
            failed.append(part)
            print(f"EP{part} 构建失败：{error}", file=sys.stderr, flush=True)
    return 1 if failed else 0


if __name__ == "__main__":
    raise SystemExit(main())
