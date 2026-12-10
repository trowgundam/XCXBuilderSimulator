#!/usr/bin/env python3
"""Project appendage metadata from the cartridge's CES files in sts.arh/ard."""

import argparse
import ctypes
import ctypes.util
import json
import struct
import subprocess
import zlib
from pathlib import Path


# Float constants loaded by main+0x1c35cc, rounded to their decimal labels.
HARDNESS = (0.1, 0.25, 0.5, 0.75, 0.85, 1, 1.15, 1.25, 1.5, 2, 2.5)


def assets(archive, names):
    library = ctypes.util.find_library("xxhash")
    if library is None:
        raise RuntimeError("The local archive projector needs libxxhash.")
    hash_path = ctypes.CDLL(library).XXH64
    hash_path.argtypes = (ctypes.c_char_p, ctypes.c_size_t, ctypes.c_uint64)
    hash_path.restype = ctypes.c_uint64
    wanted = {}
    for name in names:
        path = f"/chr/en/parts_{name}.ces".encode("ascii")
        wanted[hash_path(path, len(path), 0)] = name

    header = archive.with_suffix(".arh").read_bytes()
    magic, count, alignment, _ = struct.unpack_from("<4sIII", header)
    if magic != b"arh2" or len(header) != 16 * (1 + count) or alignment <= 0 or alignment & (alignment - 1):
        raise ValueError(f"Invalid archive header in {archive.with_suffix('.arh')}")

    offset = 0
    with archive.with_suffix(".ard").open("rb") as data:
        for key, length, unpacked_length in struct.iter_unpack("<QII", header[16:]):
            if (name := wanted.pop(key, None)) is not None:
                data.seek(offset)
                raw = data.read(length)
                if raw.startswith(b"xbc1"):
                    _, codec, unpacked, packed = struct.unpack_from("<4sIII", raw)
                    payload = raw[48:48 + packed]
                    if codec == 1:
                        raw = zlib.decompress(payload)
                    elif codec == 3:
                        raw = subprocess.check_output(["zstd", "-dcq"], input=payload)
                    else:
                        raise ValueError(f"Unexpected compression type {codec} in {name}")
                    if len(raw) != unpacked or unpacked_length not in (0, unpacked):
                        raise ValueError(f"Incorrect uncompressed length in {name}")
                yield name, raw
            offset += (length + alignment - 1) & -alignment

        if offset != data.seek(0, 2):
            raise ValueError(f"Archive file length disagrees with {archive.with_suffix('.arh')}")


def parts(raw):
    tag, width, height = struct.unpack_from("<4sII", raw)
    if tag != b"CES\0" or width < 7 or [raw[12 + col] for col in (0, 2, 3, 5)] != [0, 1, 1, 1]:
        raise ValueError("Unexpected appendage columns")
    offsets, data, strings = struct.unpack_from("<III", raw, 12 + width)

    def column(index):
        return data + struct.unpack_from("<I", raw, offsets + index * 4)[0]

    for row in range(height):
        address = strings + struct.unpack_from("<I", raw, column(0) + row * 4)[0]
        id_ = raw[address:raw.index(b"\0", address)].decode("utf-8")
        if not id_:
            continue
        hardness = raw[column(2) + row]
        percent = raw[column(3) + row]
        yield dict(id=id_, name=id_, hpPercent=percent, multiplier=HARDNESS[min(hardness, 10)],
                   skellTarget=raw[column(5) + row] == 1)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("tables", type=Path, help="Export directory containing common/RSC_EnList.json")
    parser.add_argument("archive", type=Path, help="Path to sts.arh or sts.ard")
    parser.add_argument("output", type=Path)
    args = parser.parse_args()

    rows = json.loads((args.tables / "common/RSC_EnList.json").read_bytes())["rows"]
    candidates = {row["Parts"].lower() for row in rows if row["Parts"]}
    catalog = {name: list(parts(raw)) for name, raw in assets(args.archive, candidates)}
    args.output.write_text(json.dumps(dict(sorted(catalog.items())), ensure_ascii=False, separators=(",", ":")) + "\n")
    print(f"Read {len(catalog)} of {len(candidates)} resource names, with {sum(map(len, catalog.values()))} named rows.")
    print(f"Resources without a matching entry: {', '.join(sorted(candidates - catalog.keys()))}")


if __name__ == "__main__":
    main()
