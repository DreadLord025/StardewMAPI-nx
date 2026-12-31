#!/usr/bin/env python3
"""SMAPI-parity mod discovery and mod-DLL collection shared by stage scripts.

SMAPI's ModScanner (SMAPI.Toolkit/Framework/ModScanning/ModScanner.cs) treats a folder as a
*search folder* only when it is the mod root or when it has relevant subfolders and no relevant
top-level files. Once a folder has relevant files (a manifest.json, content.json, ...) it is
treated as a mod folder and its subfolders are mod content, never separate mods. A stray mod
folder nested inside another mod (e.g. a DLL with [HarmonyPatch] under a ContentPatcher pack)
is therefore not loaded by SMAPI on PC, must not be patched offline, and must not be added to
the baked catalog.

This module mirrors that rule so stage_patch / stage_bake agree with the C# ModDiscovery and
with real SMAPI. Run directly to print NUL-separated DLL paths of discovered assembly mods
(entry DLL + any DLL shipped inside that mod folder, skipping nested mod folders and loose
files directly under the mods root).
"""

import json
import os
import re
import sys

# SMAPI ModScanner.IgnoreFileExtensions + IgnoreFilesystemNames (extension/name-level relevance).
IGNORED_FILE_EXTENSIONS = {
    ".doc", ".docx", ".md", ".rtf", ".txt",
    ".bmp", ".gif", ".ico", ".jpeg", ".jpg", ".png", ".psd", ".tif", ".xcf",
    ".rar", ".zip", ".7z", ".tar", ".gz", ".backup", ".bak", ".old", ".url", ".lnk",
}
IGNORED_NAME_RE = re.compile(
    r"^(?:__folder_managed_by_vortex|\._.*|\.DS_Store|__MACOSX|mcs|desktop\.ini|Thumbs\.db)$",
    re.IGNORECASE,
)


def _is_relevant_file(name):
    if name.startswith(".") or IGNORED_NAME_RE.match(name):
        return False
    return os.path.splitext(name)[1].lower() not in IGNORED_FILE_EXTENSIONS


def _is_relevant_dir(name):
    return not name.startswith(".") and not IGNORED_NAME_RE.match(name)


def _split_relevant(directory):
    files, subdirs = [], []
    try:
        entries = os.listdir(directory)
    except OSError:
        return files, subdirs
    for name in sorted(entries):
        path = os.path.join(directory, name)
        if os.path.isdir(path):
            if _is_relevant_dir(name):
                subdirs.append((name, path))
        elif _is_relevant_file(name):
            files.append((name, path))
    return files, subdirs


def discover_mod_manifests(mods_dir):
    """Return [(mod_dir, manifest_path)] using SMAPI's search-folder rule.

    A root that itself contains manifest.json is a single mod folder (same as C#
    ModDiscovery): return it as the one mod instead of treating its assets/i18n
    subfolders as search folders.
    """
    found = []
    if not os.path.isdir(mods_dir):
        return found

    root_files, _ = _split_relevant(mods_dir)
    root_manifest = next((path for name, path in root_files if name.lower() == "manifest.json"), None)
    if root_manifest is not None:
        return [(mods_dir, root_manifest)]

    root_real = os.path.realpath(mods_dir)
    visited = {os.path.normcase(root_real)}

    def scan(directory, is_root, depth=0):
        if depth > 64:
            return
        if not is_root and os.path.basename(os.path.normpath(directory)).startswith("."):
            return
        files, subdirs = _split_relevant(directory)
        if is_root or (subdirs and not files):
            for _, sub in sorted(subdirs, key=lambda item: (item[0].lower(), item[0])):
                real = os.path.realpath(sub)
                key = os.path.normcase(real)
                # Skip directory symlink loops and links that escape the mods root.
                if key in visited or not _inside(real, root_real):
                    continue
                visited.add(key)
                scan(sub, False, depth + 1)
            return
        # Mod folder (has relevant files or no subfolders): stop descending, record manifest if present.
        manifest = next((path for name, path in files if name.lower() == "manifest.json"), None)
        if manifest is not None:
            found.append((directory, manifest))

    scan(mods_dir, True)
    found.sort(key=lambda item: os.path.normcase(item[1]).replace("\\", "/"))
    return found


def _strip_json_noise(text):
    """Strip // and /* */ comments and trailing commas (SMAPI reads manifests with Newtonsoft.Json)."""
    out = []
    i, n = 0, len(text)
    in_str = False
    while i < n:
        ch = text[i]
        if in_str:
            out.append(ch)
            if ch == "\\" and i + 1 < n:
                out.append(text[i + 1])
                i += 2
                continue
            if ch == '"':
                in_str = False
            i += 1
            continue
        if ch == '"':
            in_str = True
            out.append(ch)
            i += 1
            continue
        if ch == "/" and i + 1 < n and text[i + 1] == "/":
            j = text.find("\n", i)
            i = n if j < 0 else j
            continue
        if ch == "/" and i + 1 < n and text[i + 1] == "*":
            j = text.find("*/", i + 2)
            i = n if j < 0 else j + 2
            continue
        out.append(ch)
        i += 1
    cleaned = "".join(out)
    res = []
    i, n = 0, len(cleaned)
    in_str = False
    while i < n:
        ch = cleaned[i]
        if in_str:
            res.append(ch)
            if ch == "\\" and i + 1 < n:
                res.append(cleaned[i + 1])
                i += 2
                continue
            if ch == '"':
                in_str = False
            i += 1
            continue
        if ch == '"':
            in_str = True
            res.append(ch)
            i += 1
            continue
        if ch == ",":
            j = i + 1
            while j < n and cleaned[j] in " \t\r\n":
                j += 1
            if j < n and cleaned[j] in "}]":
                i += 1
                continue
        res.append(ch)
        i += 1
    return "".join(res)


def read_manifest_fields(manifest_path):
    try:
        with open(manifest_path, "r", encoding="utf-8-sig") as handle:
            raw = handle.read()
        try:
            data = json.loads(raw)
        except ValueError:
            data = json.loads(_strip_json_noise(raw))
        if isinstance(data, dict):
            return {str(key).lower(): value for key, value in data.items()}
    except Exception:  # noqa: BLE001
        pass
    return {}


# Pipeline-supplied framework libraries and .NET runtime/BCL assemblies must never be treated
# as mod DLLs even when a mod bundles a copy (keeps SDK assemblies authoritative for AOT/patches).
FRAMEWORK_DLL_NAMES = {
    "0harmony.dll", "stardewmoddingapi.dll", "smapi.toolkit.dll", "smapi.toolkit.coreinterfaces.dll",
    "newtonsoft.json.dll", "newtonsoft.json.bson.dll", "mono.cecil.dll", "mono.cecil.pdb.dll",
    "mono.cecil.mdb.dll", "mono.cecil.rocks.dll", "monomod.runtimedetour.dll", "monomod.utils.dll",
    "monomod.ilhelpers.dll", "monomod.backports.dll", "monomod.common.dll", "skiasharp.dll",
    "bakedmods.dll", "netstandard.dll", "mscorlib.dll", "tmxtile.dll", "pathoschild.http.client.dll",
    "markdig.dll", "system.net.http.formatting.dll", "htmlagilitypack.dll", "pintail.dll",
    "vdfconverter.dll",
}


def is_runtime_dll(name):
    lower = name.lower()
    if lower in FRAMEWORK_DLL_NAMES:
        return True
    if lower.startswith(("api-ms-win-", "ext-ms-win-", "msvcp", "vcruntime", "concrt")):
        return True
    if lower in ("hostfxr.dll", "hostpolicy.dll", "coreclr.dll", "clrjit.dll", "clretwrc.dll", "mscorrc.dll",
                 "msquic.dll", "dbgshim.dll", "windowsbase.dll", "presentationcore.dll",
                 "presentationframework.dll", "windowsformsintegration.dll", "microsoft.csharp.dll"):
        return True
    if lower.startswith(("mscordaccore", "mscordbi", "microsoft.visualbasic", "microsoft.win32.", "microsoft.diasymreader.native.")):
        return True
    if lower.startswith(("system.data.hashfunction.", "microsoft.extensions.")):
        return False
    if lower.startswith(("system.", "microsoft.")):
        return True
    return False


def _norm(path):
    return os.path.normcase(os.path.normpath(path))


def _inside(child, parent):
    child_key, parent_key = _norm(child), _norm(parent)
    if child_key == parent_key:
        return True
    sep = "/" if "/" in parent_key and "\\" not in parent_key else os.sep
    return child_key.startswith(parent_key.rstrip("/\\") + sep)


def collect_mod_dlls(mods_dir):
    """Return DLL paths that belong to SMAPI-discovered assembly mods (not content packs, not loose)."""
    dlls = []
    seen = set()
    discovered_dirs = [mod_dir for mod_dir, _ in discover_mod_manifests(mods_dir)]
    for mod_dir, manifest_path in discover_mod_manifests(mods_dir):
        fields = read_manifest_fields(manifest_path)
        entry = fields.get("entrydll")
        entry = entry.strip() if isinstance(entry, str) else ""
        content_pack_for = fields.get("contentpackfor")
        if not entry:
            # Content pack (or invalid manifest): SMAPI loads no code from its folder, including any
            # nested stray mod directories.
            continue
        if isinstance(content_pack_for, dict) and content_pack_for:
            continue
        raw_entry = entry.replace("\\", "/")
        candidate = os.path.join(mod_dir, raw_entry)
        if os.path.isabs(entry) or raw_entry.startswith("/") or not _inside(candidate, mod_dir):
            continue
        candidates = [candidate] if os.path.isfile(candidate) else []
        for root, dirs, files in os.walk(mod_dir):
            dirs.sort()
            if _norm(root) != _norm(mod_dir):
                # Do not descend into a nested directory that is itself a discovered mod.
                if any(_norm(root) == _norm(other) for other in discovered_dirs):
                    dirs[:] = []
                    continue
            for name in sorted(files):
                if name.lower().endswith(".dll") and not is_runtime_dll(name):
                    candidates.append(os.path.join(root, name))
        for path in candidates:
            key = _norm(path)
            if key in seen:
                continue
            seen.add(key)
            dlls.append(path)
    dlls.sort(key=lambda p: os.path.normcase(p))
    return dlls


if __name__ == "__main__":
    if len(sys.argv) < 2:
        sys.stderr.write("usage: mod_scan.py <mods-dir> [--list]\n")
        sys.exit(2)
    mods_dir = sys.argv[1]
    if "--list" in sys.argv[2:]:
        for mod_dir, manifest in discover_mod_manifests(mods_dir):
            sys.stdout.write(mod_dir + "\n")
        sys.exit(0)
    out = sys.stdout.buffer
    for path in collect_mod_dlls(mods_dir):
        out.write(path.encode("utf-8", "replace") + b"\0")
