"""Build a small offline UI font; run only on the Windows build machine."""
from __future__ import annotations

import argparse
import json
import re
import shutil
from pathlib import Path


def is_han(character: str) -> bool:
    code = ord(character)
    return (
        0x3400 <= code <= 0x4DBF
        or 0x4E00 <= code <= 0x9FFF
        or 0xF900 <= code <= 0xFAFF
        or 0x20000 <= code <= 0x323AF
    )


def collect_characters(windows_root: Path) -> set[int]:
    characters = set(range(0x20, 0x7F))
    # Common UI punctuation: preserve both fullwidth and ASCII forms.
    for first, last in ((0x2000, 0x206F), (0x3000, 0x303F), (0xFF00, 0xFFEF)):
        characters.update(range(first, last + 1))
    characters.update(map(ord, "界面自检"))
    for project in ("NoCompress.App", "NoCompress.Core"):
        for source in (windows_root / "src" / project).rglob("*.cs"):
            if any(part in {"obj", "bin"} for part in source.parts):
                continue
            text = source.read_text(encoding="utf-8-sig")
            # Include literal Chinese and escaped Unicode in UI strings alike.
            text += "".join(
                chr(int(match.group(1) or match.group(2), 16))
                for match in re.finditer(r"\\u([0-9a-fA-F]{4})|\\U([0-9a-fA-F]{8})", text)
                if int(match.group(1) or match.group(2), 16) <= 0x10FFFF
            )
            characters.update(ord(character) for character in text if is_han(character))
    return characters


def rename_family(font) -> None:
    names = font["name"]
    replacements = {
        1: "NoCompress UI",
        3: "NoCompress UI Variable 1.0",
        4: "NoCompress UI",
        6: "NoCompressUI-Regular",
        16: "NoCompress UI",
        18: "NoCompress UI",
        20: "NoCompressUI",
        21: "NoCompress UI",
        25: "NoCompressUI",
    }
    # Keep copyright, authorship, trademark and license records intact. Every
    # existing language/platform family name receives the new non-reserved name.
    for record in list(names.names):
        if record.nameID in replacements:
            names.setName(replacements[record.nameID], record.nameID,
                          record.platformID, record.platEncID, record.langID)
    for name_id, value in replacements.items():
        names.setName(value, name_id, 3, 1, 0x409)
    if "fvar" in font:
        for index, instance in enumerate(font["fvar"].instances):
            label_record = names.getDebugName(instance.subfamilyNameID) or str(index)
            label = re.sub(r"[^A-Za-z0-9]", "", label_record) or str(index)
            instance.postscriptNameID = names.addName(f"NoCompressUI-{label}-{index}")


def main() -> None:
    parser = argparse.ArgumentParser()
    parser.add_argument("--windows-root", type=Path, required=True)
    parser.add_argument("--source-font", type=Path, required=True)
    parser.add_argument("--destination", type=Path, required=True)
    parser.add_argument("--license", type=Path, required=True)
    args = parser.parse_args()

    # Imports are intentionally delayed: AST/--help checks require no build tool.
    from fontTools import subset
    from fontTools.ttLib import TTFont

    codepoints = collect_characters(args.windows_root)
    args.destination.parent.mkdir(parents=True, exist_ok=True)
    pending = args.destination.with_suffix(".pending.ttf")
    try:
        with TTFont(args.source_font, recalcTimestamp=False) as font:
            original_cmap = set(font.getBestCmap())
            required_han = {code for code in codepoints if is_han(chr(code))}
            missing_han = required_han - original_cmap
            if missing_han:
                missing = ", ".join(f"U+{code:04X}" for code in sorted(missing_han))
                raise RuntimeError(f"The source font lacks required UI Chinese characters: {missing}")
            wanted = codepoints & original_cmap
            options = subset.Options()
            options.name_IDs = ["*"]
            options.name_languages = ["*"]
            options.name_legacy = True
            options.layout_features = ["*"]
            options.notdef_glyph = True
            options.notdef_outline = True
            worker = subset.Subsetter(options=options)
            worker.populate(unicodes=wanted)
            worker.subset(font)
            rename_family(font)
            font.save(pending)
        with TTFont(pending) as checked:
            actual = set(checked.getBestCmap())
            if not wanted <= actual:
                raise RuntimeError("The subset lost requested characters.")
            if "fvar" not in checked or not any(axis.axisTag == "wght" for axis in checked["fvar"].axes):
                raise RuntimeError("The variable weight axis was lost.")
            if checked["name"].getDebugName(1) != "NoCompress UI":
                raise RuntimeError("The subset family rename failed.")
            for codepoint in map(ord, "界面自检"):
                if codepoint not in actual:
                    raise RuntimeError("Chinese UI self-test glyphs are missing.")
        pending.replace(args.destination)
        shutil.copyfile(args.license, args.destination.with_name("OFL.txt"))
        print(json.dumps({
            "font": str(args.destination),
            "family": "NoCompress UI",
            "glyphCodepoints": len(wanted),
            "hanCharacters": sum(is_han(chr(code)) for code in wanted),
            "bytes": args.destination.stat().st_size,
            "variableWeight": True,
        }, ensure_ascii=False))
    finally:
        pending.unlink(missing_ok=True)


if __name__ == "__main__":
    main()
