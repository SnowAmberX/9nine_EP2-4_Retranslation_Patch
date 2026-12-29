"""Generate a local one-time Steam script for developers building deltas."""

import argparse
import json
from pathlib import Path
import sys

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "script"))
from inputs import ORDER, UI, encode_utf16, read_patch, script_names


def render(part, folder):
    names = script_names(read_patch(folder, part), part) + list(UI)
    source = Path(__file__).with_name("read_originals.tjs.in").read_text(encoding="utf-8")
    source = source.replace("@@NAMES@@", json.dumps(names, separators=(",", ":")))
    return encode_utf16(source.replace("\n", "\r\n"))


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--inputs", type=Path, default=Path("inputs"))
    parser.add_argument("--out", type=Path, default=Path("export"))
    parser.add_argument("--parts", type=int, nargs="+", choices=ORDER, default=list(ORDER))
    args = parser.parse_args()
    scripts = {n: render(n, args.inputs / str(n)) for n in args.parts}
    args.out.mkdir(parents=True, exist_ok=False)
    for n, data in scripts.items():
        path = args.out / str(n) / "video" / "envscript.tjs"
        (path.parent / "original").mkdir(parents=True)
        with path.open("xb") as stream:
            stream.write(data)
        print(f"EP{n}: {path}")


if __name__ == "__main__":
    main()
