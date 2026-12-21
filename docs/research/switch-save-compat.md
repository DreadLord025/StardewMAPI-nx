# Official Nintendo Switch Stardew Valley saves: compatibility research + launcher import design

> **SD root update (2026-12-21, `work/sd-data-root`):** all SD runtime paths moved from `sdmc:/stardew/...`
> to `sdmc:/switch/StardewMAPI-nx/...` (POSIX `/switch/StardewMAPI-nx/...`), next to the NRO/NSP. Paths below
> were mechanically updated; earlier run logs and code excerpts that still show `sdmc/stardew/...` host mount
> paths or `stardew/...` payload-relative paths refer to the previous layout.

**Status (2026-12-20/21).** Research + design complete; **implemented in the repo and compile/link/NeXium-checked**
(see §10: `src/native/switch_saves.{c,h}`, `main.c` call, `Makefile`, `SwitchHostPaths.SavesPath` fix, tests).
The launcher module compiles warning-free (`-Wall -Wextra -Wpedantic -Werror`, `-std=gnu17` Makefile flags and
`-std=gnu11`) against the pinned toolchain image `stardewmapi-nx-toolchain:20260219-rel3` (devkitA64 15.2.0 +
libnx), links into an NRO in a temp copy of the v5 work dir (0 undefined symbols) and was exercised in NeXium
(fallback import + idempotent skip). **First hardware run (2026-12-20/21): the read-only mount + import worked,
and it showed that the official Switch 1.6.15.13 port writes the main save file zlib-compressed (`78 9C`) while
`SaveGameInfo` stays plain XML — §11 adds zlib detection + inflate at import (host-tested against the real official
files, link-tested, NeXium-booted).** Hardware re-test with the inflated save is pending; nothing in this design
writes to the console save data.
Sections 1–9 are the research/design record as written before implementation; §10 lists the implementation, §11
the zlib addendum after the first hardware run.

**TL;DR recommendation.** Do the import in the **native launcher, in C, read-only, at every launch before Mono
starts**:

1. enumerate the console's user save data with `fsOpenSaveDataInfoReader` + `fsSaveDataInfoReaderRead`;
2. pick the entry for the official Stardew Valley title (`0100E65002BB8000` Global, `01009DF004CBC000` Japan);
3. open it **read-only** (`fsOpenReadOnlySaveDataFileSystem`, fallback `fsOpenSaveDataFileSystem`), mount it as a
   temporary fsdev device (`fsdevMountDevice`) and mirror the whole save-data filesystem to
   `sdmc:/switch/StardewMAPI-nx/official-save-data/` (the official save data is never written or committed);
4. find every directory in that mirror (and in the SD fallback folder `sdmc:/switch/StardewMAPI-nx/saves-import/`)
   that contains a `SaveGameInfo` file, and copy each one into the **desktop-layout saves folder the game lists**
   as a normal save folder `Saves/<farm>_<id>/{SaveGameInfo,<farm>_<id>}`; an existing folder is kept
   ("first import wins", so progress made in the homebrew build is never clobbered);
5. log every step with `io_debugf` (→ `sdmc:/switch/StardewMAPI-nx/logs/launcher/launcher-%Y%m%d-%H%M%S.log`, the per-run launcher log), never fail the launch.

No managed/GamePatcher changes are needed: the official Switch 1.6.15.13 build is the **same C# game** (Mono AOT,
pre-generated sgen XML serializers) and its save data is the **same XML format** (`SaveGameInfo` + save file +
`_old`/`_STARDEWVALLEYSAVETMP` backups), so the desktop `SaveGame`/`SaveSerializer` code reads it once the files
sit in the right folder. The only thing that is not provable without the console is the directory level inside the
console save data (`save:/Saves/<farm>_<id>` vs `save:/<farm>_<id>`) and whether the CFW lets a homebrew NRO open
another title's save data on the user's exact setup — the design is independent of the first and has a fallback
for the second.

> **Web research note.** `websearch`/`webfetch` were unavailable in this session (every call failed with a tool
> error), so no external URLs (Stardew wiki, JKSV/Checkpoint sources, Atmosphere `features.md`) could be fetched.
> Instead this report uses **primary evidence available locally**: the user's own official NSPs, the UltraNX 3.1
> R4 package (`Ultra.zip`: Atmosphère 1.12.3 based, `hbmenu.nro`, `DBI.nro`), the pinned toolchain's libnx
> headers/sources, the decompiled desktop game and the decompiled mono-nx BCL. Items that rest on general
> knowledge are marked *(knowledge, not verified locally)*.

---

## 1. Facts

### 1.1 Title IDs and the official build

| Item | Value | Source |
|---|---|---|
| Stardew Valley — Global (US/EU/AU/Asia) | base `0100E65002BB8000`, update `0100E65002BB8800` | `README.md:138`, `external/Switch-Smapi/tools/install.py:36,73`, `package_mod.py:50-51`; NSP file names |
| Stardew Valley — Japan | base `01009DF004CBC000` | same |
| Installed version in the user's NSPs | update `v1310720` (`0x140000`) = **1.6.15.13** (released 18 Feb 2026, equivalent to PC 1.6.15) | `docs/research/switch-assets-input.md:223-224` |
| Update NSP (`0100E65002BB8800`, v1310720) | 703,008,592 B, PFS0: `0100e65002bb88000000000000000003.tik/.cert`, `9acc0121…cnmt.nca` 8,192 B, `d11817aed845099f66eac23f95545d78.nca` 700,355,072 B (Program patch), `af613c75…nca` 2,476,032 B (Control), `99636bbd…nca` 166,400 B | extracted this session with hactool 1.4.0 (`saves-research/official/pfs0`) |

The official 1.6.15.13 Program NCA (`d11817ae…`, title `0100e65002bb8000`, SDK 21.4.3.0, titlekey crypto,
rights id `0100e65002bb88000000000000000003`) holds:

* **ExeFS** (PFS0, extractable): `main` 85,193,220 B (NSO0, all sections LZ4-compressed; build id
  `E7F845093E8CBC68DACF011CCB620D6667B5A20B000000000000000000000000`; 210,275,880 B uncompressed: `.text`
  0–0x7c46000, `.rodata` 0x7c46000–0xba14000, `.rwdata` 0xba14000–0xc888d28, `.bss` 0xc888d28–0xe629000),
  `main.npdm` 1,604 B, `rtld` 10,109 B, `sdk` 6,204,027 B (NSO0; NintendoSDK C++ library with
  `nn::fs::save::ExclusiveFileSystem` etc.).
* **RomFS** (section 1, "Patch RomFS"): a BKTR delta that hactool 1.4.0 cannot unpack — it aborts with
  `Invalid BKTR layout!` because this HOS-20+-era BKTR has 0x4200 trailing bytes after the subsection header
  (relocation block 0x24495000+0x8000 → subsection block 0x2449d000+0x8000 = 0x244a5000, section size
  0x244a9200). Not needed for this research (see below).

`main.npdm` (hactool `--json`): name `Application`, title id `0x0100e65002bb8000`, `fsp-srv` among
`service_access` (`acc:u0, aoc:u, apm, appletOE, audin:u, audout:u, audren:u, banana, bcat:u, bsd:u, … fsp-srv,
hid, …, vi:u`), `filesystem_access` version 1 raw `0x4000000000000000`.

### 1.2 The official Switch 1.6.15.13 game is the same C# game, natively hosted (Mono AOT)

The decompressed `main` NSO contains the metadata/string pool of the StardewValley managed assembly and a static
Mono runtime. Evidence from the UTF-16LE string heap of `main.uncompressed` (offsets are file offsets in the
decompressed NSO; extract `saves-research/official/main.utf16.txt`, 141,217 strings):

| String (UTF-16LE heap) | Offset | Meaning |
|---|---|---|
| `save:/` | 0x89a40fa | virtual mount root the Switch game uses for its save data (next heap entries: `SaveGameInfo` 0x89a4108, `ScreenshotRegion`, …) |
| `save://` | 0x7f3f4ba | second literal with the `save:` scheme |
| `rom:/` | 0x80f873e | content mount root |
| `Saves` | 0x95babf2 | folder name (same literal as desktop `Program.GetSavesFolder()`) |
| `SaveGameInfo` | 0x89a4108 | save summary file |
| `startup_preferences` | 0x9174220 | startup preferences file (desktop: `GetAppDataFolder(null)/startup_preferences`) |
| `_STARDEWVALLEYSAVETMP` | 0x87ef3c6 | write-temp suffix (desktop literal) |
| `_old`, `.tmp` | 0x870db60, 0x96992f4 | backup suffix / extension |
| `GetSavesFolder`, `GetAppDataFolder`, `GetLocalAppDataFolder`, `GetSaveGameName`, `FilterFileName` | 0x87e5f16, 0x9167a96, 0x8a75206, 0x8ec74d8, 0x853d7d4 | same `StardewValley.Program` helpers as desktop |
| `TryReadSaveFile`, `TryReadSaveFileWithFallback`, `<FindSaveGames>g__TryReadSaveInfo\|2`, `<FindSaveGames>g__TryReadSaveData\|3`, `SaveFileSlot` | 0x97723f2, 0x8b5745c, 0x88c50f8, 0x8ec9894, 0x8d11c9e | save-list loader (same logic as desktop `LoadGameMenu.FindSaveGames`) |
| `StardewValley.SDKs.Switch.SwitchSDKHelper` (+ `…SwitchSDKNetHelper`, `…Internal.SessionInfo`) | 0x87e60b6, 0x7e599d2 | Switch-specific SDK helper class (the PC build has `SteamHelper`/`NullSDKHelper` instead) |
| `Microsoft.Xml.Serialization.GeneratedAssembly.XmlSerializationReader1` / `…Writer1`, `XmlSerializationWriter1, <StardewValley>` | 0x8709406, 0x80f1dee, 0x8ec58d6 | **sgen pre-generated XML serializers** for the Stardew save/options types (the console build cannot use Reflection.Emit) |
| `StardewValley.SaveMigrations.SaveMigrator_1_3` / `_1_4` / `_1_5` / `_1_6`, `ISaveMigrator, <StardewValley>` | 0x7c9c43a, 0x838c818, 0x7c9fc1a, 0x7c9cc8c, 0x7cb76fe | the 1.6 save migrators are present → older official saves are migrated on load |
| `StardewValley.SaveGame`, `SaveGame+<getLoadEnumerator>d__102`, `+<getSaveEnumerator>d__96` | 0x7d7cd6a, 0x7d7cdfc, 0x7e5ec18 | same `SaveGame` class/state machines as desktop |

ASCII thunk-name pool at 0x7c955a1–0x7c95684 lists the NintendoSDK save-data calls the port links:
`nn::account::GetUserId`, **`nn::fs::EnsureSaveData(account::Uid const&)`**,
**`nn::fs::CommitSaveData(char const*)`**, **`nn::fs::MountSaveData(char const*, account::Uid const&)`**,
**`nn::fs::IsSaveDataExisting(ApplicationId, account::Uid const&)`**,
**`nn::fs::MountSaveDataReadOnly(char const*, ApplicationId, account::Uid const&)`**,
**`nn::fs::Unmount(char const*)`**, `nn::fs::GetFreeSpaceSize(long*, char const*)`, `nn::err::ShowError`,
`std::puts`.

Consequences:

* The official Switch 1.6.15.13 game **mounts its own console save data at a virtual root (`save:`)** and keeps
  using the managed save code (`Program.GetSavesFolder()`, `SaveGame`, `SaveGameInfo`, `LoadGameMenu`). Its
  content root is `rom:/`.
* The XML schema is produced/consumed by the same managed types, compiled for Switch with **sgen writers/readers
  in the `Microsoft.Xml.Serialization.GeneratedAssembly` namespace** — exactly what `sgen` produces for
  `Stardew Valley.dll` on PC. The save files are therefore plain XML with the desktop schema, not a console
  container/compressed format. (No `BSJB` metadata header and no compressed-save strings exist in `main`; the
  only "compression" string near saving is desktop's verbose log `"Saving without compression..."`,
  `StardewValley.il:548844`.)
* `.text`/`.rodata` strings also show `save:/` and `rom:/` are the only device-like roots in the managed heap;
  there is no `sdmc:` literal in `main` — the official game does not touch the SD card for saves.

### 1.3 Where the save data lives on the console, and what is inside it

* Console save data lives in the **user save-data space of the NAND the console booted** (`FsSaveDataSpaceId_User`
  = 1; the "save" partition), keyed by the owner `application_id` (title id) and the `AccountUid` of the console
  user, with a numeric `save_data_id` and a fix-sized save image (`FsSaveDataInfo.size` is the raw save image
  size). It is not a folder on `sdmc:`. It is per-NAND: a sysMMC boot sees sysNAND saves, an emuMMC boot sees the
  emuMMC's copy (so the user must boot the CFW on the NAND that holds the eShop save).
* The official game's calls (`EnsureSaveData`, `MountSaveData(name, uid)` → device `save:`) show the save data
  filesystem is the **root** of that mount: `save:/…`. In the Switch build `Program.GetAppDataFolder(null)` /
  `GetSavesFolder()` almost certainly build paths under `save:/` (the literal `save:/` sits right next to
  `SaveGameInfo` in the heap, and `Program.GetSavesFolder`/`GetAppDataFolder` exist). This gives three plausible
  layouts for the save data root:
  1. `save:/SaveGameInfo` + `save:/<farm>_<id>` (root *is* one save folder — single-save console layout), or
  2. `save:/Saves/<farm>_<id>/SaveGameInfo` + `…/<farm>_<id>` (desktop layout shifted under `save:`), or
  3. `save:/<farm>_<id>/SaveGameInfo` + `…/<farm>_<id>` (save folders directly at the root).
  The strings cannot decide between them (`Saves` exists as a literal but so does `save:/`); the RomFS that holds
  the Switch `Stardew Valley.dll` would settle it, but its BKTR patch NCA does not unpack with hactool 1.4.0
  (§1.1). **The design avoids the question**: mirror the whole save-data filesystem and detect save folders by
  the presence of `SaveGameInfo` (see §3).
* Other files in the save data root: `startup_preferences` (literal present) and possibly logs/temp files; they
  are mirrored but not imported (our build keeps its own `startup_preferences` at
  `sdmc:/switch/StardewMAPI-nx/home/.config/StardewValley/startup_preferences`).
* No extra encryption/compression beyond HOS save-data handling: the console save data filesystem is the normal
  user save data space (transparently encrypted at rest by HOS, mounted decrypted by `fsp-srv`). What we mount is
  the same decrypted filesystem the official game sees as `save:/`.
* If the user's installed official game is *older* than 1.6.15.13, the save is an older 1.6.x (or 1.5.x) schema;
  the 1.6.15 code contains `SaveMigrator_1_3/1_4/1_5/1_6` and migrates on load (both on the official Switch build
  and on our desktop 1.6.15 code — `docs/research/aot-runtime-hazards.md:417,532-535`).

### 1.4 What our build expects (desktop 1.6.15 save layout)

From the decompiled PC 1.6.15 `Stardew Valley.dll` (`re/StardewValley.il`, UTF-16 IL dump; `re/Program.cs`):

* `Program.GetSavesFolder()` = `Program.GetAppDataFolder("Saves")` (`StardewValley.il:543225-543236`).
* `Program.GetAppDataFolder(subfolder)` = `Path.Combine(Environment.GetFolderPath(SpecialFolder.ApplicationData),
  "StardewValley", subfolder)` (+ `Directory.CreateDirectory`); `GetLocalAppDataFolder(subfolder)` uses
  `SpecialFolder.LocalApplicationData` on Unix.
* **Path in our build** (mono-nx BCL decompiled with `ilspycmd`: `saves-research/ilspy-Environment.cs`
  `System.Environment.GetFolderPathCoreWithoutValidation`):
  * `ApplicationData` → `$XDG_CONFIG_HOME` (if it starts with `/`) else `$HOME/.config` → with the launcher env
    (`HOME=/switch/StardewMAPI-nx/home`, `XDG_CONFIG_HOME=/switch/StardewMAPI-nx/home/.config`) = `/switch/StardewMAPI-nx/home/.config` ⇒ **saves folder =
    `/switch/StardewMAPI-nx/home/.config/StardewValley/Saves` = `sdmc:/switch/StardewMAPI-nx/home/.config/StardewValley/Saves`**; and
    `startup_preferences` = `sdmc:/switch/StardewMAPI-nx/home/.config/StardewValley/startup_preferences` — which matches the
    prompt and the hardware copy `bringup-hw1/sd/startup_preferences`.
  * `LocalApplicationData` → `$XDG_DATA_HOME` (if it starts with `/`) else `$HOME/.local/share` ⇒ `ErrorLogs` =
    `sdmc:/switch/StardewMAPI-nx/home/.local/share/StardewValley/ErrorLogs` — matches the observed hardware path
    (`docs/research/aot-runtime-hazards.md:768`).
  * **Discrepancy (resolved in the implementation, §10):** `src/StardewMAPI.Nx.Host/SwitchHostPaths.cs` (and
    `smapi-bootstrap.md:62`, `nsp-packaging.md:102,565`) had `SavesPath` at
    `/switch/StardewMAPI-nx/home/.local/share/StardewValley/Saves` — the SMAPI-host constant (`LocalApplicationData`).
    The **game's own** `Program.GetSavesFolder()` goes through `SpecialFolder.ApplicationData`
    (`XDG_CONFIG_HOME`) and therefore resolves to `.config/StardewValley/Saves`. The launcher import targets the
    game's folder (`.config/StardewValley/Saves`), and `SwitchHostPaths.SavesPath` was changed to match
    (`/switch/StardewMAPI-nx/home/.config/StardewValley/Saves`; `DataPath` stays `/switch/StardewMAPI-nx/home/.local/share/StardewValley` for
    ErrorLogs/SMAPI data). Confirmed on the NeXium boot used for the implementation test: the game wrote
    `startup_preferences` under `sdmc:/switch/StardewMAPI-nx/home/.config/StardewValley/`, the same `GetAppDataFolder` root;
    hardware check 0 in §6 still records where hardware run 2's saves (`qwert_457438077`, `asws_457438391`) are.
* Save folder (desktop): `Saves/<FilterFileName(farmName)>_<uniqueIDForThisGame>/` containing `SaveGameInfo`
  (XML `<Farmer …>`, written by `SaveGame.farmerSerializer`), the main save file **named exactly like the
  folder** (XML `<SaveGame …>`, `SaveGame.serializer`), plus optional backups/temps `SaveGameInfo_old`,
  `SaveGameInfo_STARDEWVALLEYSAVETMP`, `<folder>_old`, `<folder>_STARDEWVALLEYSAVETMP`
  (`StardewValley.il:548747-549040` escrow/save state machine, `BackupNameSuffix = "_old"` at :549164).
* Save listing (`LoadGameMenu.FindSaveGames`, `StardewValley.il:1112411-1112557`):
  `Directory.EnumerateDirectories(Program.GetSavesFolder())` → for each subdirectory `name`, checks
  `Path.Combine(dir, "SaveGameInfo")`, then `…/SaveGameInfo_old`, then `…/SaveGameInfo_STARDEWVALLEYSAVETMP`,
  reads the farmer via `SaveSerializer.Deserialize<Farmer>` (→ `SaveGame.farmerSerializer`), then reads the full
  save from `Path.Combine(dir, name)` with the same `_old`/`_STARDEWVALLEYSAVETMP` fallbacks. **So a save only
  appears in the Load menu when it is a direct subdirectory of the saves folder containing `SaveGameInfo` and
  the same-named save file.**
* `SaveSerializer` is plain `XmlSerializer` (no compression; `StardewValley.SaveSerialization.SaveSerializer`,
  `re/type_StardewValley_SaveSerialization_SaveSerializer.cs`). On mono-nx full AOT it selects the
  reflection-only path and produced byte-identical XML to desktop .NET 9 (`docs/research/xmlserializer-aot.md`),
  and hardware run 2 already wrote and listed `Saves/{qwert_457438077,asws_457438391}` with
  `*_STARDEWVALLEYSAVETMP` (initial-plan line 62).
* SD card is exFAT/FAT32 via libnx `sdmc:` → case-insensitive; exact-case writes are fine.

---

## 2. How a homebrew NRO can read another title's save data on HOS 23.6 + Atmosphère (UltraNX 3.1 R4)

### 2.1 libnx API (pinned toolchain image `stardewmapi-nx-toolchain:20260219-rel3`)

Excerpts from `/opt/devkitpro/libnx/include/switch/services/fs.h` in the toolchain image:

```c
typedef struct {
    u64 application_id;   ///< ApplicationId of the savedata to access when accessing other programs' savedata via SaveData, otherwise FS_SAVEDATA_CURRENT_APPLICATIONID.
    AccountUid uid;       ///< AccountUid for the user-specific savedata to access, otherwise 0 for common savedata.
    u64 system_save_data_id;
    u8 save_data_type;    ///< FsSaveDataType
    u8 save_data_rank;    ///< FsSaveDataRank
    u16 save_data_index;
    ...
} FsSaveDataAttribute;

typedef struct {
    u64 save_data_id;         ///< SaveDataId
    u8 save_data_space_id;    ///< FsSaveDataSpaceId
    u8 save_data_type;        ///< FsSaveDataType
    u8 pad[6];
    AccountUid uid;           ///< FsSave::userID
    u64 system_save_data_id;
    u64 application_id;       ///< ApplicationId for FsSaveDataType_Account
    u64 size;                 ///< Raw saveimage size
    u16 save_data_index;
    u8 save_data_rank;
    u8 unk_x3b[0x25];
} FsSaveDataInfo;

typedef enum {
    FsSaveDataSpaceId_System = 0, FsSaveDataSpaceId_User = 1, FsSaveDataSpaceId_SdSystem = 2,
    FsSaveDataSpaceId_Temporary = 3, FsSaveDataSpaceId_SdUser = 4, ...
    FsSaveDataSpaceId_All = -1,   ///< Pseudo value for fsOpenSaveDataInfoReader().
} FsSaveDataSpaceId;

Result fsOpenSaveDataInfoReader(FsSaveDataInfoReader* out, FsSaveDataSpaceId save_data_space_id);
Result fsOpenSaveDataInfoReaderWithFilter(FsSaveDataInfoReader* out, FsSaveDataSpaceId save_data_space_id, const FsSaveDataFilter *save_data_filter);
Result fsOpenSaveDataFileSystem(FsFileSystem* out, FsSaveDataSpaceId save_data_space_id, const FsSaveDataAttribute *attr);
Result fsOpenSaveDataFileSystemBySystemSaveDataId(FsFileSystem* out, FsSaveDataSpaceId save_data_space_id, const FsSaveDataAttribute *attr);
Result fsOpenReadOnlySaveDataFileSystem(FsFileSystem* out, FsSaveDataSpaceId save_data_space_id, const FsSaveDataAttribute *attr); ///< [2.0.0+].
Result fsSaveDataInfoReaderRead(FsSaveDataInfoReader *s, FsSaveDataInfo* buf, size_t max_entries, s64* total_entries);
void fsSaveDataInfoReaderClose(FsSaveDataInfoReader *s);
Result fsOpen_SaveDataReadOnly(FsFileSystem* out, u64 application_id, AccountUid uid);   // wrapper: space User, type Account
```

Notes from the libnx source (local checkout `temp/opencode/libnx`, commit `846b36e`, 2026-12-07; matches the
toolchain headers):

* `fsOpenSaveDataInfoReader` uses IPC command 60 (`OpenSaveDataInfoReader`) for `FsSaveDataSpaceId_All`, else
  command 61 (`OpenSaveDataInfoReaderBySaveDataSpaceId`) with the 1-byte space id
  (`nx/source/services/fs.c:450-469`). `fsSaveDataInfoReaderRead` is command 0 (`ReadSaveDataInfo`) on the reader
  object with an output buffer of `max_entries * sizeof(FsSaveDataInfo)` and a `s64` count out
  (`fs.c:1242-1248`); loop `while (R_SUCCEEDED(rc) && count > 0)`.
* `fsOpenSaveDataFileSystem` = command 51, `fsOpenSaveDataFileSystemBySystemSaveDataId` = 52,
  `fsOpenReadOnlySaveDataFileSystem` = 53; all take `{ u8 space; u8 pad[7]; FsSaveDataAttribute attr; }` and return
  an `FsFileSystem` object (`fs.c:371-407`).
* `fsOpen_SaveDataReadOnly(out, application_id, uid)` fills `attr = { application_id, uid, save_data_type =
  FsSaveDataType_Account }` and calls `fsOpenReadOnlySaveDataFileSystem(out, FsSaveDataSpaceId_User, &attr)`
  (`fs.c:776-785`).
* File/dir access on the returned `FsFileSystem`: `fsFsOpenDirectory(fs, "/", FsDirOpenMode_ReadDirs |
  FsDirOpenMode_ReadFiles, &dir)`, `fsDirRead(d, &total, n, buf)` (`FsDirectoryEntry { char name[0x301]; s8 type;
  s64 file_size; }`), `fsFsOpenFile(fs, path, FsOpenMode_Read, &f)`, `fsFileGetSize`, `fsFileRead(f, off, buf,
  size, 0, &read)`, `fsFsClose(fs)`. For the launcher we do not call these directly: `fsdevMountDevice(name, fs)`
  (`nx/include/switch/runtime/devices/fs_dev.h`) registers the `FsFileSystem` as a standard devoptab device
  (`name:/…`), and newlib `opendir/readdir/stat/fopen/fread/fwrite` work on both `stardofficial:/…` and
  `sdmc:/…`; `fsdevUnmountDevice(name)` removes it and calls `fsFsClose`.
* Initialization: libnx's `__appInit()` (`nx/source/runtime/init.c:104-149`) already calls `smInitialize()`,
  `fsInitialize()` (opens `fsp-srv` domain, command 1), `fsdevMountSdmc()` and `__libnx_init_cwd()` before
  `main()`. The launcher therefore needs **no** extra service init; `fsOpenSaveDataInfoReader` works as soon as
  `main()` runs.
* No `fsSaveDataIteratorRead` / `fsOpenSaveDataFileSystemBySaveDataId` exists in this libnx (the newest API is
  the `fsSaveDataInfoReader` + attribute pair above).

### 2.2 Permission reality (stock HOS vs Atmosphère / UltraNX)

* On stock HOS, `fsp-srv` only lets the owning application (or processes with FS system-management/debug
  permissions) open an account save data; a homebrew NRO gets an NPDM chosen by the CFW's loader, not the
  official title's, so `fsOpenSaveDataFileSystem` for another title fails with an FS permission result
  *(knowledge, not verified locally)*.
* Atmosphère replaces the FS system module and allows homebrew NROs to enumerate, mount (read and write) other
  titles' save data through these same libnx calls; that is how JKSV, Checkpoint, EdiZon and DBI work on
  Atmosphère without extra sysmodules *(knowledge; JKSV/Checkpoint sources could not be fetched this session)*.
* **Local evidence on the user's exact CFW:** the UltraNX 3.1 R4 package (`temp/opencode/nsp/ultranx/Ultra.zip`,
  extracted to `saves-research/ultranx/`) ships `switch/DBI/DBI.nro` (16,637,485 B) with
  `switch/DBI/dbi.config`: `SavesFolder=sdmc:/DBIsaves/`, `ROSaveFS=false` ("Browse saves FS in Read-only
  mode"), `FoolproofSaveDelete=true`, `Backup saves before delete`, `SaveSorting=…`, `AutoSaveBackupInterval`,
  and `DBI.nro` strings `SaveBackup`, `SaveRestore`, `SaveDataBackUp`, `SaveDataManagement`,
  `SystemSaveDataManagement`, `SaveDataMeta`, `FTP_saves`, `7: Saves`, `Can not find save`, `Can not find mounted
  save`, `.dbi_save_info.ini`, `.dbi_save_extra`. A homebrew NRO in this package therefore backs up, restores and
  browses the save data of installed titles (and system saves) on this CFW. `atmosphere/config/override_config.ini`
  shows the package runs Atmosphère's HBL (`title_id=010000000000100D` → `atmosphere/hbl.nsp`, `override_any_app=true`,
  `override_key=R`) and a `hbmenu.nro` (2,459,635 B).
* Launch mode: the game NRO needs full application mode (heap 1024/512 MB) and is launched via hbmenu title
  takeover (`docs/research/vanilla-nro-bringup-v5.md` §3), the same way DBI is used. If access is refused anyway,
  the launcher logs the exact `Result` per call and the SD import-folder fallback (§3.3b) still works.

---

## 3. Chosen design: launcher-side, read-only, layout-agnostic import

### 3.1 Where and when

* **In the native launcher (C)**, new files `src/native/switch_saves.c` + `src/native/switch_saves.h`, compiled by
  `src/native/Makefile` as part of `LAUNCHER_SOURCES` (flags already `-Wall -Wextra -Wpedantic`).
* Called from `main()` **after** `application_initialize("romfs:/aot_config.ini")` (which installs the
  `file_io_redirect` so `io_debugf`/`printf` reach `sdmc:/switch/StardewMAPI-nx/logs/launcher.log`) and **before**
  `mono_jit_init()`. In the current `main.c` (343 lines, includes the NSP content-root hook) the call goes right
  after `launcher_mirror_romfs_content_manifest();` (line 254):
  `switch_saves_import();` + `#include "switch_saves.h"` near `#include "core.h"`. Both NRO and NSP builds use the
  same `HOME`/`XDG_*`, so the same saves folder.
* No managed/GamePatcher change; no `stage_link.sh` change (the Makefile picks up the extra source).

Why not managed (GamePatcher pass / SMAPI host): the libnx FS APIs and the devoptab mount are native, the import
must happen before `Game1` scans saves at startup, and the launcher already owns logging and SD paths. A managed
pass would additionally have to survive AOT/trimming and could not mount an `FsFileSystem` without new P/Invokes.

### 3.2 Data flow

```
console NAND user save data (title 0100E65002BB8000 / 01009DF004CBC000, account user)
   │  fsOpenSaveDataInfoReader(All → fallback User) + fsSaveDataInfoReaderRead
   │  match application_id ∈ {0100E65002BB8000, 01009DF004CBC000}, type Account, rank Primary, space User|SdUser
   │  fsOpenReadOnlySaveDataFileSystem(space, {application_id, uid, type=Account, rank=Primary})
   │     (fallback: fsOpenSaveDataFileSystem — still only read; never Commit)
   │  fsdevMountDevice("stardofficial", fs)
   ▼
sdmc:/switch/StardewMAPI-nx/official-save-data/        ← raw mirror (fresh each launch; *.tmp etc. included)
   │  depth-limited scan for any directory containing a file named SaveGameInfo
   │  target name = the largest non-SaveGameInfo / non-_old / non-*_STARDEWVALLEYSAVETMP file in it
   │                (= the main save file name = desktop folder name), else the directory basename
   ▼
sdmc:/switch/StardewMAPI-nx/home/.config/StardewValley/Saves/.import-<name>/ → rename → Saves/<name>/
        (SaveGameInfo, <name>, optional _old / _STARDEWVALLEYSAVETMP backups)
        if Saves/<name>/ already exists → kept, skipped
```

Fallback input: `sdmc:/switch/StardewMAPI-nx/saves-import/` — the same scanner walks it (depth ≤ 6) so a JKSV /
Checkpoint / DBI export (with any wrapper folders) works: the user copies the exported folder there; every
directory containing `SaveGameInfo` is imported. If the user drops the *contents* of a save folder directly in
`saves-import/` (`SaveGameInfo` + `<farm>_<id>` at its root), the root itself is detected and named after the main
save file.

### 3.3 Why this is robust (layout, format, idempotence, failure)

* **Layout-agnostic**: covers `save:/Saves/<farm>_<id>/…`, `save:/<farm>_<id>/…` and `save:/SaveGameInfo` +
  `save:/<farm>_<id>` (the root itself gets promoted with the name of the main save file). The mirror keeps
  everything (including `startup_preferences`, logs) for diagnostics.
* **Read-only**: only `fsOpenReadOnlySaveDataFileSystem` / `fsOpenSaveDataFileSystem` + reads are used on the
  console filesystem; no `fsFsCreate*/Delete*/Rename*`, no `fsFsCommit`, no `fsdevCommitDevice`. The exclusive
  save-data lock semantics of the console FS mean the official game cannot be running at the same time.
* **Idempotent, first import wins**: `Saves/<name>` existing → skipped (so the game's later saves in the homebrew
  build are never overwritten by the stale console copy). To re-import, delete `Saves/<name>` (and optionally
  `official-save-data/`).
* **Atomic promotion**: files are copied into `Saves/.import-<name>/` and the folder is `rename()`d into place; a
  failed copy leaves no half save that the Load menu would try to parse (a leftover `.import-*` is removed on the
  next attempt; it is a dot-directory and only shows up in the list if a rename ever failed — then the game would
  try to read it and log to `ErrorLogs`).
* **Blast-radius bounded**: every step logs and returns on failure; `switch_saves_import()` cannot abort the
  launcher. No save data / denied access → log lines only; SD saves keep working.
* **Size**: a 1.6 farm save folder is a few MB (XML); the mirror + copy is trivial for SD (and `fopen`/`fread`
  streams in 32 KiB chunks, no big allocations; one static 32 KiB buffer).
* **Case**: source names come from the NAND save fs (case-preserving); `SaveGameInfo` is matched exactly as the
  game writes it. SD exFAT/FAT32 is case-insensitive so no case issues on the destination.

### 3.4 Log lines (per-run `sdmc:/switch/StardewMAPI-nx/logs/launcher/launcher-%Y%m%d-%H%M%S.log`, prefix `switch-saves:`)

```
switch-saves: start
switch-saves: fsOpenSaveDataInfoReader(-1) -> 00000000            (All; then User if All failed)
switch-saves: candidate app=0100e65002bb8000 space=1 type=1 rank=0 index=0 save_data_id=… uid=… size=…
switch-saves: fsOpenReadOnlySaveDataFileSystem(tid=0100e65002bb8000 space=1) -> 00000000
switch-saves: fsdevMountDevice(stardofficial) -> 3
switch-saves: mirrored official save data: N files, B bytes
switch-saves: reader -1: 137 entries, 1 official-title candidate(s)
switch-saves: imported save '<farm>_<id>' (K files, B bytes) from sdmc:/switch/StardewMAPI-nx/official-save-data/…
switch-saves: Saves/<farm>_<id> already exists, kept (source …)
switch-saves: done (console mirror=yes, imported=1, kept=0, failed=0)
```

Failure paths add e.g. `fsOpenSaveDataInfoReader(1) -> 2A5A` (whatever Result the CFW returns), `… official save
data not available (no matching save data or access denied)`, `mkdir(…) failed (errno=…)`.

---

## 4. Proposed code (implemented as `src/native/switch_saves.{c,h}`; see §10 for the final delta)

New files: `src/native/switch_saves.h`, `src/native/switch_saves.c`. Edits: `src/native/Makefile`
(`LAUNCHER_SOURCES := main.c switch_saves.c`), `src/native/main.c` (include + one call).

### 4.1 `src/native/switch_saves.h`

```c
#pragma once

/*
 * StardewMAPI-nx launcher: read-only import of the official Switch save data
 * into the desktop-layout Saves folder used by this build.
 *
 * Call once after application_initialize() (so io_debugf() reaches the SD
 * launcher log) and before mono_jit_init(). Never aborts the launcher.
 */
void switch_saves_import(void);
```

### 4.2 `src/native/switch_saves.c`

```c
/*
 * StardewMAPI-nx - read-only import of the official Stardew Valley (Switch)
 * save data into the desktop-layout saves folder used by this build.
 *
 * Runs in the native launcher after application_initialize() (so io_debugf()
 * reaches sdmc:/switch/StardewMAPI-nx/logs/launcher.log) and before mono_jit_init().
 *
 * Source: the console save data of the official title, enumerated through
 * fsp-srv (fsOpenSaveDataInfoReader + fsSaveDataInfoReaderRead), opened
 * read-only (fsOpenReadOnlySaveDataFileSystem, falling back to
 * fsOpenSaveDataFileSystem) and mounted as a temporary fsdev device.
 * The official save data filesystem is only ever read, never written or
 * committed.
 *
 * Destination: a raw mirror copy at sdmc:/switch/StardewMAPI-nx/official-save-data/ plus,
 * for every directory in the mirror (or in the SD fallback import folder
 * sdmc:/switch/StardewMAPI-nx/saves-import/) that contains a SaveGameInfo
 * file, a copy under sdmc:/switch/StardewMAPI-nx/home/.config/StardewValley/Saves/<name>/
 * (the directory the desktop code resolves from HOME=/switch/StardewMAPI-nx/home).
 * The console layout (save:/Saves/<farm>_<id>/..., save:/<farm>_<id>/... or
 * save:/SaveGameInfo+save:/<farm>_<id>) is detected by content, not assumed.
 *
 * ponytail: one-way, first-import-wins copy; an existing Saves/<name> folder
 * is kept as-is (the homebrew build keeps saving there) and nothing is synced
 * back to the console save. Upgrade path: a managed-side export/sync if users
 * need round-tripping.
 */
#include "shared/io_util.h"

#include <dirent.h>
#include <errno.h>
#include <stdbool.h>
#include <stdio.h>
#include <string.h>
#include <sys/stat.h>
#include <unistd.h>

#include <switch.h>

#include "switch_saves.h"

#define SD_HOME_DIR       "sdmc:/switch/StardewMAPI-nx/home"
#define SD_CONFIG_DIR     SD_HOME_DIR "/.config"
#define SD_APP_DIR        SD_CONFIG_DIR "/StardewValley"
#define SD_SAVES_DIR      SD_APP_DIR "/Saves"
#define SD_STAGING_ROOT   "sdmc:/switch/StardewMAPI-nx"
#define SD_MIRROR_DIR     SD_STAGING_ROOT "/official-save-data"
#define SD_IMPORT_DIR     "sdmc:/switch/StardewMAPI-nx/saves-import"
#define SRC_DEVICE        "stardofficial"

#define SAVE_NAME_MAX     256
#define SAVE_PATH_MAX     512
#define SAVE_SCAN_DEPTH   6
#define SAVE_COPY_BUF     32768

static const u64 g_official_title_ids[] = {
    0x0100E65002BB8000ULL, /* Stardew Valley - Global (US/EU/AU/Asia) */
    0x01009DF004CBC000ULL, /* Stardew Valley - Japan */
};

typedef struct {
    unsigned files;
    unsigned long long bytes;
} save_copy_stats;

typedef struct {
    unsigned imported;
    unsigned kept;
    unsigned failed;
} save_tally;

static bool save_join_path(char *dst, size_t cap, const char *dir, const char *name)
{
    size_t dlen = strlen(dir);
    size_t nlen = strlen(name);
    bool slash = dlen > 0 && dir[dlen - 1] != '/';

    if (dlen + (slash ? 1u : 0u) + nlen + 1u > cap)
        return false;

    memcpy(dst, dir, dlen);
    size_t pos = dlen;
    if (slash)
        dst[pos++] = '/';
    memcpy(dst + pos, name, nlen);
    dst[pos + nlen] = '\0';
    return true;
}

static bool save_is_dir(const char *path)
{
    struct stat st;
    return stat(path, &st) == 0 && S_ISDIR(st.st_mode);
}

static bool save_is_file(const char *path)
{
    struct stat st;
    return stat(path, &st) == 0 && S_ISREG(st.st_mode);
}

static void save_ensure_dir(const char *path)
{
    if (mkdir(path, 0777) != 0 && errno != EEXIST)
        io_debugf("switch-saves: mkdir(%s) failed (errno=%d)", path, errno);
}

static bool save_ends_with(const char *s, const char *suffix)
{
    size_t slen = strlen(s);
    size_t suflen = strlen(suffix);
    return slen >= suflen && strcmp(s + slen - suflen, suffix) == 0;
}

static const char *save_basename(const char *path)
{
    const char *slash = strrchr(path, '/');
    return slash != NULL ? slash + 1 : path;
}

static bool save_name_is_safe(const char *name)
{
    if (name[0] == '\0' || strcmp(name, ".") == 0 || strcmp(name, "..") == 0)
        return false;
    if (strlen(name) >= SAVE_NAME_MAX)
        return false;
    return strchr(name, '/') == NULL && strchr(name, '\\') == NULL && strchr(name, ':') == NULL;
}

static bool save_copy_file(const char *src, const char *dst, save_copy_stats *stats)
{
    static unsigned char buffer[SAVE_COPY_BUF];
    FILE *in = fopen(src, "rb");
    if (in == NULL) {
        io_debugf("switch-saves: open %s failed (errno=%d)", src, errno);
        return false;
    }
    FILE *out = fopen(dst, "wb");
    if (out == NULL) {
        io_debugf("switch-saves: create %s failed (errno=%d)", dst, errno);
        fclose(in);
        return false;
    }

    bool ok = true;
    for (;;) {
        size_t n = fread(buffer, 1, sizeof(buffer), in);
        if (n == 0)
            break;
        if (fwrite(buffer, 1, n, out) != n) {
            io_debugf("switch-saves: write %s failed (errno=%d)", dst, errno);
            ok = false;
            break;
        }
        stats->bytes += (unsigned long long)n;
    }
    if (ferror(in)) {
        io_debugf("switch-saves: read %s failed (errno=%d)", src, errno);
        ok = false;
    }
    if (fclose(out) != 0)
        ok = false;
    fclose(in);
    if (!ok) {
        remove(dst);
        return false;
    }
    stats->files++;
    return true;
}

static void save_remove_tree(const char *path)
{
    if (!save_is_dir(path)) {
        (void)remove(path);
        return;
    }
    DIR *d = opendir(path);
    if (d != NULL) {
        struct dirent *ent;
        while ((ent = readdir(d)) != NULL) {
            if (strcmp(ent->d_name, ".") == 0 || strcmp(ent->d_name, "..") == 0)
                continue;
            char child[SAVE_PATH_MAX];
            if (!save_join_path(child, sizeof(child), path, ent->d_name))
                continue;
            if (save_is_dir(child))
                save_remove_tree(child);
            else
                (void)remove(child);
        }
        closedir(d);
    }
    (void)rmdir(path);
}

static void save_copy_tree(const char *src, const char *dst, save_copy_stats *stats, unsigned depth)
{
    if (depth > 16)
        return;
    DIR *d = opendir(src);
    if (d == NULL) {
        io_debugf("switch-saves: opendir(%s) failed (errno=%d)", src, errno);
        return;
    }
    struct dirent *ent;
    while ((ent = readdir(d)) != NULL) {
        if (strcmp(ent->d_name, ".") == 0 || strcmp(ent->d_name, "..") == 0)
            continue;
        char sp[SAVE_PATH_MAX];
        char dp[SAVE_PATH_MAX];
        if (!save_join_path(sp, sizeof(sp), src, ent->d_name) ||
            !save_join_path(dp, sizeof(dp), dst, ent->d_name))
            continue;
        if (save_is_dir(sp)) {
            save_ensure_dir(dp);
            save_copy_tree(sp, dp, stats, depth + 1);
        } else if (save_is_file(sp)) {
            (void)save_copy_file(sp, dp, stats);
        }
    }
    closedir(d);
}

/* Name of the main save file inside a save folder: the largest regular file
 * that is not SaveGameInfo and not a backup/temp variant (*_old,
 * *_STARDEWVALLEYSAVETMP). On desktop the folder and that file share a name. */
static bool save_find_main_file(const char *dir, char *out, size_t cap)
{
    DIR *d = opendir(dir);
    if (d == NULL)
        return false;

    bool found = false;
    unsigned long long best = 0;
    struct dirent *ent;
    while ((ent = readdir(d)) != NULL) {
        const char *name = ent->d_name;
        if (strcmp(name, "SaveGameInfo") == 0)
            continue;
        if (save_ends_with(name, "_old") || save_ends_with(name, "_STARDEWVALLEYSAVETMP"))
            continue;
        if (strlen(name) >= cap)
            continue;
        char path[SAVE_PATH_MAX];
        if (!save_join_path(path, sizeof(path), dir, name))
            continue;
        struct stat st;
        if (stat(path, &st) != 0 || !S_ISREG(st.st_mode))
            continue;
        if (!found || (unsigned long long)st.st_size > best) {
            best = (unsigned long long)st.st_size;
            strcpy(out, name);
            found = true;
        }
    }
    closedir(d);
    return found;
}

static void save_promote_folder(const char *dir, save_tally *tally)
{
    char target[SAVE_NAME_MAX];
    if (!save_find_main_file(dir, target, sizeof(target))) {
        const char *base = save_basename(dir);
        if (!save_name_is_safe(base)) {
            io_debugf("switch-saves: cannot derive a save name from %s", dir);
            tally->failed++;
            return;
        }
        strcpy(target, base);
    }
    if (!save_name_is_safe(target)) {
        io_debugf("switch-saves: unsafe save folder name '%s' from %s", target, dir);
        tally->failed++;
        return;
    }

    char final_path[SAVE_PATH_MAX];
    if (!save_join_path(final_path, sizeof(final_path), SD_SAVES_DIR, target)) {
        io_debugf("switch-saves: path too long for Saves/%s", target);
        tally->failed++;
        return;
    }
    if (save_is_dir(final_path)) {
        io_debugf("switch-saves: Saves/%s already exists, kept (source %s)", target, dir);
        tally->kept++;
        return;
    }

    char tmp_name[SAVE_NAME_MAX];
    if (strlen(target) + 9u > sizeof(tmp_name)) {
        tally->failed++;
        return;
    }
    memcpy(tmp_name, ".import-", 8);
    memcpy(tmp_name + 8, target, strlen(target) + 1u);
    char tmp_path[SAVE_PATH_MAX];
    if (!save_join_path(tmp_path, sizeof(tmp_path), SD_SAVES_DIR, tmp_name)) {
        tally->failed++;
        return;
    }

    save_remove_tree(tmp_path);
    save_ensure_dir(tmp_path);
    if (!save_is_dir(tmp_path)) {
        io_debugf("switch-saves: cannot create %s", tmp_path);
        tally->failed++;
        return;
    }

    save_copy_stats stats = { 0, 0 };
    DIR *d = opendir(dir);
    if (d != NULL) {
        struct dirent *ent;
        while ((ent = readdir(d)) != NULL) {
            if (strcmp(ent->d_name, ".") == 0 || strcmp(ent->d_name, "..") == 0)
                continue;
            char sp[SAVE_PATH_MAX];
            char dp[SAVE_PATH_MAX];
            if (!save_join_path(sp, sizeof(sp), dir, ent->d_name) ||
                !save_join_path(dp, sizeof(dp), tmp_path, ent->d_name))
                continue;
            if (save_is_file(sp))
                (void)save_copy_file(sp, dp, &stats);
        }
        closedir(d);
    }

    if (stats.files == 0) {
        io_debugf("switch-saves: no files copied from %s", dir);
        save_remove_tree(tmp_path);
        tally->failed++;
        return;
    }
    if (rename(tmp_path, final_path) != 0) {
        io_debugf("switch-saves: rename %s -> %s failed (errno=%d)", tmp_path, final_path, errno);
        save_remove_tree(tmp_path);
        tally->failed++;
        return;
    }
    io_debugf("switch-saves: imported save '%s' (%u files, %llu bytes) from %s",
              target, stats.files, stats.bytes, dir);
    tally->imported++;
}

/* Any directory that directly contains SaveGameInfo is a save folder (desktop
 * layout: SaveGameInfo + <farm>_<id> + optional _old/_STARDEWVALLEYSAVETMP
 * variants); otherwise recurse into subdirectories. */
static void save_scan_dir(const char *root, unsigned depth, save_tally *tally)
{
    if (depth > SAVE_SCAN_DEPTH)
        return;
    char info[SAVE_PATH_MAX];
    if (save_join_path(info, sizeof(info), root, "SaveGameInfo") && save_is_file(info)) {
        save_promote_folder(root, tally);
        return;
    }
    DIR *d = opendir(root);
    if (d == NULL)
        return;
    struct dirent *ent;
    while ((ent = readdir(d)) != NULL) {
        if (strcmp(ent->d_name, ".") == 0 || strcmp(ent->d_name, "..") == 0)
            continue;
        char child[SAVE_PATH_MAX];
        if (!save_join_path(child, sizeof(child), root, ent->d_name))
            continue;
        if (save_is_dir(child))
            save_scan_dir(child, depth + 1, tally);
    }
    closedir(d);
}

static bool save_title_is_official(u64 title_id)
{
    for (size_t i = 0; i < sizeof(g_official_title_ids) / sizeof(g_official_title_ids[0]); i++) {
        if (g_official_title_ids[i] == title_id)
            return true;
    }
    return false;
}

static bool save_mount_info(const FsSaveDataInfo *info, FsSaveDataSpaceId space, FsFileSystem *out)
{
    FsSaveDataAttribute attr;
    memset(&attr, 0, sizeof(attr));
    attr.application_id = info->application_id;
    attr.uid = info->uid;
    attr.save_data_type = FsSaveDataType_Account;
    attr.save_data_rank = FsSaveDataRank_Primary;

    Result rc = fsOpenReadOnlySaveDataFileSystem(out, space, &attr);
    io_debugf("switch-saves: fsOpenReadOnlySaveDataFileSystem(tid=%016llx space=%d) -> %08X",
              (unsigned long long)info->application_id, (int)space, rc);
    if (R_SUCCEEDED(rc))
        return true;

    rc = fsOpenSaveDataFileSystem(out, space, &attr);
    io_debugf("switch-saves: fsOpenSaveDataFileSystem(tid=%016llx space=%d) -> %08X",
              (unsigned long long)info->application_id, (int)space, rc);
    return R_SUCCEEDED(rc);
}

/* Mirror the official save data filesystem into SD_MIRROR_DIR. Returns true
 * when at least one file was copied. */
static bool save_mirror_from_console(void)
{
    static const FsSaveDataSpaceId reader_spaces[] = { FsSaveDataSpaceId_All, FsSaveDataSpaceId_User };
    bool mirrored = false;

    for (size_t s = 0; s < sizeof(reader_spaces) / sizeof(reader_spaces[0]) && !mirrored; s++) {
        FsSaveDataInfoReader reader;
        Result rc = fsOpenSaveDataInfoReader(&reader, reader_spaces[s]);
        io_debugf("switch-saves: fsOpenSaveDataInfoReader(%d) -> %08X", (int)reader_spaces[s], rc);
        if (R_FAILED(rc))
            continue;

        unsigned seen = 0;
        unsigned candidates = 0;
        FsSaveDataInfo infos[16];
        for (;;) {
            s64 count = 0;
            rc = fsSaveDataInfoReaderRead(&reader, infos, 16, &count);
            if (R_FAILED(rc) || count <= 0)
                break;
            for (s64 i = 0; i < count && !mirrored; i++) {
                const FsSaveDataInfo *info = &infos[i];
                seen++;
                if (!save_title_is_official(info->application_id))
                    continue;
                candidates++;
                FsSaveDataSpaceId space = (FsSaveDataSpaceId)info->save_data_space_id;
                io_debugf("switch-saves: candidate app=%016llx space=%u type=%u rank=%u index=%u save_data_id=%016llx uid=%016llx%016llx size=%llu",
                          (unsigned long long)info->application_id,
                          (unsigned)info->save_data_space_id, (unsigned)info->save_data_type,
                          (unsigned)info->save_data_rank, (unsigned)info->save_data_index,
                          (unsigned long long)info->save_data_id,
                          (unsigned long long)info->uid.uid[0], (unsigned long long)info->uid.uid[1],
                          (unsigned long long)info->size);
                if (info->save_data_type != FsSaveDataType_Account)
                    continue;
                if (info->save_data_rank != FsSaveDataRank_Primary)
                    continue;
                if (space != FsSaveDataSpaceId_User && space != FsSaveDataSpaceId_SdUser)
                    continue;

                FsFileSystem sdfs;
                if (!save_mount_info(info, space, &sdfs))
                    continue;
                int dev = fsdevMountDevice(SRC_DEVICE, sdfs);
                io_debugf("switch-saves: fsdevMountDevice(%s) -> %d", SRC_DEVICE, dev);
                if (dev < 0)
                    continue;

                save_remove_tree(SD_MIRROR_DIR);
                save_ensure_dir(SD_STAGING_ROOT);
                save_ensure_dir(SD_MIRROR_DIR);
                save_copy_stats stats = { 0, 0 };
                save_copy_tree(SRC_DEVICE ":/", SD_MIRROR_DIR, &stats, 0);
                fsdevUnmountDevice(SRC_DEVICE);
                io_debugf("switch-saves: mirrored official save data: %u files, %llu bytes",
                          stats.files, stats.bytes);
                if (stats.files > 0)
                    mirrored = true;
            }
        }
        fsSaveDataInfoReaderClose(&reader);
        io_debugf("switch-saves: reader %d: %u entries, %u official-title candidate(s)",
                  (int)reader_spaces[s], seen, candidates);
    }
    return mirrored;
}

void switch_saves_import(void)
{
    io_debugf("switch-saves: start");

    save_ensure_dir(SD_HOME_DIR);
    save_ensure_dir(SD_CONFIG_DIR);
    save_ensure_dir(SD_APP_DIR);
    save_ensure_dir(SD_SAVES_DIR);
    save_ensure_dir(SD_STAGING_ROOT);

    bool mirrored = save_mirror_from_console();

    save_tally tally = { 0, 0, 0 };
    if (save_is_dir(SD_MIRROR_DIR))
        save_scan_dir(SD_MIRROR_DIR, 0, &tally);
    if (save_is_dir(SD_IMPORT_DIR))
        save_scan_dir(SD_IMPORT_DIR, 0, &tally);

    io_debugf("switch-saves: done (console mirror=%s, imported=%u, kept=%u, failed=%u)",
              mirrored ? "yes" : "no", tally.imported, tally.kept, tally.failed);
}
```

### 4.3 `src/native/Makefile` change

```diff
-LAUNCHER_SOURCES := main.c
+LAUNCHER_SOURCES := main.c switch_saves.c
```

(Compiled by the existing `$(LAUNCHER_OBJS)` rule with `$(LAUNCHER_CFLAGS)` = `-g -O2 -std=gnu17
-ffunction-sections -fdata-sections -march=armv8-a+crc+crypto -mtune=cortex-a57 -mtp=soft -fPIE -Wall -Wextra
-Wpedantic`; `-I$(NATIVE_DIR)` lets `"shared/io_util.h"` and `"switch_saves.h"` resolve.)

### 4.4 `src/native/main.c` change (343-line file at design time; 351 lines after the patch)

```diff
 #include "core.h"
+#include "switch_saves.h"
@@
     /* NSP builds: romfs:/Content -> STARDEWMAPI_NX_CONTENT_ROOT + SD manifest mirror. */
     launcher_mirror_romfs_content_manifest();
 
+    /*
+     * Read-only import of the official Stardew Valley save data into the
+     * desktop-layout Saves folder (sdmc:/switch/StardewMAPI-nx/home/.config/StardewValley/Saves)
+     * before Mono starts. Logs to launcher.log via io_debugf(); never fatal.
+     */
+    switch_saves_import();
+
     /*
      * Make the trimmed RomFS DLLs resolvable after the cwd moves to the SD
```

---

## 5. Compile check in the pinned toolchain image

Scratch: `C:\Users\DreadLord\AppData\Local\Temp\opencode\saves-research\` (`src/switch_saves.{c,h}`,
`patched/main.c` = current `main.c` + the §4.4 patch, `patched/mono_aot_modules.h` empty stub,
`compile-check.sh`, `compile-check-xtrace.log` (full `bash -x` run: both `rc=0`, sizes, symbol lists),
`libnx-symbols.log`). Command:

```powershell
docker run --rm --platform linux/amd64 --entrypoint /bin/bash `
  -v "C:/Users/DreadLord/Downloads/Nintendo/StardewMAPI-nx:/repo:ro" `
  -v "C:/Users/DreadLord/AppData/Local/Temp/opencode/saves-research:/work:ro" `
  stardewmapi-nx-toolchain:20260219-rel3 /work/compile-check.sh
```

with `aarch64-none-elf-gcc (devkitA64) 15.2.0`, flags `-g -O2 -std=gnu17 -ffunction-sections -fdata-sections
-march=armv8-a+crc+crypto -mtune=cortex-a57 -mtp=soft -fPIE -D__SWITCH__ -DU_DISABLE_RENAMING=1
-DDLSHIM_DISABLE=1 -Wall -Wextra -Wpedantic -Werror`, include paths `-I/repo/src/native -I/repo/src/native/shared
-I/work/patched -I/work/src -isystem <mono headers> -isystem /opt/devkitpro/libnx/include`:

| Check | Result |
|---|---|
| `switch_saves.c` compiled to object | **rc=0**, 0 warnings under `-Werror`; `.text` 6,478 B, `.data` 0, `.bss` 32,768 B |
| patched `main.c` compiled to object | **rc=0**, 0 warnings under `-Werror`; `.text` 3,217 B, `.data` 80 B |
| undefined symbols of `switch_saves.o` | newlib/stdio (`fopen`, `fread`, `fwrite`, `fclose`, `opendir`, `readdir`, `closedir`, `stat`, `mkdir`, `remove`, `rmdir`, `rename`, `__errno`, `memcpy`, `strlen`, `strcmp`, `strcpy`, `strchr`, `strrchr`), `io_debugf`, and `fsOpenSaveDataInfoReader`, `fsSaveDataInfoReaderRead`, `fsSaveDataInfoReaderClose`, `fsOpenReadOnlySaveDataFileSystem`, `fsOpenSaveDataFileSystem`, `fsdevMountDevice`, `fsdevUnmountDevice` |
| libnx.a definitions (toolchain image `libnx.a` 26,759,124 B, dated 2026-02-04) | all present: `fsOpenSaveDataInfoReader`, `fsOpenSaveDataInfoReaderWithFilter`, `fsSaveDataInfoReaderRead`, `fsSaveDataInfoReaderClose`, `fsOpenSaveDataFileSystem`, `fsOpenSaveDataFileSystemBySystemSaveDataId`, `fsOpenReadOnlySaveDataFileSystem`, `fsOpen_SaveDataReadOnly`, `fsdevMountDevice`, `fsdevMountSaveDataReadOnly`, `fsdevUnmountDevice`, `fsFsClose` |

Not checked here: linking the whole game NRO (needs the full AOT objects + mgruntime/Vulkan inputs; no new
external symbols beyond libnx/newlib are required) and runtime behaviour on hardware (next section). The module
cannot be run in NeXium against real save data (NeXium's NAND save-data emulation is a per-directory synthetic
map, `docs/research/nexium.md` §4.3, and a directly booted NRO has no save data), but the SD fallback scanner and
the game-side parse/load can be exercised in NeXium by placing an export in the emulated SD.

---

## 6. Hardware test plan (user's Switch V2 Mariko, HOS 23.6.0, UltraNX 3.1 R4)

**Safety first — back up the official save data before anything else** (nothing in this design writes to it, but
a backup makes the test risk-free):

1. Boot UltraNX/Atmosphère. Open **DBI** (already in the UltraNX package; `saves` in DBI's menu / `7: Saves`,
   `SavesFolder=sdmc:/DBIsaves/`) and back up Stardew Valley's save data for the user to `sdmc:/DBIsaves/`
   (or use JKSV to export to the SD card). Confirm the backup folder is non-empty, then copy it to the PC for
   inspection.
2. **Check 0 — the saves path the game actually writes.** In MTP/DBI look at the SD card: the hardware run 2
   created `Saves/qwert_457438077` and `Saves/asws_457438391`. Confirm they are under
   `sdmc:/switch/StardewMAPI-nx/home/.config/StardewValley/Saves/` (expected from `Program.GetSavesFolder()` →
   `XDG_CONFIG_HOME`). If they are under `sdmc:/switch/StardewMAPI-nx/home/.local/share/StardewValley/Saves/` instead, change
   `SD_APP_DIR` in `switch_saves.c` to the `.local/share/StardewValley` path before the next step (`SwitchHostPaths.SavesPath`
   uses that path for the SMAPI host constant; see §1.4).
3. **Check 1 — launcher log, direct mount.** Copy the NRO (re-linked with `switch_saves.c`) to the SD and launch it
   via hbmenu title takeover (same procedure as `vanilla-nro-bringup-v5.md` §3). Read
   `sdmc:/switch/StardewMAPI-nx/logs/launcher.log` (`tools/mtp-tool ls --path sdmc:/switch/StardewMAPI-nx/logs` / DBI MTP / `mtp-read.ps1`)
   and look for the `switch-saves:` block:
   * `fsOpenSaveDataInfoReader(-1) -> 00000000` (or the `User` retry),
   * `candidate app=0100e65002bb8000 space=1 type=1 rank=0 …` (should appear 1× per console user that played the
     official game; JP title `01009df004cbc000` for the JP release),
   * `fsOpenReadOnlySaveDataFileSystem(tid=… space=1) -> 00000000` and `fsdevMountDevice(stardofficial) -> <n ≥ 0>`,
   * `mirrored official save data: N files, B bytes` with N > 0,
   * `imported save '<farm>_<id>' (K files, B bytes) from sdmc:/switch/StardewMAPI-nx/official-save-data/…`,
   * `done (console mirror=yes, imported=1, kept=0, failed=0)`.
   If a `Result` is non-zero: record it (it tells whether it is the info reader, the open, or the mount that the
   CFW refused) and continue with the fallback test (Check 5).
4. **Check 2 — layout discovery (answers the open question).** List `sdmc:/switch/StardewMAPI-nx/official-save-data/` over MTP
   (`sdmc:/switch/StardewMAPI-nx/official-save-data/Saves/...` vs `sdmc:/switch/StardewMAPI-nx/official-save-data/<farm>_<id>/...` vs
   `sdmc:/switch/StardewMAPI-nx/official-save-data/SaveGameInfo`). Record the tree in this document's table and compare
   `SaveGameInfo`'s first bytes (`<?xml version="1.0" encoding="utf-8"?>`/`"utf-16"`, `<Farmer …>`) with a desktop
   save.
5. **Check 3 — game load + save + reload.** Launch the game: the Load menu should list the imported farm(s) with
   farmer name/farm name/money and the folder `<farm>_<id>`. Load it (watch for `ErrorLogs/` under
   `sdmc:/switch/StardewMAPI-nx/home/.local/share/StardewValley/ErrorLogs/` if `SaveGameInfo`/`SaveGame` parsing fails — known
   AOT serializer risk, see §7), save in-game, quit, relaunch: the save is still listed from the SD
   copy, and the launcher log now says `Saves/<farm>_<id> already exists, kept …` (first import wins).
6. **Check 4 — official save untouched.** Re-run the DBI backup (or compare the save data's timestamps / the
   mirror) after the test: the console save data must be unchanged (the launcher only opened it read-only and
   never committed; the official game was not started). Also confirm the mirror's files match the backup.
7. **Check 5 — SD fallback import folder.** Rename `sdmc:/switch/StardewMAPI-nx/home/.config/StardewValley/Saves` to `Saves.bak`
   (or use a fresh NRO copy), put the DBI/JKSV export (any depth) into
   `sdmc:/switch/StardewMAPI-nx/saves-import/`, launch: the log should show `imported save '<name>' … from
   sdmc:/switch/StardewMAPI-nx/saves-import/…` even with `console mirror=no`; the Load menu lists the farm;
   restore `Saves.bak` (rename back) afterwards.
8. **Check 6 (optional, no console needed) — NeXium.** In the isolated `NEXIUM_DATA_ROOT`, put an export in
   `sdmc/switch/StardewMAPI-nx/saves-import/` and boot the NRO: the launcher logs `fsOpenSaveDataInfoReader(…)`
   failing or returning 0 entries (`console mirror=no`) and still imports from the fallback folder; the game's Load
   menu then parses the save (`XmlSerializer` reflection reader) — this exercises the format path on the emulator.

---

## 7. Risks, unknowns and open questions

1. **CFW permission for a homebrew NRO to open the official title's save data** (highest risk): expected to work
   on Atmosphère (DBI in this same package does it), but not proven for a *title-takeover hbmenu NRO* on HOS
   23.6 + Atmosphère 1.12.3 until Check 1. Mitigation: fallback folder (works with any SD export), and the log
   gives the exact failing call's `Result`.
2. **Exact console save layout** (`save:/SaveGameInfo` root vs `save:/Saves/<farm>_<id>` vs `save:/<farm>_<id>`):
   handled by content-based detection; Check 2 records the real layout. Sub-case: if the save data root *is* a
   single save folder, the root has `SaveGameInfo` plus `<farm>_<id>` and the target name is taken from the main
   save file — if for some reason it cannot be found, a `save_find_main_file` fallback picks the directory base
   name; for the root that would be `official-save-data` (still listed; rename later if cosmetic).
3. **Saves path in our build** (`.config` vs `.local/share`): derived here from the decompiled game IL + mono-nx
   BCL (`ApplicationData` → `XDG_CONFIG_HOME`) and confirmed on NeXium (`startup_preferences` is written under
   `sdmc:/switch/StardewMAPI-nx/home/.config/StardewValley/`, §10). `SwitchHostPaths.SavesPath` was aligned to
   `/switch/StardewMAPI-nx/home/.config/StardewValley/Saves`; hardware check 0 still records where hardware run 2's saves are
   (if they turn out to be under `.local/share`, change `SD_APP_DIR` in `switch_saves.c`).
4. **AOT `XmlSerializer` with real official save data**: `docs/research/xmlserializer-aot.md` proved the
   reflection serializer works for Stardew-shaped types and hardware run 2 listed saves written by our build, but
   saving crashed in `ReflectionXmlSerializationWriter.WriteStructMethod` → `Inventory.WriteXml` /
   `SaveSerializer.Serialize<Item>` (initial-plan line 62, `aot-runtime-hazards.md:466-535`). Loading an official
   1.6.15 save exercises the **reader** on a larger, real object graph (`FindSaveGames` reads `SaveGameInfo`
   first, then `SaveGame.Load` reads `SaveGame`); failures will land in `ErrorLogs` and must be triaged as
   serializer/AOT defects, not import defects (the file is already in the right place if it is listed or if the
   error mentions parsing). Older official saves (1.5.x/older 1.6.x) additionally run `SaveMigrator` (old-save
   path, includes a lazy `XmlSerializer(Type, Type[])` for `SaveMigrator_1_6`).
5. **Save-data ownership / lock**: the official game must not be running (HOS gives the owning process exclusive
   save-data access; a suspended official game could make the open fail) — launch the homebrew build from a clean
   state.
6. **Which NAND holds the save**: sysMMC vs emuMMC. The import reads the NAND the CFW booted. If the user's
   eShop save is only on sysNAND and they boot CFW from emuMMC created before the save existed, the save list
   is empty — boot sysMMC CFW, or copy the save via DBI/JKSV into the fallback folder.
7. **Region/edition title ids**: Global `0100E65002BB8000` + JP `01009DF004CBC000` are in the table; any other
   regional id (not known to exist for Stardew) can be added to `g_official_title_ids`.
8. **No web access this session**: JKSV/Checkpoint/Atmosphère sources and wiki pages could not be cited; the
   claims marked *(knowledge)* should be confirmed against Atmosphere's `fsp-srv` source/docs when online.
9. **`startup_preferences`** of the official save data is mirrored but not imported; our build keeps its own
   (`sdmc:/switch/StardewMAPI-nx/home/.config/StardewValley/startup_preferences`). If the user wants the official options
   (language etc.), an explicit copy of `official-save-data/startup_preferences` (if present at the mirror root)
   over that file when absent is a small optional addition — schema is the same `StartupPreferences` class, but
   this was left out of the first cut to keep the import to saves only.
10. **Import folder location**: `sdmc:/switch/StardewMAPI-nx/saves-import/` is intentionally next to the NRO/log
    folder the user already uses; the launcher does not create it (so its presence is entirely up to the user).

---

## 8. Follow-up implementation checklist

- [x] Add `src/native/switch_saves.h` + `src/native/switch_saves.c` (as in §4.1–4.2; the committed file adds a
      reader-read error log line and `(void)fsdevUnmountDevice(...)`, see §10).
- [x] `src/native/Makefile`: `LAUNCHER_SOURCES := main.c switch_saves.c`.
- [x] `src/native/main.c`: `#include "switch_saves.h"` and `switch_saves_import();` after
      `launcher_mirror_romfs_content_manifest();` (now line 262).
- [x] `src/StardewMAPI.Nx.Host/SwitchHostPaths.cs`: `SavesPath` aligned to
      `/switch/StardewMAPI-nx/home/.config/StardewValley/Saves` (+ `tests/StardewMAPI.Nx.Baking.Tests/BootstrapTests.cs`
      expectations). SMAPI's `Constants.SavesPath` (save-folder lookup, SaveBackup mod) now follows the game's
      folder; `DataPath` (`XDG_DATA_HOME`), `LogDir`, `ModsPath`, `ContentPath` unchanged.
- [ ] Update `src/native/README.md` (file list/contract note), `scripts/README.md:233` ("compiles `main.c` +
      `shared/`") and the user-facing README (import folder) — not part of the implementation scope; still open.
- [x] Compile-check in `stardewmapi-nx-toolchain:20260219-rel3` (Makefile flags `-std=gnu17` and `-std=gnu11`,
      `-Wall -Wextra -Wpedantic -Werror`): 0 warnings; libnx symbols present. Re-link of the bringup-v5 AOT set in
      a temp copy: 0 warnings, 0 undefined symbols; NeXium boot with a fake fallback import folder: import +
      idempotent skip work, game reaches the title loop (§10).
- [ ] Hardware run: Checks 0–5 of §6; record the `switch-saves:` log, the real `official-save-data/` layout, the
      load/save/reload result and any `ErrorLogs` in `docs/research/switch-save-compat.md` (append a results
      section) — and fix `SD_APP_DIR` if Check 0 shows `.local/share`.
- [ ] Triage any save-load `ErrorLogs` as serializer/AOT issues (existing hardware defect family), not as import
      failures.
- [ ] Optional later: two-way export (homebrew save → official save data) behind an explicit user action; copy
      `startup_preferences` if absent; list/mirror callable from a menu/hotkey.

---

## 9. Evidence trail (all outside the repo unless noted)

| Item | Path |
|---|---|
| Scratch root | `C:\Users\DreadLord\AppData\Local\Temp\opencode\saves-research\` |
| Proposed sources + patched main | `saves-research\src\switch_saves.{c,h}`, `saves-research\patched\main.c`, `patched\mono_aot_modules.h`, `patch_main.py` |
| Compile check | `saves-research\compile-check.sh`, `compile-check-xtrace.log`, `libnx-symbols.log` (also `symcheck.sh`) |
| Official update NSP unpacked (PFS0 + exefs) | `saves-research\official\pfs0\` (`d11817aed845099f66eac23f95545d78.nca`, tickets), `official\pfs0base\`, `official\exefs_try\` (`main`, `main.npdm`, `rtld`, `sdk`), `official\exefs_try\main.uncompressed` (210,275,880 B), `official\npdm.json`, `official\main.utf16.txt` (UTF-16LE strings with offsets), `official\base-romfs-list.txt` |
| Patched hactool (prints BKTR mismatch instead of aborting) | `saves-research\hactool-patch\` (`nca.c` patched; built with devkitPro msys2 gcc) |
| UltraNX 3.1 R4 package extracts | `saves-research\ultranx\` (`switch_DBI_DBI.nro`, `switch_DBI_dbi.config`, `switch_DBI_dbi.locations`, `atmosphere_package3`, `atmosphere_hbl.nsp`, `atmosphere_config_override_config.ini`, `hbmenu.nro`, `exosphere.ini`) from `temp\opencode\nsp\ultranx\Ultra.zip` |
| libnx headers/source | toolchain image `/opt/devkitpro/libnx/include/switch/services/fs.h`, `.../runtime/devices/fs_dev.h`, `.../switch.h`, `/opt/devkitpro/libnx/lib/libnx.a`; local checkout `temp\opencode\libnx` (commit `846b36e`, 2026-12-07) `nx/source/services/fs.c`, `nx/source/runtime/init.c`, `nx/source/runtime/devices/fs_dev.c` |
| Decompiled mono-nx BCL | `saves-research\ilspy-Environment.cs` (`ilspycmd 11.2` on `temp\opencode\xml-probe\sdk-dlls\System.Private.CoreLib.libnx.dll`) |
| Desktop game decompile | `temp\opencode\re\StardewValley.il` (UTF-16LE), `temp\opencode\nsp\decomp\StardewValley.Program.cs`, `temp\opencode\re\type_StardewValley_SaveSerialization_SaveSerializer.cs` |
| Repo docs used | `docs\research\xmlserializer-aot.md`, `vanilla-nro-bringup-v5.md`, `nexium.md` §4.3, `switch-assets-input.md` §3, `nsp-implementation.md`, `nsp-packaging.md`, `smapi-bootstrap.md`, `aot-runtime-hazards.md`, `docs\plans\2026-12-19-initial-plan.md` |
| Repo files referenced | `src\native\main.c` (343-line design-time version; 351 lines with the call), `src\native\Makefile:194`, `src\native\shared\io_util.h`, `src\StardewMAPI.Nx.Host\SwitchHostPaths.cs` (`SavesPath`, line 60 before / 66 after the fix), `README.md:138`, `external\Switch-Smapi\tools\install.py:36,73`, `package_mod.py:50-51` |
| Hardware baseline | `temp\opencode\bringup-hw1\sd\launcher.log`, `sd\startup_preferences`, `sd2\launcher.log`, `sd2\asdfg_457438077_142000.txt` |


---

## 10. Implementation (2026-12-20)

**Status: implemented in the repo, compile-checked and linked in the pinned toolchain, exercised in NeXium
(fallback path and idempotent re-run); hardware checks 0–5 pending.** No commit/push; no SD/MTP access; no game
files added to the repo.

### 10.1 Changes

| File | Change |
|---|---|
| `src/native/switch_saves.h` (new) | declares `void switch_saves_import(void);` |
| `src/native/switch_saves.c` (new) | the launcher import module (same logic as §4.2; the committed file is the final code): info reader (`All`, then `User`) → official title match (`0100E65002BB8000` Global, `01009DF004CBC000` Japan — base application ids, not the `…BB8800` update id) → `fsOpenReadOnlySaveDataFileSystem` (fallback `fsOpenSaveDataFileSystem`) → `fsdevMountDevice("stardofficial", fs)` → fresh mirror to `sdmc:/switch/StardewMAPI-nx/official-save-data/` → `fsdevUnmountDevice`; scan mirror + `sdmc:/switch/StardewMAPI-nx/saves-import/` for directories containing `SaveGameInfo`; copy each into `Saves/.import-<name>/` then `rename` to `sdmc:/switch/StardewMAPI-nx/home/.config/StardewValley/Saves/<name>/` (existing target kept); logs `switch-saves: …` via `io_debugf`; every `Result` logged, never aborts; the mounted official save data is only read. Delta vs the §4.2 listing: a failed `fsSaveDataInfoReaderRead` is logged (`switch-saves: fsSaveDataInfoReaderRead -> %08X`), `fsdevUnmountDevice` result explicitly discarded (`(void)`), title-id variants documented in the file header |
| `src/native/main.c` | `#include "switch_saves.h"` after `#include "core.h"`; `switch_saves_import();` right after `launcher_mirror_romfs_content_manifest();` (now line 262; file 351 lines), before `mono_set_assemblies_path` / `mono_jit_init`; the NSP content-root hook is preserved |
| `src/native/Makefile` | `LAUNCHER_SOURCES := main.c switch_saves.c` (line 194) |
| `src/StardewMAPI.Nx.Host/SwitchHostPaths.cs` | `SavesPath` = `/switch/StardewMAPI-nx/home/.config/StardewValley/Saves` (was `.local/share/…`); remarks/XmlDoc updated (`ApplicationData`/`XDG_CONFIG_HOME` = the game's `Saves` + `startup_preferences`; `DataPath` = `LocalApplicationData`/`XDG_DATA_HOME` for ErrorLogs/SMAPI data); `DataPath`, `LogDir`, `ModsPath`, `ContentPath` logic unchanged |
| `tests/StardewMAPI.Nx.Baking.Tests/BootstrapTests.cs` | 4 `SavesPath` expectations updated to `/switch/StardewMAPI-nx/home/.config/StardewValley/Saves` (lines 85, 258, 303, 325) |
| `docs/research/switch-save-compat.md` | this section; §1.4, §7 item 3 and §8 updated |

`SwitchHostPaths.SavesPath` feeds `SwitchPlatformHost.SavesPath` → `IPlatformHost.SavesPath` → SMAPI's
`Constants.SavesPath` (save-folder lookup in `Constants.GetSaveFolder()` and the SaveBackup mod); the host now
reports the folder the game itself scans, while `DataPath` stays the `XDG_DATA_HOME` folder used for ErrorLogs and
SMAPI data.

### 10.2 Compile check (pinned toolchain image)

Scratch `saves-research\impl\` (`compile-check.sh`, `compile-check.log`, `out\*.o`, `stub\mono_aot_modules.h` =
empty stub for the generated AOT header). Command (repo read-only, objects written to `/work/out`):

```powershell
docker run --rm --platform linux/amd64 --entrypoint /bin/bash `
  -v "C:/Users/DreadLord/Downloads/Nintendo/StardewMAPI-nx:/repo:ro" `
  -v "C:/Users/DreadLord/AppData/Local/Temp/opencode/saves-research/impl:/work" `
  stardewmapi-nx-toolchain:20260219-rel3 /work/compile-check.sh
```

`aarch64-none-elf-gcc (devkitA64) 15.2.0`, flags `-g -O2 -ffunction-sections -fdata-sections
-march=armv8-a+crc+crypto -mtune=cortex-a57 -mtp=soft -fPIE -D__SWITCH__ -DU_DISABLE_RENAMING=1
-DDLSHIM_DISABLE=1 -Wall -Wextra -Wpedantic -Werror` plus the Makefile include paths (`-I/repo/src/native
-I/repo/src/native/shared -I/repo/src/native/shared/third_party/ini`, mono, libnx, portlibs):

| Pass | Result |
|---|---|
| `switch_saves.c`, `-std=gnu17` (Makefile flags) | **rc=0**, 0 warnings; `.text` 6,542 B, `.data` 0, `.bss` 32,768 B |
| `main.c`, `-std=gnu17` | **rc=0**, 0 warnings; `.text` 3,217 B, `.data` 80 B |
| `switch_saves.c`, `-std=gnu11` | **rc=0**, 0 warnings |
| `main.c`, `-std=gnu11` | **rc=0**, 0 warnings |

Undefined symbols of `switch_saves.o`: newlib/stdio + `io_debugf` + `fsOpenSaveDataInfoReader`,
`fsSaveDataInfoReaderRead`, `fsSaveDataInfoReaderClose`, `fsOpenReadOnlySaveDataFileSystem`,
`fsOpenSaveDataFileSystem`, `fsdevMountDevice`, `fsdevUnmountDevice` — all 7 FS symbols are defined in the image's
`libnx.a` (`/opt/devkitpro/libnx/lib/libnx.a`, 26,759,124 B, 2026-02-04); `main.o` only adds `switch_saves_import`
(defined in `switch_saves.o`).

### 10.3 Link + NeXium boot (temp copy of `bringup-v5`; nothing in `bringup-v5` or repo outputs touched)

* `saves-research\linktest\work` = copy of `bringup-v5\work` (v5 AOT/patch/prepare/link inputs); `run-link.sh` runs
  `scripts/stage_link.sh` in the toolchain image with the v5 env (`MGRUNTIME_LIB_DIR=/inputs/mgruntime`,
  `MGRUNTIME_INCLUDE_DIR=/inputs/mgruntime/include`, `VULKAN_LIB_DIR=/inputs/turbo/lib`,
  `VULKAN_HEADERS_DIR=/inputs/vulkan-headers`, `DEFAULT_ASSEMBLY="/Stardew Valley.dll"`,
  `LAUNCHER_LOG=sdmc:/switch/StardewMAPI-nx/logs/launcher.log`, `EXTRA_SOURCES=/inputs/turbo/stubs/switch_elf_stubs.c`,
  `--version 0.1.0-save-import-linktest`; inputs mounted read-only from `bringup-v5\inputs`).
* Result (`saves-research\linktest\link.log`): `stage_link rc=0`; `switch_saves.o` compiled and linked next to
  `main.o` (`/workdir/build/link/build/obj/switch_saves.o`), 0 compiler warnings; the ELF exports
  `000000000009b860 T switch_saves_import`, `nm -u` = 0 undefined; **NRO 234,909,392 B, SHA-256
  `ede62052a1ff1730b066ecad8fa82a362e13b96ad1d9babe0d3b6a584e261fe0`** (this link uses the v5 `work` inputs with the
  current launcher; it is a link test, not a release artifact).
* NeXium 0.1.0 (patched `nexium-mem\nexium-patched-dynarmic.exe`, isolated data root
  `saves-research\linktest\nexium-data` = copy of `bringup-v5\nexium-data` with a synthetic fallback export added,
  harness `bringup-v5\scripts\boot_v5.ps1`, logs `saves-research\linktest\boot\nexium-saveimport*.log` and
  `launcher-saveimport*.log`):
  * **Run 1** (`-Tag saveimport -WaitSeconds 100`; fake export at
    `sdmc/switch/StardewMAPI-nx/saves-import/JKSV/Stardew Valley/Profile0/20261220-120000/Farm_457438077/` with
    `SaveGameInfo`, `Farm_457438077`, `Farm_457438077_old`): `switch-saves: fsOpenSaveDataInfoReader(-1) ->
    00000000` → `fsSaveDataInfoReaderRead -> 00000001` (NeXium's synthetic NAND has no save entries; logged and
    handled) → `reader -1: 0 entries, 0 official-title candidate(s)` → same for space `1` →
    `imported save 'Farm_457438077' (3 files, 78 bytes) from sdmc:/switch/StardewMAPI-nx/saves-import/JKSV/…` →
    `done (console mirror=no, imported=1, kept=0, failed=0)`. SD afterwards:
    `sdmc/switch/StardewMAPI-nx/home/.config/StardewValley/Saves/Farm_457438077/{SaveGameInfo, Farm_457438077,
    Farm_457438077_old}` (no `.import-*` left, no `official-save-data/` created); the game wrote
    `startup_preferences` into the same `.config/StardewValley` folder; game reached the title loop (4,500 presents
    at 60 Hz over 100 s, 0 error-ish lines, no `ErrorLogs/`).
  * **Run 2** (`-Tag saveimport2 -WaitSeconds 25`, same SD): `Saves/Farm_457438077 already exists, kept (source …)`
    → `done (console mirror=no, imported=0, kept=1, failed=0)`; Saves tree unchanged.
  * The real console save-data path (`fsp-srv`, official title) is **not** exercised by NeXium; that stays on
    hardware Checks 0–5 of §6.

### 10.4 Tests

| Check | Result |
|---|---|
| `dotnet test tests\StardewMAPI.Nx.Baking.Tests\StardewMAPI.Nx.Baking.Tests.csproj -c Release` | **77 passed, 0 failed, 0 skipped** |
| `dotnet build src\StardewMAPI.Nx.Host\StardewMAPI.Nx.Host.csproj -c Release` (real no-JIT SMAPI DLL present) | **0 warnings, 0 errors** (`TreatWarningsAsErrors`, XML docs generated) |

### 10.5 Remaining (hardware + optional)

* Hardware Checks 0–5 of §6 (back up via DBI first; confirm the saves path, read the `switch-saves:` block in
  `sdmc:/switch/StardewMAPI-nx/logs/launcher.log`, record the real `official-save-data/` layout, load/save/reload, official save
  unchanged, fallback folder). Append a results subsection here.
* Out of scope of the implementation, still open: README / `scripts/README.md:233` wording for `switch_saves.c`
  and the `saves-import/` folder; optional two-way export / `startup_preferences` import.
* Link/NeXium evidence: `saves-research\impl\compile-check.log`, `saves-research\linktest\link.log`,
  `saves-research\linktest\boot\nexium-saveimport.log`, `saves-research\linktest\nexium-data\sdmc\stardew\logs\launcher.log`.


---

## 11. Addendum (2026-12-21): official Switch main save file is zlib-compressed — the import inflates it

**Status: fixed in the repo (`src/native/switch_saves.c`, `src/native/Makefile`); compile-checked, host-tested
against the real official files, link-tested and NeXium-booted; hardware re-test pending.** No commit/push; no
SD/MTP; no game files in the repo.

### 11.1 Hardware evidence (first console import test, `bringup-hw1\sd3\launcher.log`)

The first hardware run of the implemented import worked as designed: the read-only mount of the official save data
(`0100e65002bb8000`, space 1, account uid `10000005e4c54d88403c08c9f68b0fa1`, save_data_id `0x77`, size
67,698,688) succeeded, 3 files (196,513 B) were mirrored, and the import reported
`imported save 'Deepland_457105222' (2 files, 187612 bytes) from sdmc:/switch/StardewMAPI-nx/official-save-data/Deepland_457105222`.
Loading that save failed because the desktop loader expects plain XML while

* the official **main save file** `Deepland_457105222` (120,045 B; copied to
  `...\opencode\hw3-saves\official-save\Deepland_457105222`) starts with `78 9C` — it is a **zlib stream**
  (RFC 1950). `zlib.decompress` gives **3,511,691 B** starting `EF BB BF 3C 3F 78 6D 6C 20 …`
  (`<?xml version="1.0" encoding="utf-8"?><SaveGame xmlns:xsd=…`) and ending
  `<gameVersion>1.6.15</gameVersion></SaveGame>`;
* `SaveGameInfo` (67,567 B) is **plain XML** (`EF BB BF` BOM + `<?xml …><Farmer …>`), which is why the Load menu
  could list the save while opening it failed.

So the Switch port compresses only the main save file (the XML comes from the same `SaveGame` sgen writer, then
zlib-deflated on save). Our build's own saves (`...\hw3-saves\new-save\sdfghjkl_457467913`, 3,066,741 B) are plain
XML with the UTF-8 BOM and must keep loading unchanged.

The same log also settles the layout question of §1.3/§7: the console layout is
`save:/<farm>_<id>/{SaveGameInfo,<farm>_<id>}` (the mirror root holds one more file, 8,901 B, outside the save
folder — likely `startup_preferences`). Hardware checks 1 and 2 are therefore answered; check 3 failed on the
compressed file, which this addendum fixes.

### 11.2 Change

`src/native/switch_saves.c` (only file with logic changes; `switch_saves.h` and `main.c` untouched):

* `save_is_xml_magic()` — plain XML detection: optional UTF-8 BOM (`EF BB BF`), then `<?xml`.
* `save_is_zlib_header()` — zlib header detection per RFC 1950: CM = 8 (deflate), CINFO ≤ 7, FDICT clear and
  FCHECK `((CMF << 8) | FLG) % 31 == 0` (the familiar `78 01` / `78 5E` / `78 9C` / `78 DA`; the official file is
  `78 9C`).
* `save_inflate_file()` — streaming inflate with zlib (`inflateInit` / `inflate` / `inflateEnd`) from the source
  file into a `malloc`'d buffer that starts at 256 KiB, doubles on demand and is capped at **64 MiB**
  (`SAVE_INFLATE_MAX`); logs and fails cleanly on read errors, bad/truncated streams, allocation failure and
  over-cap output.
* `save_write_buffer()` — writes the inflated bytes to the staged destination (removes a partial file on failure).
* `save_import_file()` — per-file policy: plain XML → raw copy; zlib stream → inflate, and only if the result
  starts with XML (`save_is_xml_magic`) write the inflated XML, else copy raw; any inflate failure → log and copy
  the raw file (the game will reject that file, but the import never aborts). One
  `switch-saves: file <name>: …` log line per file.
* `save_promote_folder()` — now stages exactly two files: `SaveGameInfo` and the main save file `<target>`, both
  through `save_import_file()` (a compressed `SaveGameInfo` would be inflated too); every other entry in the save
  folder (backups `_old`, `*_STARDEWVALLEYSAVETMP`, `SaveGameInfo_old`, stray files) is **not copied** and counted
  in `switch-saves: skipped N extra file(s) …`. The `.import-<name>/` → `rename` promotion, the first-import-wins
  rule (`Saves/<name>` exists → kept) and the mirror are unchanged.
* `switch_saves_import()` — creates `sdmc:/switch/StardewMAPI-nx` (`SD_STAGING_ROOT`) before the `.config` tree, so the module no
  longer relies on `launcher_ensure_sdmc_log_dirs()` having created the parent first (found by the host test).

`src/native/Makefile` (zlib linkage): devkitPro `portlibs/switch` ships zlib 1.3.1
(`/opt/devkitpro/portlibs/switch/include/zlib.h`, `lib/libz.a`; the header is already on the include path through
`-isystem $(PORTLIBS)/include`). New variable `PORTLIB_ZLIB := $(PORTLIBS)/lib/libz.a` is placed in the link group
**before `$(MONO_LIBS)`** (which contains the mono zlib-ng archive `$(ZLIB_LIB)`), so the launcher and mono use one
zlib implementation: in the link map `inflateInit_`/`inflate`/`inflateEnd`/`zlibVersion` resolve to
`/opt/devkitpro/portlibs/switch/lib/libz.a` (`inflate.o`, `inffast.o`, `inftrees.o`, `zutil.o`, `adler32.o`,
`crc32.o`), the zlib-ng archive appears only as `LOAD` (no member pulled, 0 `zng_*` symbols in the ELF).

### 11.3 Verification

* **Python baseline** (`saves-research\zlib\zlib_check.py`, inputs copied to `saves-research\zlib\input\`):
  `zlib.decompress(Deepland_457105222)` → 3,511,691 B, head `EF BB BF 3C 3F 78 6D 6C 20 76 65 72 73 69 6F 6E`,
  tail `…<gameVersion>1.6.15</gameVersion></SaveGame>`, crc32 `0c5b526b`; XML parse OK (root `SaveGame`, 81
  children, `gameVersion` `1.6.15`, `player/name` masked in the user's copy).
* **Compile check** (`saves-research\zlib\compile-check.sh`, same flags/includes as §10.2, `-Werror`):
  `switch_saves.c` `-std=gnu17` **rc=0**, 0 warnings (`.text` 9,504 B, `.data` 0, `.bss` 49,152 B); `-std=gnu11`
  **rc=0**, 0 warnings; `main.c` `-std=gnu17` rc=0. Undefined symbols of `switch_saves.o` add `inflate`,
  `inflateInit_`, `inflateEnd` (all defined in portlibs `libz.a`) plus `malloc`, `realloc`, `free` (newlib).
* **Host test of the real module** (`saves-research\zlib\host_test.c` `#include`s `src\native\switch_saves.c` with
  a stub `<switch.h>`; x86_64 gcc in the toolchain image; `saves-research\zlib\host-test.log`):
  * `Deepland_457105222` → `zlib inflated to 3511691 bytes, XML written`;
  * `official_SaveGameInfo` → `plain XML, copied`; new-save main → `plain XML, copied`;
  * truncated zlib (first 1,500 B) → `inflate failed (-5) after 3783 bytes`, `raw fallback copied`;
  * garbage → `not XML or zlib, copying raw`;
  * C output byte-identical to Python's `zlib.decompress` (sha256
    `d3da591677a8db2c425b034b984c041316507e5b11fb7036a094dd3c2861977a`) and parses as XML (`SaveGame`).
  * Full promotion path (`saves-research\zlib\host-promote.sh`, fallback folder with the real files plus
    `_old`/`SaveGameInfo_old`/`SaveGameInfo_STARDEWVALLEYSAVETMP`/`stray.tmp` extras): run 1 imports
    `Deepland_457105222` (2 files, 3,579,258 B; 4 extras skipped) into
    `sdmc:/switch/StardewMAPI-nx/home/.config/StardewValley/Saves/Deepland_457105222/`; imported main == Python decompressed,
    imported `SaveGameInfo` == console `SaveGameInfo`; run 2 logs `already exists, kept … imported=0, kept=1`.
* **Link test** (same temp copy of `bringup-v5\work` as §10.3, repo mounted read-only): `stage_link rc=0`, 0
  warnings, `switch_saves.o` recompiled and linked, ELF exports `switch_saves_import` @ `0x9c040` and
  `inflate`/`inflateInit_`/`inflateEnd`/`zlibVersion` (from portlibs `libz.a`), `nm -u` = 0; NRO **234,897,104 B,
  SHA-256 `477cf0538270798170b297cc9796beb076e56532874b2dfabbff28e8ac8a7df7`** (`saves-research\linktest\link.log`,
  map/ELF checks in `saves-research\zlib\link-inspect*.sh`).
* **NeXium boot** (new NRO, emulated SD fallback folder `.../saves-import/DBI/Deepland_457105222/` with the real
  `SaveGameInfo`, `Deepland_457105222`, `Deepland_457105222_old`, `SaveGameInfo_old`; `-Tag zlibimport`, 90 s):
  `switch-saves: file SaveGameInfo: plain XML, copied` → `switch-saves: file Deepland_457105222: zlib inflated to
  3511691 bytes, XML written` → `skipped 2 extra file(s)` → `imported save 'Deepland_457105222' (2 files, 3,579,258
  bytes)` → `done (console mirror=no, imported=1, kept=0, failed=0)`; SD output
  `Saves/Deepland_457105222/Deepland_457105222` = 3,511,691 B (sha256 `d3da5916…`, starts `EF BB BF <?xml`, ends
  `</SaveGame>`) and `SaveGameInfo` = 67,567 B (identical to the console file); game reached the title loop
  (4,200 presents at 60 Hz, 0 error lines, no `ErrorLogs/`). Logs:
  `saves-research\linktest\boot\nexium-zlibimport.log`, `saves-research\linktest\nexium-data\sdmc\stardew\logs\launcher.log`,
  setup `saves-research\zlib\setup_nexium_zlib.py`.

### 11.4 Remaining

* **Hardware re-test** with the re-linked NRO: the launcher log must show the two `file …` lines and
  `imported save 'Deepland_457105222' (2 files, 3579258 bytes)`; `Saves/Deepland_457105222/Deepland_457105222` must
  start `EF BB BF <?xml`; the Load menu should list the farm and loading it should pass `SaveGame` XML parsing
  (watch `sdmc:/switch/StardewMAPI-nx/home/.local/share/StardewValley/ErrorLogs/` for any AOT serializer issue while
  `SaveGame.Load` reads the 3.5 MB object graph), then save + reload in-game.
* Unchanged / out of scope: the raw mirror keeps the compressed original (diagnostics only); `_old` backups on the
  console are not imported; export back to the console save data is still not implemented.
