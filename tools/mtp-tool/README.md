# mtp-tool — file copy/replace/delete on the Switch MTP device without prompts

Windows helper for the hardware test loop. Copying new files to the Switch's
MTP device works with `Shell.Application.Folder.CopyHere`, but **deleting** and
**overwriting** through the Shell COM API (`InvokeVerb('Delete')`, `CopyHere`
over an existing name) show Explorer confirmation dialogs ("Are you sure you
want to delete…?", "Replace file?") that require a person to click Yes/No.

`mtp-tool` avoids the Shell verbs and uses the `IFileOperation` COM interface
with

```
FOF_SILENT | FOF_NOCONFIRMATION | FOF_NOCONFIRMMKDIR | FOF_NOERRORUI
```

so deletes and replacements run unattended. `IShellItem` objects are built
from the PIDL/`IShellItem` of `Shell.Application` `FolderItem` objects: MTP
shell paths (`::{20D04FE0-…}\\\?\usb#vid_057e…`) are **not** accepted by
`SHCreateItemFromParsingName` (returns `E_INVALIDARG`), but the Shell
`FolderItem` for an MTP item supports `IShellItem` (or
`SHGetIDListFromObject` → `SHCreateItemFromIDList`).

## Build

```sh
dotnet build tools/mtp-tool/mtp-tool.csproj -c Release
# -> tools/mtp-tool/bin/Release/net11.0/mtp-tool.exe
```

Windows only (COM interop); the project builds in CI on Linux too.

## Usage

Targets the **SD card** storage of the MTP device named `Switch`; paths are
relative to the SD card root:

```sh
mtp-tool ls [switch/StardewMAPI-nx]
mtp-tool copy <localFile> <destFolder> [name]      # adds or replaces without prompts
mtp-tool copy-list <destFolder> <listFile>         # batch copy many files (one path per line) in one IFileOperation
mtp-tool copy-dir <localDir> <destFolder> [name]   # recursive directory copy (slow for many small files)
mtp-tool mkdir <path>                              # create a folder (parent must exist)
mtp-tool rename <path> <newName>                   # rename a file (DBI MTP may reject: "aborted")
mtp-tool move <srcPath> <destFolder>               # move a file (DBI MTP may reject: "aborted")
mtp-tool delete <path> [--recycle]                 # delete without prompts
mtp-tool probe <path>                              # checks Shell->IShellItem conversion
```

For bulk copies (e.g. the 3,561-file Stardew `Content/` tree to `switch/StardewMAPI-nx/Content`),
`copy-list` per directory is the fastest working route (~0.15 s/file vs ~0.8 s/file with
`copy`/`copy-dir`): create the folders with `mkdir`, then pass the missing files of one
folder as a single `copy-list` batch. `copy-dir` (Shell folder copy) aborted part-way on
the large tree, and a name whose MTP object was left half-created by an aborted operation
fails with "copy aborted" until the DBI MTP responder is restarted (delete/re-enter);
`rename`/`move` are not supported by DBI's responder (they abort) — restart MTP instead.

Examples:

```sh
mtp-tool copy native/vk-smoke/out/vk-smoke.nro switch/StardewMAPI-nx vk-smoke.nro
mtp-tool delete switch/StardewMAPI-nx/vk-smoke.nro
mtp-tool ls switch/StardewMAPI-nx
```

Exit codes: `0` success, `1` error/file not found/aborted, `2` usage.

## Verified

Tested on 2026-12-19 against the user's Switch V2 MTP device
(`USB\VID_057E&PID_201D`):

- `copy` new file → appeared on the SD card, no prompt;
- `copy` over an existing name (different size) → replaced in ~1 s, no prompt
  (size property confirmed 21 bytes);
- `delete` → removed in ~1 s, no prompt;
- no Explorer dialogs were left open.

## Limitations

- Windows only; expects the MTP device to be named `Switch` and its storage
  `…SD Card` (DBI MTP responder layout: `1: SD Card`, `5: SD Card install`, …).
- One file per invocation, no progress UI; large transfers still take a few
  seconds over MTP.
- Only files inside existing folders; folders are addressed by path segments
  under `/switch/...` (names as shown on the device, not WPD GUIDs).
