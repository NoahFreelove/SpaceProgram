#!/usr/bin/env python3
"""Cuts the static UI fonts in content/core/assets/fonts from the Inter variable font.

Dear ImGui's rasterizer reads neither variation axes nor OpenType features, so this
picks the weights the game uses, makes tabular figures the default digits, and keeps
only the scripts and symbols the interface can show. Inter is under the SIL Open Font
License 1.1 with no reserved font name; the licence ships beside the output.

Usage: make_ui_fonts.py "<Inter[opsz,wght].ttf>" <output directory>      (needs fontTools)
"""
import sys
from pathlib import Path
from fontTools.subset import Options, Subsetter
from fontTools.ttLib import TTFont
from fontTools.varLib import instancer

CUTS = {"Inter-Regular": (14, 420), "Inter-SemiBold": (14, 620), "InterDisplay-Medium": (28, 520), "InterDisplay-Light": (32, 300)}
RANGES = [(0x20, 0x17F), (0x370, 0x3FF), (0x400, 0x45F), (0x2010, 0x2027), (0x2030, 0x203A), (0x2070, 0x209F),
          (0x2190, 0x21FF), (0x2200, 0x22FF), (0x2460, 0x2473), (0x25A0, 0x25FF), (0x2713, 0x2717)]
EXTRA = [0x20AC, 0x2116, 0x2122, 0x21E7, 0x2318, 0x23CE, 0x2609]


def tabular_digits(font):
    """Glyph substitutions of the 'tnum' feature, applied to the character map."""
    gsub = font["GSUB"].table
    lookups = {i for r in gsub.FeatureList.FeatureRecord if r.FeatureTag == "tnum" for i in r.Feature.LookupListIndex}
    swaps = {}
    for index in lookups:
        for table in gsub.LookupList.Lookup[index].SubTable:
            swaps.update(getattr(table, "ExtSubTable", table).mapping)
    for table in font["cmap"].tables:
        for code in [c for c, name in table.cmap.items() if name in swaps]:
            table.cmap[code] = swaps[table.cmap[code]]


def main(source, target):
    target = Path(target)
    target.mkdir(parents=True, exist_ok=True)
    for name, (size, weight) in CUTS.items():
        font = instancer.instantiateVariableFont(TTFont(source), {"opsz": size, "wght": weight})
        tabular_digits(font)
        options = Options(layout_features=[], hinting=False, notdef_outline=True, name_IDs=["*"])
        subsetter = Subsetter(options)
        subsetter.populate(unicodes=[c for a, b in RANGES for c in range(a, b + 1)] + EXTRA)
        subsetter.subset(font)
        path = target / f"{name}.ttf"
        font.save(path)
        widths = {font["hmtx"][font.getBestCmap()[ord(d)]][0] for d in "0123456789"}
        print(f"{path}: {path.stat().st_size // 1024} KiB, {len(font.getBestCmap())} characters, digit widths {widths}")


if __name__ == "__main__":
    main(*sys.argv[1:3])
