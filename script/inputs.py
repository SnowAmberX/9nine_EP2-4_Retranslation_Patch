"""Read the supported local Sakura inputs. Never copy an entire source archive."""

import codecs
import hashlib
import re
import zlib

from dialogue import require
from psb import Atom, FormatError, uint_at


NAME_PATTERN = re.compile(rb"(?:[A-Za-z0-9_-]\x00)+" + re.escape(".txt.scn".encode("utf-16-le")))
ORDER = {
    2: (36, "e3afd62a2cfbcda16d33344243f3a1aa63bfd84ad3177026ecf39229c79ecd5e"),
    3: (48, "941930e9a1fcfbc01a98db7820356cb9135dc72ba550af0583a9cc0969e3d889"),
    4: (52, "64227a802ae00821e31b02dc7682d38ea5d6f63121cb66e9997170883deb9f38"),
}


CHART_HEADER = re.compile(r"^\*([^|]+)\|")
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
UI = ("syslangtext_cn.ini", "help_conf_cn.txt", "help_exch_cn.txt")


def decode_utf16(data, name):
    require(data.startswith(codecs.BOM_UTF16_LE), f"{name} 缺少 UTF-16LE BOM")
    return data[2:].decode("utf-16-le")


def encode_utf16(text):
    return codecs.BOM_UTF16_LE + text.encode("utf-16-le")


def read_patch(folder, part):
    path = folder / ("update.pck" if part == 4 else "sakura.exe")
    require(path.stat().st_size <= 256 * 1024 * 1024, f"{path.name} 超出支持的大小")
    data = path.read_bytes()
    if part != 4:
        require(data.startswith(b"MZ"), f"EP{part} 需要已经准备好的原版 EXE 文件")
    require(hashlib.sha256(data).hexdigest() == PATCH_HASH[part], f"EP{part} 樱空输入与已验证版本不同")
    return data


def script_names(data, part):
    start = 0 if part == 4 else 4_200_000
    names = sorted(hit.group().decode("utf-16-le") for hit in NAME_PATTERN.finditer(data, start))
    count, digest = ORDER[part]
    require(len(names) == count and hashlib.sha256(("\n".join(names) + "\n").encode()).hexdigest() == digest,
            f"EP{part} 剧本文件名不匹配")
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


def chartlist(data):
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
    result = encode_utf16("\r\n\r\n".join("\r\n".join(group) for group in groups) + "\r\n")

    return result
