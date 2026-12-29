from __future__ import annotations

from dataclasses import dataclass
from functools import cached_property
import struct
import zlib


class FormatError(ValueError):
    pass


@dataclass(frozen=True)
class Atom:
    raw: bytes


def uint_at(data: bytes, offset: int, width: int) -> int:
    return int.from_bytes(data[offset:offset + width], "little")


def read_array(data: bytes, start: int) -> tuple[list[int], int]:
    count_width = data[start] - 12
    if not 1 <= count_width <= 8:
        raise FormatError(f"invalid array count type at {start}")
    count = uint_at(data, start + 1, count_width)
    width = data[start + count_width + 1] - 12
    if not (1 <= width <= 8 or width == 0 and count == 0):
        raise FormatError(f"invalid array width at {start}")
    begin = start + count_width + 2
    end = begin + count * width
    if end > len(data):
        raise FormatError(f"array extends beyond PSB at {start}")
    if not count:
        values = []
    elif width == 1:
        values = list(data[begin:end])
    elif width in (2, 4, 8):
        values = list(struct.unpack_from(f"<{count}{ {2:'H', 4:'I', 8:'Q'}[width]}", data, begin))
    else:
        values = [uint_at(data, offset, width) for offset in range(begin, end, width)]
    return values, end


def width_for(value: int) -> int:
    return max(1, (value.bit_length() + 7) // 8)


def make_array(values: list[int]) -> bytes:
    count_width = width_for(len(values))
    width = width_for(max(values, default=0))
    header = bytes([12 + count_width]) + len(values).to_bytes(count_width, "little")
    return header + bytes([12 + width]) + b"".join(value.to_bytes(width, "little") for value in values)


class Psb:
    def __init__(self, data: bytes):
        self.data = data
        (signature, self.version, flag, self.header_end, self.names_offset, self.strings_offset,
         self.string_data_offset, self.chunk_offsets, self.chunk_lengths, self.chunk_data,
         self.entries_offset) = struct.unpack_from("<4sHH8I", data)
        if signature != b"PSB\0" or self.version not in (2, 3) or flag != 0:
            raise FormatError(f"expected unprotected PSB v2/v3, got version={self.version} flag={flag}")
        if not self.names_offset <= self.entries_offset <= self.strings_offset <= self.string_data_offset <= self.chunk_offsets <= self.chunk_lengths <= self.chunk_data <= len(data):
            raise FormatError("unexpected section order")
        if self.version == 3 and uint_at(data, 40, 4) != zlib.adler32(data[8:40]):
            raise FormatError("invalid PSB v3 header checksum")
        self.names = self.read_names()
        offsets, _ = read_array(data, self.strings_offset)
        self.strings = [self.read_string(self.string_data_offset + offset) for offset in offsets]

    def read_names(self) -> list[str]:
        base, end = read_array(self.data, self.names_offset)
        parent_of, end = read_array(self.data, end)
        leaves, end = read_array(self.data, end)
        if end != self.entries_offset:
            raise FormatError("unexpected name section boundary")
        names = []
        for leaf in leaves:
            node = leaf
            encoded = bytearray()
            while node:
                parent = parent_of[node]
                encoded.append(node - base[parent])
                node = parent
                if len(encoded) > len(parent_of):
                    raise FormatError("cyclic name trie")
            names.append(bytes(reversed(encoded)).removesuffix(b"\0").decode("utf-8"))
        return names

    def read_string(self, start: int) -> str:
        end = self.data.index(b"\0", start, self.chunk_offsets)
        return self.data[start:end].decode("utf-8")

    @cached_property
    def root(self) -> dict:
        result = self.read_object(self.entries_offset)
        if not isinstance(result, dict):
            raise FormatError("expected dictionary as PSB root")
        return result

    def read_object(self, start: int):
        kind = self.data[start]
        offset = start + 1
        if 21 <= kind <= 24:
            return self.strings[uint_at(self.data, offset, kind - 20)]
        if kind == 32:
            children, base = read_array(self.data, offset)
            return [self.read_object(base + child) for child in children]
        if kind == 33:
            keys, offset = read_array(self.data, offset)
            children, base = read_array(self.data, offset)
            if len(keys) != len(children) or len(set(keys)) != len(keys):
                raise FormatError("invalid dictionary arity")
            return {self.names[key]: self.read_object(base + child) for key, child in zip(keys, children, strict=True)}
        if 13 <= kind <= 20:
            _, end = read_array(self.data, start)
        else:
            widths = {29: 0, 30: 4, 31: 8}
            if 0 <= kind <= 4:
                end = offset
            elif 5 <= kind <= 12:
                end = offset + kind - 4
            elif 25 <= kind <= 28:
                end = offset + kind - 24
            elif kind in widths:
                end = offset + widths[kind]
            else:
                raise FormatError(f"unknown object type {kind:#x} at {start}")
        return Atom(self.data[start:end])

    def rebuild(self, root: dict) -> bytes:
        name_index = {name: index for index, name in enumerate(self.names)}
        strings = []
        string_index = {}

        def encode(value) -> bytes:
            if isinstance(value, str):
                index = string_index.get(value)
                if index is None:
                    index = len(strings)
                    strings.append(value)
                    string_index[value] = index
                width = width_for(index)
                return bytes([20 + width]) + index.to_bytes(width, "little")
            if isinstance(value, Atom):
                return value.raw
            if isinstance(value, dict):
                prefix = b"\x21" + make_array([name_index[name] for name in value])
                children = value.values()
            elif isinstance(value, list):
                prefix = b"\x20"
                children = value
            else:
                raise TypeError(type(value))
            offsets = []
            serialized = bytearray()
            for child in children:
                offsets.append(len(serialized))
                serialized.extend(encode(child))
            return prefix + make_array(offsets) + serialized

        entries = encode(root)
        string_offsets = []
        string_data = bytearray()
        for string in strings:
            string_offsets.append(len(string_data))
            string_data.extend(string.encode("utf-8"))
            string_data.append(0)
        encoded_offsets = make_array(string_offsets)
        offsets_start = self.entries_offset + len(entries)
        strings_start = offsets_start + len(encoded_offsets)
        new_chunk_offsets = strings_start + len(string_data)
        delta = new_chunk_offsets - self.chunk_offsets
        header_and_names = bytearray(self.data[:self.entries_offset])
        struct.pack_into("<5I", header_and_names, 16, offsets_start, strings_start, new_chunk_offsets,
                         self.chunk_lengths + delta, self.chunk_data + delta)
        if self.version == 3:
            struct.pack_into("<I", header_and_names, 40, zlib.adler32(header_and_names[8:40]))
        return b"".join([header_and_names, entries, encoded_offsets, string_data, self.data[self.chunk_offsets:]])
