#!/usr/bin/env python3
"""Project labels and Art mechanic summaries from an English 2.0.0 BDAT export."""

import argparse
import json
from pathlib import Path

from describe_effects import art_mechanics

OUTPUT = Path(__file__).with_name("english_catalog.json")
ART_TABLES = ("BTL_ArtsList", "BTL_DlArtsList")


def project_english(root):
    def rows(folder, name):
        return json.loads((root / folder / f"{name}.json").read_text())["rows"]

    def labels(name):
        return {r["$id"]: r["name"].strip() for r in rows("common_ms", f"{name}_ms")}

    projection = {"statuses": labels("BTL_BuffList")}
    for table in ART_TABLES:
        text = labels(table)
        data = rows("common", table)

        def select(field):
            return {key: text[key] for key in sorted({r[field] for r in data}) if text.get(key)}

        projection[table] = {
            "names": select("Name"),
            "targets": select("RangeCaption"),
            "descriptions": {key: art_mechanics(value) for key, value in select("Caption").items()},
        }
    return projection


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("tables", type=Path, help="Export root containing common and common_ms folders.")
    parser.add_argument("--output", type=Path, default=OUTPUT)
    args = parser.parse_args()
    args.output.write_text(json.dumps(project_english(args.tables), indent=2, ensure_ascii=False) + "\n")


if __name__ == "__main__":
    main()
