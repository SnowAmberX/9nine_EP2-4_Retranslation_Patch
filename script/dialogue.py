from collections import defaultdict
import re

from psb import Atom, FormatError, Psb


FORMAT_CONTROL = re.compile(r"\\n|%(?:D\$[A-Za-z][A-Za-z0-9]*|p(?:-?\d+)?|fuser|d);|%[A-Za-z][A-Za-z0-9]*[ \t][^%;\r\n]*;")
UNUSED_SOURCE_ROWS = {
    "d08a.txt.scn": (425, 426, 427, 428, 430),
    "d09b.txt.scn": (219,),
    "d14.txt.scn": (370,),
}


def require(test, message):
    if not test:
        raise FormatError(message)


def plain(text):
    return FORMAT_CONTROL.sub("", text)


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


def copy_dialogue(name, src, dst, stats):
    require(isinstance(src[2], str) and isinstance(dst[2], list) and len(dst[2]) == 3,
            f"{name}: unsupported dialogue shape")
    require(voice(src) == voice(dst), f"{name}: dialogue voice mismatch")
    if voice(src):
        stats["voice_rows"] += 1
    if len(src) >= 9 and src[7] in dst[2][0][1:]:
        stats["original_text_anchors"] += 1
    # In an original monolingual record the optional override supplies the shown name.
    speaker = src[1] if isinstance(src[1], str) else src[0]
    require(isinstance(speaker, str) or isinstance(speaker, Atom) and speaker.raw == b"\x01",
            f"{name}: unsupported speaker field")
    text = src[2]
    require(len(dst[2][2]) in (2, 4), f"{name}: unsupported language record")
    language = [speaker, text]
    unformatted = plain(text)
    if len(dst[2][2]) == 4 or text != unformatted:
        language.extend((unformatted, unformatted))
    dst[2][2] = language
    stats["dialogue"] += 1
    if isinstance(speaker, str):
        stats["speakers"] += 1
    stats["format_controls"] += len(FORMAT_CONTROL.findall(text))


def options(root):
    return {(scene["label"], row["selidx"]):row for scene in root["scenes"]
            for row in scene.get("selects", []) if isinstance(row.get("text"), str)}


def copy_options(name, source, target, stats):
    src_options = options(source)
    dst_options = options(target)
    require(src_options.keys() == dst_options.keys(), f"{name}: incompatible textual option identities")
    for key, dst in dst_options.items():
        src = src_options[key]
        fields = src.keys() | dst.keys()
        require(all(src.get(field) == dst.get(field) for field in fields - {"language", "text"}),
                f"{name}: option execution fields differ")
        languages = dst.get("language")
        require(isinstance(languages, list) and len(languages) == 3 and isinstance(languages[2], dict)
                and languages[2].keys() == {"searchtext", "speechtext", "text"},
                f"{name}: unsupported option language")
        text = src["text"]
        require(isinstance(text, str), f"{name}: non-text source option")
        languages[2] = {"searchtext": plain(text), "speechtext": plain(text), "text": text}
        stats["options"] += 1


def masked(value):
    return {
        **value,
        "scenes": [
            {
                **scene,
                **({"texts":[row[:2] + [[*row[2][:2]]] + row[3:] for row in scene["texts"]]} if "texts" in scene else {}),
                **({"selects":[{**option, "language": option["language"][:2]} if "language" in option else option
                               for option in scene["selects"]]} if "selects" in scene else {}),
            }
            for scene in value["scenes"]
        ],
    }


def convert(name, source_data, template_data, stats):
    source = Psb(source_data).root
    template = Psb(template_data)
    target = template.root
    require(template.version == 3 and source["name"] == target["name"] == name.removesuffix(".scn"),
            f"{name}: invalid script identity or template version")
    canonical = masked(target)
    originals, destinations, indices = align(name, source, target)
    stats["source_dialogue"] += len(originals)
    stats["reused_dialogue"] += len(indices) - len(set(indices))
    stats["omitted_dialogue"] += len(originals) - len(set(indices))
    for (_, row), idx in zip(destinations, indices, strict=True):
        copy_dialogue(name, originals[idx][1], row, stats)
    copy_options(name, source, target, stats)
    result = template.rebuild(target)
    decoded = Psb(result)
    require(decoded.root == target, f"{name}: serialized script data differs")
    require(masked(decoded.root) == canonical, f"{name}: non-Chinese template data changed")
    require(decoded.data[decoded.chunk_offsets:] == template.data[template.chunk_offsets:],
            f"{name}: template resources changed")
    for (_, row), idx in zip(rows(decoded.root), indices, strict=True):
        src = originals[idx][1]
        speaker = src[1] if isinstance(src[1], str) else src[0]
        require(row[2][2][:2] == [speaker, src[2]], f"{name}: Chinese speaker or text changed")
    stats["scripts"] += 1
    return result
