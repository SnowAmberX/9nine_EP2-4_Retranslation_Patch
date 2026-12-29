"""Load checked local Steam originals and the repository's JSON translation records."""

import codecs
import hashlib
import json
from pathlib import Path
import re

from dialogue import require
from psb import FormatError, Psb


CHS_TEXT = Path(__file__).resolve().parents[1] / "resource" / "chs_text"
ORDER = {
    2: (36, "e3afd62a2cfbcda16d33344243f3a1aa63bfd84ad3177026ecf39229c79ecd5e"),
    3: (48, "941930e9a1fcfbc01a98db7820356cb9135dc72ba550af0583a9cc0969e3d889"),
    4: (52, "64227a802ae00821e31b02dc7682d38ea5d6f63121cb66e9997170883deb9f38"),
}
EXPECTED = {
    2: (36, 11371, 7),
    3: (48, 11935, 13),
    4: (52, 14538, 27),
}
UI = ("syslangtext_cn.ini", "help_conf_cn.txt", "help_exch_cn.txt")
CHART_HEADER = re.compile(r"^\*([^|]+)\|")
TRANSLATION_FILE = re.compile(r"[A-Za-z0-9_-]+\.txt\.json")


def decode_utf16(data, name):
    require(data.startswith(codecs.BOM_UTF16_LE), f"{name} 缺少 UTF-16LE BOM")
    return data[2:].decode("utf-16-le")


def encode_utf16(text):
    return codecs.BOM_UTF16_LE + text.encode("utf-16-le")


def check_order(names, part):
    count, digest = ORDER[part]
    require(len(names) == count and hashlib.sha256(("\n".join(names) + "\n").encode()).hexdigest() == digest,
            f"EP{part} 剧本文件名不匹配")


def translation_filename(name):
    return name.removesuffix(".scn") + ".json"


def translation_names(folder, part):
    names = []
    chart = False
    for item in folder.iterdir():
        require(item.is_file() and not item.is_symlink(), f"EP{part} 译文目录含意外项目：{item.name}")
        if part == 4 and item.name == "chartlist.json":
            chart = True
            continue
        require(TRANSLATION_FILE.fullmatch(item.name) is not None, f"EP{part} 译文目录含意外文件：{item.name}")
        names.append(item.name.removesuffix(".json") + ".scn")
    require(part != 4 or chart, "EP4 译文目录缺少 chartlist.json")
    names.sort()
    check_order(names, part)
    return names


def strict_object(pairs):
    result = {}
    for key, value in pairs:
        require(key not in result, "JSON 对象包含重复字段")
        result[key] = value
    return result


def read_json(path):
    require(path.is_file() and not path.is_symlink(), f"{path.name} 不是常规 JSON 文件")
    require(0 < path.stat().st_size <= 20 * 1024 * 1024, f"{path.name} 大小异常")
    try:
        return json.loads(path.read_text(encoding="utf-8"), object_pairs_hook=strict_object)
    except json.JSONDecodeError as error:
        raise FormatError(f"{path.name}:{error.lineno}:{error.colno} 无效的 JSON") from error
    except FormatError as error:
        raise FormatError(f"{path.name}: {error}") from error
    except ValueError as error:
        raise FormatError(f"{path.name} 包含无效的 JSON 数值") from error


def read_original(folder, name):
    path = folder / "original" / name
    require(0 < path.stat().st_size <= 20 * 1024 * 1024, f"{name} 剧本大小异常")
    return Psb(path.read_bytes())


def render_chart(groups):
    require(isinstance(groups, list) and len(groups) == 82, "EP4 流程图须有 82 个分组")
    for index, group in enumerate(groups):
        where = f"EP4 流程图组 {index}"
        require(isinstance(group, list) and group, f"{where} 须为非空行数组")
        for line in group:
            require(isinstance(line, str) and line.strip() and "\0" not in line and line.splitlines() == [line]
                    and not line.lstrip().startswith((";", "@", "//", "[")), f"{where} 含无效的行")
        require(CHART_HEADER.match(group[0]) and not any(CHART_HEADER.match(line) for line in group[1:]),
                f"{where} 须以唯一的流程图标题开头")
    return encode_utf16("\r\n\r\n".join("\r\n".join(group) for group in groups) + "\r\n")
