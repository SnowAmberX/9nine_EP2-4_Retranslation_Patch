"""S9D1. Copy original spans from the player's installation, add only a fourth column."""

import hashlib
import struct
import zlib

from dialogue import require
from psb import Atom, Psb, make_array, read_array, width_for


def pack_delta(source, pieces):
    """A tuple refers to original bytes [start, end). Only bytes objects become literals."""
    body, result = bytearray(), bytearray()
    for item in pieces:
        if isinstance(item, tuple):
            start, end = item
            require(0 <= start <= end <= len(source), "invalid source span")
            if end != start:
                body.extend(struct.pack("<ii", end - start, start))
                result.extend(memoryview(source)[start:end])
        elif item:
            body.extend(struct.pack("<i", -len(item)))
            body.extend(item)
            result.extend(item)
    header = struct.pack("<4sii32s32s", b"S9D1", len(source), len(result),
                         hashlib.sha256(source).digest(), hashlib.sha256(result).digest())
    return header + body + bytes(4), bytes(result)


def script_delta(game, merged):
    data = game.data
    string_offsets, end = read_array(data, game.strings_offset)
    require(end == game.string_data_offset and game.names_offset == 44, "unsupported PSB header")
    extra = bytearray()
    indexes = {}
    key_ids = {name: i for i, name in enumerate(game.names)}

    def encode(value):
        # The only text that becomes literal data is in an appended Sakura language block.
        if isinstance(value, str):
            if value not in indexes:
                require("\0" not in value, "NUL in localization")
                indexes[value] = len(string_offsets)
                string_offsets.append(game.chunk_offsets - game.string_data_offset + len(extra))
                extra.extend(value.encode("utf-8") + b"\0")
            index = indexes[value]
            width = width_for(index)
            return bytes([20 + width]) + index.to_bytes(width, "little")
        if isinstance(value, Atom):
            require(value.raw == b"\x01", "unexpected non-null scalar")
            return value.raw
        if isinstance(value, dict):
            prefix = b"\x21" + make_array([key_ids[k] for k in value])
            value = value.values()
        else:
            require(isinstance(value, list), "invalid language block")
            prefix = b"\x20"
        items, offsets = bytearray(), []
        for child in value:
            offsets.append(len(items))
            items.extend(encode(child))
        return prefix + make_array(offsets) + items

    # Only ancestors of a changed language array need new offsets. Other child objects,
    # all original strings, dictionary keys, chunks and command streams remain COPY operations.
    changes = {}
    for j, scene in enumerate(merged["scenes"]):
        changed = {}
        for field, key in (("texts", 2), ("selects", "language")):
            rows = {}
            for k, row in enumerate(scene.get(field, [])):
                if field == "selects" and key not in row:
                    continue
                require(len(row[key]) == 4, "expected a four-column translation")
                rows[k] = {key: encode(row[key][3])}
            if rows:
                changed[field] = rows
        if changed:
            changes[j] = changed

    def rewrite(start, end, edits):
        kind = data[start]
        require(kind in (32, 33), "expected array or dictionary")
        pos = start + 1
        if kind == 33:
            keys, pos = read_array(data, pos)
            by_name = {game.names[key]: index for index, key in enumerate(keys)}
            edits = {by_name[k]: v for k, v in edits.items()}
        offsets, base = read_array(data, pos)
        require(offsets and base + max(offsets) < end, "unsupported object layout")
        if isinstance(edits, bytes):
            require(kind == 32 and len(offsets) == 3, "expected a three-column original")
            new_table = make_array(offsets + [end - base])
            return pos - start + len(new_table) + end - base + len(edits), [
                (start, pos), new_table, (base, end), edits]
        require(edits.keys() <= set(range(len(offsets))), "unknown language path")

        # Logical slots can share an object or refer to it out of physical order.
        # Derive spans from physical positions and keep untouched aliases shared.
        slots_at = {}
        for index, offset in enumerate(offsets):
            slots_at.setdefault(offset, []).append(index)
        starts = sorted(slots_at)
        length = starts[0]
        out = [(base, base + length)]
        table = [0] * len(offsets)
        for offset, next_offset in zip(starts, starts[1:] + [end - base], strict=True):
            left = base + offset
            right = base + next_offset
            original_offset = None
            for index in slots_at[offset]:
                if index in edits:
                    table[index] = length
                    size, nested = rewrite(left, right, edits[index])
                    out.extend(nested)
                    length += size
                else:
                    if original_offset is None:
                        original_offset = length
                        out.append((left, right))
                        length += right - left
                    table[index] = original_offset
        new_table = make_array(table)
        return pos - start + len(new_table) + length, [(start, pos), new_table, *out]

    size, tree = rewrite(game.entries_offset, game.strings_offset, {"scenes": changes})
    table = make_array(string_offsets)
    strings = game.entries_offset + size
    string_data = strings + len(table)
    shift = string_data - game.string_data_offset + len(extra)
    fields = struct.pack("<5I", strings, string_data, game.chunk_offsets + shift,
                         game.chunk_lengths + shift, game.chunk_data + shift)
    check = zlib.adler32(data[8:16] + fields + data[36:40])
    plan = [(0, 16), fields, (36, 40), struct.pack("<I", check), (44, game.entries_offset),
            *tree, table, (game.string_data_offset, game.chunk_offsets), bytes(extra),
            (game.chunk_offsets, len(data))]
    patch, result = pack_delta(data, plan)
    require(Psb(result).root == merged, "four-column PSB round-trip mismatch")
    return patch
