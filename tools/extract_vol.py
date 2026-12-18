"""Extract uncompressed Darkstar PVOL archives into a NEW directory.

Format reference (read 2026-12-01):
https://github.com/open-siege/siege-studio/blob/master/siege-modules/content/siege-content-3space/src/darkstar_resource.cpp
This implementation supports PVOL only; it rejects compressed entries rather
than pretending they are decoded. It never executes extracted content.
"""
import argparse
import hashlib
import json
import re
import struct
from pathlib import Path, PurePosixPath


def sha256(data):
    return hashlib.sha256(data).hexdigest()


def parse_pvol(data):
    def span(offset, size):
        if offset < 0 or size < 0 or offset + size > len(data):
            raise ValueError(f"Out-of-bounds range {offset}+{size}")
        return data[offset:offset + size]

    if span(0, 4) != b"PVOL":
        raise ValueError("Only Darkstar PVOL is supported")
    footer = struct.unpack("<I", span(4, 4))[0]
    if footer < 8 or span(footer, 4) != b"vols":
        raise ValueError("Invalid string table")
    names_size = struct.unpack("<I", span(footer + 4, 4))[0]
    names_bytes = span(footer + 8, names_size)
    if not names_bytes or not names_bytes.endswith(b"\0"):
        raise ValueError("Missing filename terminator")
    names = [n.decode("ascii") for n in names_bytes[:-1].split(b"\0")]
    index_at = footer + 8 + names_size + names_size % 2
    if span(index_at, 4) != b"voli":
        raise ValueError("Invalid file index")
    index_size = struct.unpack("<I", span(index_at + 4, 4))[0]
    if index_size != len(names) * 17:
        raise ValueError("Index length does not match filename count")
    span(index_at + 8, index_size)
    if index_at + 8 + index_size != len(data):
        raise ValueError("Unexpected trailing data")
    entries, used_names, ranges = [], set(), []
    reserved = re.compile(r"^(CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])(?:\.|$)", re.I)
    for ordinal, name in enumerate(names):
        normalized = name.replace("\\", "/")
        parts = normalized.split("/")
        if (not normalized or PurePosixPath(normalized).is_absolute()
                or any(p in ("", ".", "..") or p.endswith((" ", "."))
                       or reserved.match(p) or any(c in '<>:"|?*' or ord(c) < 32 for c in p)
                       for p in parts)):
            raise ValueError(f"Unsafe archive filename: {name!r}")
        key = normalized.casefold()
        if key in used_names or key == "_manifest.json":
            raise ValueError(f"Duplicate/reserved filename: {name!r}")
        used_names.add(key)
        index_offset = index_at + 8 + ordinal * 17
        file_id, name_field, offset, size, compression = struct.unpack("<IIIIB", span(index_offset, 17))
        if compression != 0:
            raise ValueError(f"Unsupported compression {compression}: {name}")
        if offset < 8 or offset + 8 + size > footer:
            raise ValueError(f"Payload outside data region: {name}")
        if span(offset, 4) != b"VBLK":
            raise ValueError(f"Missing VBLK: {name}")
        block_size = int.from_bytes(span(offset + 4, 3), "little")
        if block_size != size:
            raise ValueError(f"Index/block size mismatch: {name}")
        payload = span(offset + 8, size)
        ranges.append((offset, offset + 8 + size))
        entries.append(dict(name=normalized, ordinal=ordinal, index_offset=index_offset,
                            file_id=file_id, name_field=name_field, block_offset=offset,
                            block_flag=data[offset + 7], data_offset=offset + 8,
                            size=size, compression=compression, sha256=sha256(payload)))
    for left, right in zip(sorted(ranges), sorted(ranges)[1:]):
        if left[1] > right[0]:
            raise ValueError("Overlapping file blocks")
    return entries


def extract(source, destination):
    source = Path(source).resolve(strict=True)
    destination = Path(destination).absolute()
    if destination.exists() or destination.is_symlink():
        raise FileExistsError(f"Output directory must not exist: {destination}")
    data = source.read_bytes()
    entries = parse_pvol(data)  # Validate the entire archive before writing.
    # Block file/directory conflicts, including case-insensitive Windows conflicts.
    file_names = {e["name"].casefold() for e in entries}
    for entry in entries:
        for parent in PurePosixPath(entry["name"]).parents:
            if str(parent).casefold() in file_names:
                raise ValueError("Conflicting archive file and directory names")
    destination.mkdir(parents=True, exist_ok=False)
    root = destination.resolve(strict=True)
    for entry in entries:
        target = root.joinpath(*entry["name"].split("/"))
        if not target.resolve().is_relative_to(root):
            raise ValueError("Output path escaped extraction directory")
        target.parent.mkdir(parents=True, exist_ok=True)
        payload = data[entry["data_offset"]:entry["data_offset"] + entry["size"]]
        with target.open("xb") as output:
            output.write(payload)
        if sha256(target.read_bytes()) != entry["sha256"]:
            raise OSError(f"Post-write hash mismatch: {target}")
    manifest = dict(format="Darkstar PVOL", source=str(source), source_size=len(data),
                    source_sha256=sha256(data), file_count=len(entries), entries=entries)
    with (root / "_manifest.json").open("x", encoding="utf-8") as output:
        json.dump(manifest, output, indent=2)
        output.write("\n")
    return manifest


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("source", type=Path)
    parser.add_argument("destination", type=Path)
    args = parser.parse_args()
    manifest = extract(args.source, args.destination)
    print(f"Extracted and verified {manifest['file_count']} files; source SHA256 {manifest['source_sha256']}")
