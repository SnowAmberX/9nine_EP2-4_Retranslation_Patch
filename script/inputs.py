"""Read local, unprotected script containers and the exported Traditional Chinese records."""

import codecs
import hashlib
import re
import zlib

from dialogue import require
from psb import Atom, FormatError, uint_at


NAME_PATTERN = re.compile(rb"(?:[A-Za-z0-9_-]\x00)+" + re.escape(".txt.scn".encode("utf-16-le")))
RECORD_START = re.compile(r"([DO][0-9]+-[0-9]+-[0-9]+)\|([234])\|")
RECORD_END = re.compile(r"end\|([0-9]+)\|([0-9]+)\s*")
FIELD_LENGTH = re.compile(r"(-|[0-9]{1,9}):")
CHART_HEADER = re.compile(r"^\*([^|]+)\|")
CHART_HEADS = {
    "so": (),
    "my": ("九次", "九日", "九重色"),
    "sr": ("天色", "天歌", "天籁音"),
    "hk": ("春色", "春恋", "春熙风"),
    "na": ("雪色", "雪花", "雪之痕"),
}
CHART_SIZE = 0xA432
CHART_HASH = "73c204d29a0f7da401da42419f40b20a7c8ab5749a866b7bc7aae45e0ac76253"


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
    return data


def read_scripts(data, part, expected_names):
    start = 0 if part == 4 else 4_200_000
    names = [hit.group().decode("utf-16-le") for hit in NAME_PATTERN.finditer(data, start)]
    require(len(names) == len(expected_names) and set(names) == set(expected_names),
            "樱空补丁与 Steam 模板的剧本名不一致，请检查部数和版本")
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


def read_traditional(path):
    require(path.stat().st_size <= 32 * 1024 * 1024, "繁中导出文件超出支持的大小")
    text = decode_utf16(path.read_bytes(), path.name)
    require("\0" not in text, f"{path.name} 包含无效的 NUL 字符")
    records = {}
    counts = {"D": 0, "O": 0}
    cursor = 0
    while cursor < len(text):
        end = RECORD_END.fullmatch(text, cursor)
        if end:
            require(tuple(map(int, end.groups())) == (counts["D"], counts["O"]), "繁中导出尾部计数不符")
            return records
        match = RECORD_START.match(text, cursor)
        require(match is not None, f"字符偏移 {cursor} 无法读取繁中记录头")
        key, count = match.groups()
        require(key not in records and (key[0] != "O" or count == "3"), f"繁中记录 {key} 重复或字段数量不符")
        cursor = match.end()
        values = []
        for _ in range(int(count)):
            field = FIELD_LENGTH.match(text, cursor)
            require(field is not None, f"繁中记录 {key} 的字段长度无效")
            cursor = field.end()
            if field[1] == "-":
                values.append(Atom(b"\x01"))
                continue
            length = int(field[1])
            require(length <= 2 * (len(text) - cursor), f"繁中记录 {key} 的字段长度越界")
            finish = cursor
            remaining = length
            while remaining > 0 and finish < len(text):
                remaining -= 2 if ord(text[finish]) > 0xffff else 1
                finish += 1
            require(remaining == 0, f"繁中记录 {key} 的 UTF-16 长度不符")
            values.append(text[cursor:finish])
            cursor = finish
        records[key] = values
        counts[key[0]] += 1
        if text.startswith("\r\n", cursor):
            cursor += 2
        else:
            require(text[cursor:cursor + 1] in ("\r", "\n"), f"繁中记录 {key} 后缺少行尾")
            cursor += 1
    raise FormatError("繁中导出缺少 end 计数尾行")


def chartlist(data, chinese_template):
    marker = "*so|".encode("utf-16-le")
    index = data.find(marker)
    require(index >= 0 and data.find(marker, index + len(marker)) == -1, "EP4 流程图缺少唯一的 *so| 标记")
    start = data.rfind(codecs.BOM_UTF16_LE, 0, index)
    require(start >= 0 and index < start + CHART_SIZE and start + CHART_SIZE <= len(data)
            and (index - start) % 2 == 0, "EP4 流程图的 UTF-16LE 区段无效")
    original = decode_utf16(data[start:start + CHART_SIZE], "EP4 原始流程图")
    template = decode_utf16(chinese_template, "chartlist_cn.ks")
    labels = {}
    for line in template.splitlines():
        match = CHART_HEADER.match(line)
        if match and match[1] in CHART_HEADS:
            require(match[1] not in labels, f"EP4 模板流程图重复标题 *{match[1]}|")
            labels[match[1]] = line
    require(labels.keys() == CHART_HEADS.keys(), "EP4 模板流程图缺少已知的中文标题")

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
        group[0] = labels[key]
        for index, title in enumerate(CHART_HEADS[key], 1):
            prefix = "\t" + "\u3000" * index
            require(len(group) > index and group[index].startswith(prefix), f"EP4 流程图 *{key}| 缩进不符")
            group[index] = prefix + title
    require(seen == CHART_HEADS.keys(), "EP4 原始流程图缺少已知的分支标题")
    result = encode_utf16("\r\n\r\n".join("\r\n".join(group) for group in groups) + "\r\n")
    require(hashlib.sha256(result).hexdigest() == CHART_HASH, "EP4 流程图回读指纹不符，请检查输入版本")
    return result
