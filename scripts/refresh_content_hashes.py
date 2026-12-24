#!/usr/bin/env python3
"""Refresh Content/ContentHashes.json MD5 entries for files supplied by Content overlays.

Usage: refresh_content_hashes.py <content-root> <overlay-dir> [<overlay-dir> ...]

For every file in an overlay directory whose relative path already has an entry in
<content-root>/ContentHashes.json, the entry is replaced with the MD5 of the overlaid file
(the same uppercase hex format the game ships). New files not present in the manifest are
left untouched, except that keys are added when the file is an override of a game asset...
which is exactly the existing-key case; unknown keys are ignored on purpose so the manifest
stays a mirror of the game's asset list.
"""
import hashlib
import json
import os
import sys


def main(argv):
    if len(argv) < 3:
        print(__doc__, file=sys.stderr)
        return 2
    content_root = argv[1]
    hashes_path = os.path.join(content_root, "ContentHashes.json")
    if not os.path.isfile(hashes_path):
        print(f"refresh_content_hashes: {hashes_path} not found; skipping", file=sys.stderr)
        return 0
    with open(hashes_path, "r", encoding="utf-8") as f:
        hashes = json.load(f)
    changed = 0
    seen = set()
    for overlay in argv[2:]:
        if not os.path.isdir(overlay):
            continue
        for root, _dirs, files in os.walk(overlay):
            for name in files:
                full = os.path.join(root, name)
                rel = os.path.relpath(full, overlay).replace(os.sep, "/")
                if rel == "ContentHashes.json" or rel in seen:
                    continue
                seen.add(rel)
                # Only asset entries; keep any non-.xnb/.xwb/.xsb? The manifest lists xnb/xwb/xsb/xgs.
                if rel not in hashes:
                    continue
                h = hashlib.md5()
                with open(full, "rb") as fh:
                    for chunk in iter(lambda: fh.read(1 << 20), b""):
                        h.update(chunk)
                digest = h.hexdigest().upper()
                if hashes[rel] != digest:
                    hashes[rel] = digest
                    changed += 1
                    print(f"refresh_content_hashes: {rel} -> {digest}")
    if changed:
        tmp = hashes_path + ".tmp"
        with open(tmp, "w", encoding="utf-8", newline="") as f:
            json.dump(hashes, f, separators=(",", ":"))
        os.replace(tmp, hashes_path)
    print(f"refresh_content_hashes: {changed} hash(es) updated")
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv))
