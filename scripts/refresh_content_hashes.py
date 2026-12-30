#!/usr/bin/env python3
"""Refresh Content/ContentHashes.json MD5 entries for files supplied by Content overlays.

Usage: refresh_content_hashes.py <content-root> [--sync-all] [<overlay-dir> ...]

For every file in an overlay directory whose relative path already has an entry in
<content-root>/ContentHashes.json, the entry is replaced with the MD5 of the overlaid file
(the same uppercase hex format the game ships). Overlays are applied in the order given, so
a later overlay wins over an earlier one for the same relative path (matching the copy order
used by the stage scripts). New files not present in the manifest are left untouched.

With --sync-all, every manifest key that exists in <content-root> is re-hashed, so files
rewritten in place (for example by --lz4-xnb transcoding) get their final MD5.
"""
import hashlib
import json
import os
import sys


def _md5_upper(path):
    h = hashlib.md5()
    with open(path, "rb") as fh:
        for chunk in iter(lambda: fh.read(1 << 20), b""):
            h.update(chunk)
    return h.hexdigest().upper()


def main(argv):
    if len(argv) < 2:
        print(__doc__, file=sys.stderr)
        return 2
    content_root = argv[1]
    sync_all = False
    overlays = []
    for arg in argv[2:]:
        if arg == "--sync-all":
            sync_all = True
        elif arg.startswith("--"):
            print(f"refresh_content_hashes: unknown option {arg}", file=sys.stderr)
            return 2
        else:
            overlays.append(arg)
    if not overlays and not sync_all:
        print(__doc__, file=sys.stderr)
        return 2
    hashes_path = os.path.join(content_root, "ContentHashes.json")
    if not os.path.isfile(hashes_path):
        print(f"refresh_content_hashes: {hashes_path} not found; skipping", file=sys.stderr)
        return 0
    with open(hashes_path, "r", encoding="utf-8") as f:
        hashes = json.load(f)
    updates = {}
    # Keep going on duplicate keys: the last overlay is the one left on disk.
    for overlay in overlays:
        if not os.path.isdir(overlay):
            continue
        for root, _dirs, files in os.walk(overlay):
            for name in files:
                full = os.path.join(root, name)
                rel = os.path.relpath(full, overlay).replace(os.sep, "/")
                if rel == "ContentHashes.json":
                    continue
                # Only asset entries; keep any non-.xnb/.xwb/.xsb? The manifest lists xnb/xwb/xsb/xgs.
                if rel not in hashes:
                    continue
                updates[rel] = _md5_upper(full)
    if sync_all:
        for rel in list(hashes.keys()):
            if rel == "ContentHashes.json":
                continue
            full = os.path.join(content_root, rel.replace("/", os.sep))
            if os.path.isfile(full):
                updates[rel] = _md5_upper(full)
    changed = 0
    for rel, digest in updates.items():
        if rel in hashes and hashes[rel] != digest:
            hashes[rel] = digest
            changed += 1
            print(f"refresh_content_hashes: {rel} -> {digest}")
    if changed:
        tmp = hashes_path + ".tmp-" + str(os.getpid())
        temp_promoted = False
        try:
            with open(tmp, "w", encoding="utf-8", newline="") as f:
                json.dump(hashes, f, separators=(",", ":"), ensure_ascii=False)
            os.replace(tmp, hashes_path)
            temp_promoted = True
        finally:
            if not temp_promoted and os.path.exists(tmp):
                try:
                    os.remove(tmp)
                except OSError:
                    pass
    print(f"refresh_content_hashes: {changed} hash(es) updated")
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv))
