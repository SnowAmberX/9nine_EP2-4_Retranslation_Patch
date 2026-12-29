"""Create local, per-episode scripts without opening Steam or touching the game folders."""

import argparse
import hashlib
import json
from pathlib import Path


# Hash an ordered list of basenames, one LF after each filename. The row IDs
# exported by the engine use the index in this list, not a scenario filename.
ORDER = {
    2: (36, "e3afd62a2cfbcda16d33344243f3a1aa63bfd84ad3177026ecf39229c79ecd5e"),
    3: (48, "941930e9a1fcfbc01a98db7820356cb9135dc72ba550af0583a9cc0969e3d889"),
    4: (52, "64227a802ae00821e31b02dc7682d38ea5d6f63121cb66e9997170883deb9f38"),
}


def render(part, template_dir):
    names = sorted(p.name for p in template_dir.glob("*.txt.scn") if p.is_file())
    count, expected = ORDER[part]
    digest = hashlib.sha256(("\n".join(names) + "\n").encode()).hexdigest()
    if len(names) != count or digest != expected:
        raise ValueError(f"EP{part}: unexpected scenario list in {template_dir} (expected {count} files)")
    source = Path(__file__).with_name("read_traditional.tjs.in").read_text(encoding="utf-8")
    array = json.dumps(names, separators=(",", ":"))
    source = source.replace("@@NAMES@@", array).replace("@@PART@@", str(part))
    return b"\xff\xfe" + source.replace("\n", "\r\n").encode("utf-16-le")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--inputs", type=Path, default=Path("inputs"))
    parser.add_argument("--out", type=Path, default=Path("export"))
    parser.add_argument("--parts", type=int, nargs="+", choices=ORDER, default=list(ORDER))
    args = parser.parse_args()
    scripts = {n: render(n, args.inputs / str(n) / "template" / "scn") for n in args.parts}
    args.out.mkdir(parents=True, exist_ok=False)
    for n, data in scripts.items():
        path = args.out / str(n) / "video" / "envscript.tjs"
        path.parent.mkdir(parents=True)
        with path.open("xb") as stream:
            stream.write(data)
        print(f"EP{n}: {path}")


if __name__ == "__main__":
    main()
