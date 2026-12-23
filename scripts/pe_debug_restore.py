#!/usr/bin/env python3
"""Preserve PE debug directory (notably EmbeddedPortablePdb) across patching/trimming.

Cecil (WriteSymbols=false) and ILLink drop the EmbeddedPortablePdb debug directory entry.
Mods that inspect the game assembly's embedded PDB at runtime (SpaceCore.GatherLocals reads
typeof(Game1).Assembly.Location with System.Reflection.Metadata) then fail with
InvalidOperationException (Sequence contains no elements). This tool copies the debug
directory entries (CodeView, PdbChecksum, Reproducible, EmbeddedPortablePdb) from an
unmodified source PE into a rewritten target PE by appending the data in a new .dbg section.

Usage:
  pe_debug_restore.py <target.dll> <source.dll>   restore debug directory from source
  pe_debug_restore.py --check <dll>               print debug directory entries
"""

import os
import struct
import sys

EMBEDDED_PDB = 17
RICH_DEBUG_TYPES = {2, 16, 17, 19}


def align(value, alignment):
    if alignment <= 0:
        return value
    return (value + alignment - 1) & ~(alignment - 1)


def parse_pe(data):
    if len(data) < 0x40 or data[:2] != b"MZ":
        raise ValueError("not a PE file (missing MZ)")
    pe = struct.unpack_from("<I", data, 0x3C)[0]
    if data[pe:pe + 4] != b"PE\0\0":
        raise ValueError("not a PE file (missing PE signature)")
    coff = pe + 4
    nsec = struct.unpack_from("<H", data, coff + 2)[0]
    optsz = struct.unpack_from("<H", data, coff + 16)[0]
    opt = coff + 20
    magic = struct.unpack_from("<H", data, opt)[0]
    if magic not in (0x10B, 0x20B):
        raise ValueError(f"unsupported optional header magic {magic:#x}")
    dd_off = opt + (96 if magic == 0x10B else 112)
    num_dd = struct.unpack_from("<I", data, opt + (92 if magic == 0x10B else 108))[0]
    sec_align = struct.unpack_from("<I", data, opt + 32)[0]
    file_align = struct.unpack_from("<I", data, opt + 36)[0]
    size_image = struct.unpack_from("<I", data, opt + 56)[0]
    size_headers = struct.unpack_from("<I", data, opt + 60)[0]
    secs = []
    so = opt + optsz
    for i in range(nsec):
        o = so + i * 40
        name = data[o:o + 8].rstrip(b"\0").decode("latin1")
        vsz, va, rsz, rp = struct.unpack_from("<IIII", data, o + 8)
        secs.append({"off": o, "name": name, "vsz": vsz, "va": va, "rsz": rsz, "rp": rp})
    return {
        "pe": pe, "coff": coff, "nsec": nsec, "optsz": optsz, "opt": opt, "magic": magic,
        "dd_off": dd_off, "num_dd": num_dd, "sec_align": sec_align or 0x1000,
        "file_align": file_align or 0x200, "size_image": size_image, "size_headers": size_headers,
        "secs": secs,
    }


def rva_to_off(parsed, rva):
    for sec in parsed["secs"]:
        span = max(sec["vsz"], sec["rsz"])
        if sec["va"] <= rva < sec["va"] + span:
            delta = rva - sec["va"]
            if delta < sec["rsz"]:
                return sec["rp"] + delta
    return None


def read_debug_entries(data, parsed=None):
    parsed = parsed or parse_pe(data)
    if parsed["num_dd"] <= 6:
        return []
    dbg_rva, dbg_size = struct.unpack_from("<II", data, parsed["dd_off"] + 6 * 8)
    if dbg_rva == 0 or dbg_size < 28:
        return []
    off = rva_to_off(parsed, dbg_rva)
    if off is None:
        return []
    entries = []
    for i in range(dbg_size // 28):
        o = off + i * 28
        if o + 28 > len(data):
            break
        chars, ts, major, minor, typ, size, addr, ptr = struct.unpack_from("<IIHHIIII", data, o)
        blob = b""
        if size and ptr and ptr + size <= len(data):
            blob = data[ptr:ptr + size]
        entries.append({
            "characteristics": chars, "timestamp": ts, "major": major, "minor": minor,
            "type": typ, "size": size, "addr": addr, "ptr": ptr, "data": blob,
        })
    return entries


def has_embedded_pdb(path):
    try:
        data = open(path, "rb").read()
        entries = read_debug_entries(data)
        return any(e["type"] == EMBEDDED_PDB and e["data"][:4] == b"MPDB" and len(e["data"]) > 8 for e in entries)
    except Exception:
        return False


def restore(target_path, source_path):
    source_data = open(source_path, "rb").read()
    source_entries = read_debug_entries(source_data)
    embedded = [e for e in source_entries if e["type"] == EMBEDDED_PDB and e["data"][:4] == b"MPDB"]
    if not embedded:
        return "source has no embedded portable PDB; nothing to do"
    kept = [e for e in source_entries if e["type"] in RICH_DEBUG_TYPES and (e["size"] == 0 or e["data"])]
    if not kept:
        return "source has no usable debug entries; nothing to do"

    data = bytearray(open(target_path, "rb").read())
    parsed = parse_pe(data)
    target_entries = read_debug_entries(data, parsed)
    if any(e["type"] == EMBEDDED_PDB and e["data"][:4] == b"MPDB" and len(e["data"]) > 8 for e in target_entries):
        return "target already has embedded portable PDB; skipped"

    file_align = parsed["file_align"]
    sec_align = parsed["sec_align"]
    header_table_end = parsed["opt"] + parsed["optsz"] + parsed["nsec"] * 40
    raw_sections = [s for s in parsed["secs"] if s["rsz"] > 0]
    first_raw = min((s["rp"] for s in raw_sections), default=parsed["size_headers"])
    # Make room for one more 40-byte section header if the header area is full.
    if header_table_end + 40 > first_raw:
        delta = file_align
        insert_at = first_raw
        data[insert_at:insert_at] = b"\0" * delta
        for sec in parsed["secs"]:
            if sec["rsz"] > 0:
                struct.pack_into("<I", data, sec["off"] + 20, sec["rp"] + delta)
        # Certificate table (data directory 4) and bound import (11) are file offsets.
        for idx in (4, 11):
            if parsed["num_dd"] > idx:
                val = struct.unpack_from("<I", data, parsed["dd_off"] + idx * 8 + 4)[0]
                if val:
                    struct.pack_into("<I", data, parsed["dd_off"] + idx * 8 + 4, val + delta)
        size_headers = parsed["size_headers"] + delta
        struct.pack_into("<I", data, parsed["opt"] + 60, size_headers)
    else:
        size_headers = parsed["size_headers"]

    # Layout the new section: debug directory table first, then each entry's blob (4-byte aligned).
    table_size = 28 * len(kept)
    blobs = bytearray()
    blob_offsets = []
    for entry in kept:
        while (table_size + len(blobs)) % 4:
            blobs.append(0)
        blob_offsets.append(table_size + len(blobs))
        blobs.extend(entry["data"] if entry["size"] else b"")
    section_body = bytearray(table_size) + blobs
    raw_size = align(len(section_body), file_align)

    last_va_end = max((s["va"] + max(s["vsz"], s["rsz"]) for s in parsed["secs"]), default=sec_align)
    new_va = align(last_va_end, sec_align)
    new_rp = align(len(data), file_align)
    data.extend(b"\0" * (new_rp - len(data)))

    for i, entry in enumerate(kept):
        o = i * 28
        has_blob = entry["size"] > 0 and len(entry["data"]) == entry["size"]
        addr = new_va + blob_offsets[i] if has_blob else 0
        ptr = new_rp + blob_offsets[i] if has_blob else 0
        struct.pack_into("<IIHHIIII", section_body, o,
                         entry["characteristics"], entry["timestamp"], entry["major"], entry["minor"],
                         entry["type"], entry["size"], addr, ptr)
    section_body.extend(b"\0" * (raw_size - len(section_body)))
    data.extend(section_body)

    new_sec_index = parsed["nsec"]
    sec_off = parsed["opt"] + parsed["optsz"] + new_sec_index * 40
    data[sec_off:sec_off + 8] = b".dbg\0\0\0\0"
    struct.pack_into("<IIII", data, sec_off + 8, len(section_body) - (raw_size - align(len(section_body), file_align)) if False else max(1, len(section_body)), new_va, raw_size, new_rp)
    struct.pack_into("<I", data, sec_off + 36, 0x40000040)  # IMAGE_SCN_CNT_INITIALIZED_DATA | MEM_READ
    struct.pack_into("<H", data, parsed["coff"] + 2, parsed["nsec"] + 1)

    # Debug data directory (index 6) -> new table.
    struct.pack_into("<II", data, parsed["dd_off"] + 6 * 8, new_va, table_size)
    if parsed["num_dd"] <= 6:
        struct.pack_into("<I", data, parsed["opt"] + (92 if parsed["magic"] == 0x10B else 108), 7)
    size_image = max(parsed["size_image"], align(new_va + raw_size, sec_align))
    struct.pack_into("<I", data, parsed["opt"] + 56, size_image)

    tmp = target_path + ".dbgrestore.tmp"
    with open(tmp, "wb") as fh:
        fh.write(data)
    os.replace(tmp, target_path)
    return f"restored {len(kept)} debug entr{'y' if len(kept) == 1 else 'ies'} (embedded PDB {len(embedded[0]['data'])} B) into new .dbg section at RVA {new_va:#x}"


def main():
    args = sys.argv[1:]
    if not args:
        sys.stderr.write(__doc__)
        return 2
    if args[0] == "--check":
        for path in args[1:]:
            data = open(path, "rb").read()
            parsed = parse_pe(data)
            entries = read_debug_entries(data, parsed)
            print(f"{path}: nsec={parsed['nsec']} header_end={parsed['opt'] + parsed['optsz'] + parsed['nsec'] * 40} "
                  f"entries={[(e['type'], e['size']) for e in entries]}")
        return 0
    if len(args) != 2:
        sys.stderr.write(__doc__)
        return 2
    target, source = args
    try:
        print(f"{os.path.basename(target)}: {restore(target, source)}")
        return 0
    except Exception as exc:  # noqa: BLE001
        sys.stderr.write(f"pe_debug_restore failed for {target}: {exc}\n")
        return 1


if __name__ == "__main__":
    raise SystemExit(main())
