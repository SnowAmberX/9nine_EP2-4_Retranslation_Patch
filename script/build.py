"""Build Sakura-only differential packages against local Steam scripts."""

from pathlib import Path
import argparse
import hashlib
import os
import struct
import sys
import tempfile
import zipfile

from delta import pack_delta, script_delta
from dialogue import apply_translation, require
from inputs import CHS_TEXT, EXPECTED, UI, encode_utf16, read_json, read_original, render_chart, translation_filename, translation_names
from psb import FormatError

def support_files(folder, part, translation_folder):
    template = Path(__file__).with_name("envscript.tjs.in").read_text(encoding="utf-8")
    require(template.count("@@SCENARIO_PATH@@") == 1, "envscript.tjs.in 的流程图占位符无效")
    scenario = '    global.Storages.addAutoPath(patch + "scenario/");' if part == 4 else ""
    script = template.replace("@@SCENARIO_PATH@@", scenario)
    result = {"envscript.tjs": encode_utf16(script.replace("\n", "\r\n"))}
    for name in UI:
        data = (folder / "original" / name).read_bytes()
        require(0 < len(data) < 1_000_000, f"{name} 界面文件大小异常")
        # Local UI fallback: the published data contains two hashes and a COPY record only.
        delta, _ = pack_delta(data, [(0, len(data))])
        result["_patch/main/" + name.replace("_cn.", "_sc.") + ".s9"] = delta
    if part == 4:
        result["_patch/scenario/chartlist_sc.ks"] = render_chart(read_json(translation_folder / "chartlist.json"))
    return result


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
    script_count, dialogue_count, option_count = EXPECTED[part]
    folder = inputs / str(part)
    translation_folder = CHS_TEXT / str(part)
    names = translation_names(translation_folder, part)
    extras = support_files(folder, part, translation_folder)
    dialogues = options = 0
    digests = {}
    output = packs / f"{part}.zip"

    with tempfile.TemporaryDirectory(prefix=".sakura-", dir=packs) as temporary:
        pending = Path(temporary) / output.name
        with zipfile.ZipFile(pending, mode="x") as archive:
            for name in names:
                original = read_original(folder, name)
                data = read_json(translation_folder / translation_filename(name))
                merged = apply_translation(name, original, data)
                dialogues += len(data["dialogues"])
                options += len(data["options"])
                write_member(archive, "_patch/scn/" + name + ".s9", script_delta(original, merged), digests)
            for name, data in extras.items():
                write_member(archive, name, data, digests)

        require((len(names), dialogues, options) ==
                (script_count, dialogue_count, option_count), f"EP{part}: 对白或选项数量与支持的版本不符")
        require(has_members(pending, digests), "新 ZIP 的成员、CRC 或内容哈希回读不符")
        status = publish(pending, output, digests)

    print(f"EP{part} {status} {output} | {script_count} 份剧本，{dialogue_count} 条对白，{option_count} 个选项", flush=True)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--inputs", type=Path, required=True, help="本地 Steam 原文导出目录")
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
        parser.error("Steam 原文导出目录和输出 packs/ 不得重叠")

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
