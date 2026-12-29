"""Generate a local one-time Steam script for developers building deltas."""

import argparse
import json
from pathlib import Path
import sys

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "script"))
from import_sakura import patch_names, read_patch
from inputs import CHS_TEXT, ORDER, UI, encode_utf16, translation_names
from psb import FormatError


def source_names(part, translations, inputs):
    folder = translations / str(part)
    try:
        folder.lstat()
    except FileNotFoundError:
        source = inputs / str(part)
        try:
            return patch_names(read_patch(source, part), part)
        except FileNotFoundError as error:
            archive = source / ("update.pck" if part == 4 else "sakura.exe")
            raise FormatError(f"EP{part} 缺少自备译文：请将简中 JSON 放到 {folder}，"
                              f"或将支持的樱空原包放到 {archive}。") from error
    return translation_names(folder, part)


def render(part, translations=CHS_TEXT, inputs=Path("inputs")):
    names = source_names(part, translations, inputs) + list(UI)
    source = Path(__file__).with_name("read_originals.tjs.in").read_text(encoding="utf-8")
    source = source.replace("@@NAMES@@", json.dumps(names, separators=(",", ":")))
    return encode_utf16(source.replace("\n", "\r\n"))


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--inputs", type=Path, default=Path("inputs"), help="无简中 JSON 时查找自备樱空原包的目录")
    parser.add_argument("--out", type=Path, default=Path("export"))
    parser.add_argument("--parts", type=int, nargs="+", choices=ORDER, default=list(ORDER))
    args = parser.parse_args()
    if len(set(args.parts)) != len(args.parts):
        parser.error("--parts 不接受重复部数")
    try:
        scripts = {n: render(n, inputs=args.inputs) for n in args.parts}
    except (OSError, FormatError, UnicodeError) as error:
        parser.error(str(error))
    args.out.mkdir(parents=True, exist_ok=False)
    for n, data in scripts.items():
        path = args.out / str(n) / "video" / "envscript.tjs"
        (path.parent / "original").mkdir(parents=True)
        with path.open("xb") as stream:
            stream.write(data)
        print(f"EP{n}: {path}")


if __name__ == "__main__":
    main()
