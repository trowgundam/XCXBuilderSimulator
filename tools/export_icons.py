#!/usr/bin/env python3
"""Convert local XCX DE icon atlases and index sprites used by the web UI."""

import argparse
import json
import subprocess
from pathlib import Path
from tempfile import TemporaryDirectory

from PIL import Image

GRIDS = {
    "icon_arts_inner": (88, 88),
    "icon_arts_doll": (88, 88),
    "icon_skill": (80, 80),
    "icon_class": (104, 104),
    "icon_buff": (48, 48),
    "icon_equipposition": (60, 60),
}


def export_icons(decoder, archives, tables, output):
    def rows(name):
        return json.loads((tables / f"{name}.json").read_text())["rows"]

    icons = {row["$id"]: row for row in rows("MNU_IconList")}
    atlases = {}
    sprites = {}
    output.mkdir(parents=True, exist_ok=True)

    with TemporaryDirectory(dir=output.parent) as folder:
        scratch = Path(folder)
        converted = scratch / "atlases"
        converted.mkdir()
        for archive in sorted(archives.glob("icon_*.wilay")):
            subprocess.run([decoder, archive, scratch], check=True)
            with Image.open(scratch / f"{archive.stem}.0.dds") as texture:
                rgba = texture.convert("RGBA")
                rgba.save(converted / f"{archive.stem}.png", optimize=True)
                if archive.stem in GRIDS:
                    atlases[archive.stem] = rgba.getchannel("A")

        def add(key, atlas, index):
            mask = atlases[atlas]
            width, height = GRIDS[atlas]
            columns, rows_count = mask.width // width, mask.height // height
            if mask.width % width or mask.height % height or not 0 <= index < columns * rows_count:
                raise ValueError(f"Invalid grid or icon index for {atlas}: {index}")
            row, column = divmod(index, columns)
            if mask.crop((column * width, row * height, (column + 1) * width, (row + 1) * height)).getbbox():
                x = 100 * column / max(columns - 1, 1)
                y = 100 * row / max(rows_count - 1, 1)
                sprites[key] = (f"background-image:url('game-icons/atlases/{atlas}.png');"
                                f"background-size:{100 * columns}% {100 * rows_count}%;"
                                f"background-position:{x:.8f}% {y:.8f}%")

        for table, prefix, texture, atlas, original_count in (
            ("BTL_ArtsList", "ga", 25, "icon_arts_inner", 144),
            ("BTL_DlArtsList", "sa", 26, "icon_arts_doll", 100),
        ):
            for row in rows(table):
                icon = icons.get(row["UI"])
                if not icon or row["Flag(IgnoreIcon)"]:
                    continue
                if icon["texID"] == texture:
                    add(f"art:{prefix}:{row['$id']}", atlas, icon["no"] - 1)
                elif icon["texID"] == 0 and icon["index"] > original_count:
                    add(f"art:{prefix}:{row['$id']}", atlas, icon["index"] - 1)

        for table, prefix, texture, atlas in (
            ("BTL_SkillClass", "skill", 32, "icon_skill"),
            ("CHR_ClassInfo", "class", 29, "icon_class"),
        ):
            for row in rows(table):
                icon = icons.get(row["UI"])
                if icon and icon["texID"] == texture:
                    add(f"{prefix}:{row['$id']}", atlas, icon["no"] - 1)

        for row in rows("BTL_BuffList"):
            icon = icons.get(row["UI"])
            if icon and icon["texID"] in (3, 4, 5, 6):
                add(f"status:{row['$id']}", "icon_buff", icon["index"])

        for index, slot in enumerate(("Melee", "Ranged", "Head", "Torso", "RightArm", "LeftArm", "Legs")):
            add(f"gear:{slot}", "icon_equipposition", index)

        manifest = scratch / "sprites.json"
        manifest.write_text(json.dumps(sprites, separators=(",", ":")) + "\n")
        (output / "atlases").mkdir(exist_ok=True)
        for atlas in converted.glob("*.png"):
            atlas.replace(output / "atlases" / atlas.name)
        manifest.replace(output / manifest.name)
        print(f"Exported {len(list((output / 'atlases').glob('*.png')))} atlases and {len(sprites)} sprite mappings")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("decoder", type=Path, help="Path to the xc3_tex executable.")
    parser.add_argument("archives", type=Path, help="Folder containing extracted .wilay icon archives.")
    parser.add_argument("tables", type=Path, help="Folder containing the named common BDAT tables.")
    parser.add_argument("output", type=Path, help="Destination for the local web icon pack.")
    args = parser.parse_args()
    export_icons(args.decoder.resolve(), args.archives, args.tables, args.output)


if __name__ == "__main__":
    main()
