# NSP packaging: a single installable homebrew NSP with embedded Content (research + feasibility)

> **SD root update (2026-12-21, `work/sd-data-root`):** all SD runtime paths moved from `sdmc:/stardew/...`
> to `sdmc:/switch/StardewMAPI-nx/...` (POSIX `/switch/StardewMAPI-nx/...`), next to the NRO/NSP. Paths below
> were mechanically updated; earlier run logs and code excerpts that still show `sdmc/stardew/...` host mount
> paths or `stardew/...` payload-relative paths refer to the previous layout.

**Status (2026-12-20). Verdict: FEASIBLE-WITH-CAVEATS.** A single unsigned homebrew `.nsp` containing the
linked runtime (NSO), the AOT RomFS (trimmed DLLs + ICU + `aot_config.ini`) and the 561 MB `Content/` tree
**builds today** with `hacbrewpack` v3.05 and the user's `prod.keys` (prototype: `0100535444570000.nsp`
**677,697,240 B**, SHA-256 `32451f0bb44ec20837c82331d9763a08c5270e582068b7a04e34ac3ae035b689`; structure and
RomFS parity verified with `hactool` 1.4.0). The reference console (Switch V2, HOS 23.6.0, UltraNX 3.1 R4 =
Atmosphère 1.12.3 + **sys-patch** `420000000000000B`) already exposes DBI's MTP install folders
(`5: SD Card install`, `6: NAND install`), so the NSP can be installed from the PC without SD copying.

Two caveats decide the follow-up work:

1. **The installed title runs as a normal Application** (application memory, 3 cores, `romfsInit()` mounts the
   Program NCA's RomFS) **but the game does not yet look in the RomFS.** Content is resolved from the
   *cwd device*: a bare `chdir("romfs:/")` is **not** the fix (it breaks SD `HOME`/saves/logs, already proven
   in `vanilla-nro-bringup-v2.md` §2.4). The working change set is: keep cwd = `sdmc:/switch/StardewMAPI-nx`, set
   `Content.RootDirectory = "romfs:/Content"` and patch `LocalizedContentManager.GetContentRoot()` to
   `/switch/StardewMAPI-nx/Content` (small GamePatcher IL pass), and have the launcher mirror the single 243 KB
   `Content/ContentHashes.json` from RomFS to `sdmc:/switch/StardewMAPI-nx/Content/` (the only content file the game opens
   through .NET `System.IO` instead of MonoGame's native `MG_Asset_Open`/`fopen`). Nothing was changed in the
   repo for this — it is the design for the follow-up `stage_nsp`/launcher task (§7, §8).
2. **The NSP is unsigned, ticket-less and certificate-less** (hacbrewpack self-signs the NCAs and puts no
   `ticket`/`cert` into the PFS0). Installing/launching needs ES/FS/loader signature patches. UltraNX 3.1 R4
   ships **sys-patch** (`atmosphere/contents/420000000000000B`, `boot2.flag`) with the ES/FS/loader patch
   groups enabled, and the SD card already has that module — but this exact HOS 23.6.0 + sys-patch + unsigned
   install path has **not been run on hardware yet** (DBI install/launch is the open validation, §10).

No game files or keys were written to the repository; no SD/MTP write was performed; only this file was added.
Scratch: `C:\Users\DreadLord\AppData\Local\Temp\opencode\nsp\` (artifacts in §6.4).

---

## 1. Summary of answers

| # | Question | Answer |
|---|---|---|
| 1 | How does a homebrew NSP work? | PFS0 with 3 NCAs (Program / Control / Meta) made by `hacbrewpack`: ExeFS `main` = **NSO** (`elf2nso`, LZ4-compressed), `main.npdm` (`npdmtool`), Program NCA RomFS = `--romfsdir`, Control NCA = NACP + icon. Launched from the home menu by the loader as an **Application** (full app memory, all cores); `romfsInit()` (`romfsMountFromCurrentProcess` → `fsOpenDataStorageByCurrentProcess`) mounts the Program NCA RomFS at `romfs:`. `hbl.nsp` / nx-hbloader / hbmenu forwarders are a different mechanism (an NSO that loads an NRO from SD) and are only the fallback. Needs sigpatches/sys-patch (present via UltraNX sys-patch). |
| 2 | Keys | `prod.keys` only (`-k keyset`): `header_key` + `key_area_key_application_XX` (keygen 1 = `_00`), optionally derived from `header_key_source`/`header_kek_source` and `key_area_key_application_source` + `aes_kek_generation_source` + `aes_key_generation_source`. No `title.keys`, no hactool `--keygen` (that derives console keys from boot0 keyblobs). User's `prod.keys` (254 keys) has everything; keygen 1 and up to 0x16 available. |
| 3 | Content in RomFS/NCA | Works; 64-bit sizes in hacbrewpack, 6-level IVFC (16 KiB hash blocks), 3,636 files → Program NCA 677,575,168 B. No system or game change needed for size; read-only is fine (all asset opens are native `fopen`; only `ContentHashes.json` uses `System.IO`). Saves/logs stay on SD (`/switch/StardewMAPI-nx/home`, `/switch/StardewMAPI-nx/logs`). |
| 4 | DBI install | DBI's MTP responder exposes `5: SD Card install` and `6: NAND install` at the MTP device root (enumerated via `Shell.Application`, read-only). Paste the NSP there (Explorer) → DBI installs and deletes the source. Fallback: copy to `1: SD Card` (`mtp-tool`) → DBI "Browse SD Card". DBI installs `.nsz` too. |
| 5 | Prototype | Built `hacbrewpack` v3.05 in the toolchain image; smoke NSP from the smoke ELF (309,464 B) and full vanilla NSP from `bringup-v5` ELF + `link/romfs` + `Content/` (677,697,240 B, 354 s in Docker on Windows bind mounts). `hactool -y`: IVFC hashes / NPDM signature GOOD, header sig1 zeros (expected). Extracted RomFS == staged tree (3,636/3,636 files, sample SHA-256 match). |
| 6 | Stage design | `scripts/stage_nsp.sh` (toolchain image; `elf2nso` + `npdmtool` + `nacptool` + `hacbrewpack` + `hactool --disablekeywarns`) → `dist/StardewMAPI-nx-<version>.nsp` + `nsp-manifest.json`; inputs from `link/`, `prepare/`, `patch/`, `bake/`; keys read-only via `--keys`; NSP build variant needs `stage_patch.sh --content-root romfs:/Content`. §8. |

---

## 2. Homebrew NSP mechanics

### 2.1 What an installed homebrew NSP actually is

`hacbrewpack` v3.05 (`https://github.com/rlaphoenix/hacBrewPack`, mirror of the deleted The-4n repo, commit
`745b16ecfc9ce055743067d200572204cb2aac6c`, GPL-2.0) builds the NSP from a directory layout:

| Input | Content | Source |
|---|---|---|
| `exefs/main` | **NSO0** (three PT_LOAD segments, **LZ4-compressed** by `elf2nso`, flags 0x3f) | `elf2nso <linked.elf> main` (`switchbrew/switch-tools/src/elf2nso.c`; devkitPro `switch_rules` also puts `$(TARGET).nso` into `build/exefs/main`) |
| `exefs/main.npdm` | NPDM: META + ACID (RSA sig + pubkey patched by hacbrewpack) + ACI0 | `npdmtool npdm.json main.npdm` (template `hbp-src/template/npdm.json`) |
| `control/control.nacp` | NACP (title, author, version, title id patched by `--titleid`, logo handling = auto) | `nacptool --create` (already produced by `stage_link.sh`) |
| `control/icon_AmericanEnglish.dat` | 256×256 JPEG, no EXIF | user icon |
| `romfs/` (`--romfsdir`) | Program NCA RomFS section (entire tree) | staged RomFS |
| `logo/` | `NintendoLogo.png` + `StartupMovie.gif` (copyrighted, not shipped) → use `--nologo` | — |

Output: `<nspdir>/<titleid>.nsp` = PFS0 with **exactly three files** (no `ticket`, no `cert`):
`<program>.nca` (Program), `<cnmt>.cnmt.nca` (Meta), `<control>.nca` (Control); `hacbrewpack` prints NCA
file names as `<md5-ish 16 byte id>.nca`. NCA header sig1 (fixed-key) is all-zero, the NPDM is signed with
hacbrewpack's own generated RSA keypair and the NCA header with that key (ACID public key patch), key
generation = `--keygeneration` (1..32 → `key_area_key_application_(gen-1)`), NCA section crypto = AES-CTR with
key-area key 2 (default `0x04`×16, `--keyareakey` overrides), distribution type Download, SDK version
`0x000C1100` (0.12.17.0) by default. There is **no ticket/cert** — this is the classic homebrew-NSP format.

**Contrast with Atmosphère's `hbl.nsp` / hbmenu forwarders** (the fallback path): `hbl.nsp` (nx-hbloader
2.4.5, bundled in Atmosphère 1.12.3) is itself an installed NSO that, when launched via title override or a
stub NSP, loads an NRO from the SD card (`sdmc:/hbmenu.nro`); hbmenu-NSP forwarders (e.g. GameBrew "Homebrew
Menu Loader", Lesking72/HBMenu-Forwarder, RetroArch-style forwarders with `nextNroPath`/`nextArgv` in the
forwarder's RomFS) are hbloader forks or stubs. They keep the NRO + Content on SD — they do **not** put the
game inside the title. They are only useful if a real embedded-content NSP is rejected.

### 2.2 What happens when the installed title is launched

* The loader opens the Program NCA's ExeFS (`main` NSO + `main.npdm`), validates the NSO header hashes,
  decompresses the LZ4 segments, maps text/rodata/data, allocates the main thread stack from NPDM
  (`main_thread_stack_size`) and reads ACI0/ACID (program id, range, FS permissions, service access, kernel
  caps, `is_retail`, `pool_partition`). Homebrew NPDM from the hacbrewpack template: `Application`,
  `pool_partition 0` (application pool), `application_type 1`, `is_retail true`, `version 0`,
  `main_thread_stack_size 0x100000`, priority 44, `highest_cpu_id 2` (**3 cores**),
  `filesystem_access.permissions 0xFFFFFFFFFFFFFFFF` (includes SD card), `service_host/access "*"`, syscall
  table 0x00–0x78, `min_kernel_version 0x30`, `allow_debug YES / force_debug NO`.
  → The title gets the **same Application memory class** as a title-takeover NRO (~3.2 GiB reported by
  `svcGetInfo(TotalMemorySize)`; `heap.c` splits it ~1.57 GB libnx / ~1.57 GB mono on hardware,
  `vanilla-nro-bringup-v5.md` §3), no hbmenu/title-takeover step is needed. The applet-mode limit does not
  apply (it is not an applet).
* `main()` calls `romfsInit()` → `romfsMountFromCurrentProcess("romfs")` → `fsOpenDataStorageByCurrentProcess`
  + `romfsMountFromStorage` (`libnx/nx/source/runtime/devices/romfs_dev.c:336`, inline in
  `romfs_dev.h:113`). For an installed application this is the **Program NCA's RomFS section** (IVFC-verified
  storage served by FS); the devoptab is mounted at `romfs:` and relative paths on the cwd device are the
  launcher's business (see §7). The libnx RomFS devoptab loads the RomFS header + dir/file hash tables at
  mount and does hash-chain lookups (O(1)); file bytes are read through `fsStorageRead` (FS verifies the IVFC
  hash tree on read).
* The same ELF that produced the working NRO is used (`elf2nso` is the only extra step), so libnx crt0, ICU,
  AOT registration, `mono_jit_init`/`mono_jit_exec`, Vulkan/NVK, SDL/FAudio are unchanged.
* Saves/logs/appdata stay where the launcher points `HOME`/`XDG_*`/`TMPDIR`: SD `/switch/StardewMAPI-nx/home`,
  `/switch/StardewMAPI-nx/tmp`, `file_io_redirect = sdmc:/switch/StardewMAPI-nx/logs/launcher/launcher-%Y%m%d-%H%M%S.log` (per-run dated launcher log, expanded at start-up; kept out of `logs/` so SMAPI's top-level `PurgeNormalLogs()` never stats it, see `native-launcher.md` §9). The NRO layout's saves
  (`sdmc:/switch/StardewMAPI-nx/home/.local/share/StardewValley/Saves`) are therefore reused by the NSP build (the game
  does not use the NAND save-data filesystem).

### 2.3 Firmware reality (HOS 15–23.6.0) and the CFW requirement

* Installing/launching an unsigned NSP is only possible with signature patches (ES: ticket/content checks; FS:
  NCA/ACID/CNMT checks; loader: ACID check). Official docs are blunt: "Sigpatches allow your Switch to
  install and run unofficial NSP files … sigpatches are always required to do so"
  (`https://switch.homebrew.guide/faq.html`). Without them DBI refuses the install or the home menu reports
  corrupted data (2002-xxxx); nothing in the NSP format can avoid this.
* UltraNX 3.1 R4 (`https://github.com/Ultra-NX/UltraNX/releases/tag/3.1-R4`, 2026-12-13, "Full support for
  HOS 23.6.0") contains Atmosphère **1.12.3** (`atmosphere/package3`, `exosphere.bin`, `stratosphere.romfs`,
  `hbl.nsp`), hekate 6.5.6, Horizon OC, and **sys-patch** — verified by listing `Ultra.zip`: it has
  `atmosphere/contents/420000000000000B/exefs.nsp` (50,692 B) + `flags/boot2.flag`, `config/sys-patch/config.ini`
  and `config/sys-patch/...`; **no** `atmosphere/fs_patches`/`kip_patches` (sigpatch IPS files). sys-patch
  replaces sigpatches by patching FS/ES/loader/NIM in memory (`https://github.com/impeeza/sys-patch`,
  v1.6.3.0). The shipped `config/sys-patch/config.ini` enables:
  `[fs] noacidsigchk_1.0.0-9.2.0, noncasigchk_10.0.0-16.1.0, noncasigchk_17.0.0+, nocntchk_10.0.0-18.1.0,
  nocntchk_19.0.0-20.5.0, nocntchk_21.0.0+`; `[ldr] noacidsigchk_10.0.0+`; `[es] es_19.0.0+` (+ nim/nifm/olsc/
  erpt options), `version_skip=1`.
* The user's SD card already matches that layout (`mtp-tool ls --path atmosphere/contents` shows
  `420000000000000B`, `420000000007E51A/B`, `00FF0000636C6BFF`, `010000000000bd00`, …; `/switch/DBI/DBI.nro`
  present).
* What changed on 15–23 that matters here: sig-check patch points moved per firmware (hence the versioned
  patch groups above; HOS 17+, 19–20.5, 21+); **HOS 23.0.0** introduced the `IStorageForBatchRead` storage in
  FS and changed memory available to sysmodules (Atmosphère 1.12.0/1.12.1 release notes); 1.12.2 added
  23.5.0, 1.12.3 added 23.6.0 (`https://github.com/Atmosphere-NX/Atmosphere/releases/tag/1.12.3`). The NSP
  format itself (NCA3, CNMT, NACP, PFS0) is unchanged since HOS 1.0 and the format produced by hacbrewpack is
  the same one used by 2019-era homebrew NSPs. Residual unknown: whether sys-patch 1.6.3.0 (released before
  23.6.0) finds its ES/FS/loader patterns on 23.6.0 — check `/config/sys-patch/log.ini` (or the sys-patch
  overlay) for green "Patched" entries, §10.
* `.nsz`: DBI installs NSP/NSZ/XCI/XCZ (README "Run MTP responder"); NSZ = zstd-compressed NSP
  (`https://github.com/nicoboss/nsz`). Estimate from `xz -1` on the Content tree: `XACT/Wave Bank.xwb`
  460,453,688 → 344,486,128 B (74.8 %), rest of Content ≈ 81 % → total ≈ 426 MB / 562 MB (≈24 % saving with
  strong xz). zstd-based NSZ would save less (~10–20 %, ~70–130 MB) and DBI needs the full uncompressed space
  at install. Optional, unverified for ticket-less NCAs.

---

## 3. Keys

`hacbrewpack -k <keyset>` reads a `prod.keys`-style `name = hex` file (README "Required keys"):
`header_key` and `key_area_key_application_XX`; the parser also accepts `header_key_source` +
`header_kek_source` and `key_area_key_application_source` + `aes_kek_generation_source` +
`aes_key_generation_source` and derives the missing keys (`extkeys.c` / `pki_derive_keys`).
`--keygeneration N` (1–32) selects `key_area_key_application_(N-1)`; default **1** → `_00` (NCA header "Master
Key Revision 0x0"); all firmwares accept it. No `title.keys` is needed (hacbrewpack uses its own key-area key
2, no ticket). hactool's `-t keygen` is unrelated: it derives console-unique keys from `boot0` keyblobs with
`--sbk`/`--tsec` (`hactool-src/main.c`, FILETYPE_BOOT0) and is not needed for NSP building.

Local check of the user's copy (`C:\Users\DreadLord\AppData\Local\Temp\opencode\switch-keys\prod.keys`,
15,791 B, names only, values never printed):

* **254 keys**. Present and relevant: `header_key`, `header_kek_source`, `header_key_source`,
  `aes_kek_generation_source`, `aes_key_generation_source`, `key_area_key_application_source`,
  `key_area_key_application_00` … `_16` (0x17 keys), `key_area_key_ocean_*`, `key_area_key_system_*`,
  `titlekek_00` … `_16`, `master_key_00` … `_16`, `master_kek_06`…`_16`, `mariko_master_kek_source_05`…`_16`,
  `eticket_rsa_keypair`/`eticket_rsa_kek*`, `save_mac_*`, `bis_key_*`, `tsec_root_kek_00..02`,
  `package1_*_06..08`.
* → `--keygeneration 1` uses `key_area_key_application_00`: present. The generated NSP was decrypted by
  `hactool 1.4.0` with this keyset (all NCAs recognised: Title ID `0100535444570000`, SDK 0.12.17.0,
  Keygeneration 1, "Master Key Revision 0x0").
* Handling for tooling: the key file is mounted **read-only** into the build container (never copied into the
  workdir or repo), scripts must print only key **names**, and `hactool` must be called with
  `--disablekeywarns` — hactool 1.4.0 otherwise echoes the *values* of prod.keys entries it does not know
  (the warning lines shown during the first prototype call did that; `--disablekeywarns` suppresses them).

---

## 4. Content inside the Program NCA RomFS

* **Format/size**: Program NCA (NCA3, AES-CTR sections): section 0 ExeFS (PFS0), section 1 RomFS IVFC with
  **6 levels** (master hash + levels 1–5, hash block size `0x4000`). hacbrewpack builds RomFS/IVFC with 64-bit
  sizes (`romfs.c` `align64`, IVFC level files built one at a time with a 100 MB buffer). The prototype's
  3,636-file / 609 MB RomFS produced levels `Data Size` 0x4000 ×4, level 4 hash table 0x124000 (1.2 MB), level 5
  data 0x2452c6d8 (609,290,968 B) — no limit hit, IVFC headroom is enormous (level 5 can address far beyond
  1 GiB). The NSP/PFS0 uses 64-bit offsets.
* **NSP file size**: 677,697,240 B = 646.3 MiB → below FAT32's 4 GiB limit, no split needed. Installed size =
  same NCAs (~677.7 MB) + ticket/records. Free space on the console right now (from DBI's MTP storage ids):
  SD `250,337,001,472` B (233 GiB), NAND `27,903,639,552` B (26.0 GiB) — plenty for either target.
* **File count / launch performance**: 3,636 files; libnx's RomFS devoptab loads header + dir/file hash tables
  at `romfsInit()` and finds entries by hash chain; each open is a `fsStorageRead` on the NCA RomFS (FS checks
  the IVFC hash tree per block). NSO is 182 MB uncompressed → 66.9 MB LZ4-compressed; loader decompresses at
  launch (~0.2–0.5 s). The game reads the 460 MB `XACT/Wave Bank.xwb` into memory at startup anyway (same bytes
  as today from SD, plus SHA-256 hash checks ⇒ expect roughly the same or slightly longer startup). Installing
  to NAND avoids SD read cost.
* **Read-only is fine** (verified against the decompiled 1.6.15 managed code, `ilspycmd` on the patched
  `Stardew Valley.dll`):
  * every XNB / `.xgs` / `.xwb` / `.xsb` open goes `ContentManager.OpenStream` → `TitleContainer.OpenStream` →
    `PlatformOpenStream` → `MG.OpenRead(MGP.Platform_MakePath(Location, safeName))` → native
    `MG_Asset_Open` → `fopen(path,"rb")` (mgruntime `MG_Asset.cpp`; `AudioEngine.OpenStream` uses the same
    `TitleContainer.OpenStream`). No write path, no file-handle write on Content.
  * the only `System.IO` use of the content tree is `LocalizedContentManager.PlatformEnsureManifestInitialized`:
    `File.Exists(Path.Combine(GetContentRoot(), "ContentHashes.json"))` + `ContentHashParser.ParseFromFile`
    (read-only).
  * `ContentHashes.json` (3,560 MD5 entries, 243,130 B) is a name manifest for `DoesAssetExist`; no hashing of
    XNBs at startup. SMAPI's own integrity check (`SCore.CheckContentIntegrity`) reads `ContentHashes.json`
    via `Constants.ContentPath` and warns only if absent (see §7.4).
* **Writable state** stays outside Content: SD `/switch/StardewMAPI-nx/home` (`XDG_DATA_HOME`/`XDG_CONFIG_HOME`/
  `XDG_CACHE_HOME`: saves, `startup_preferences`, NVK shader cache, ErrorLogs), `/switch/StardewMAPI-nx/logs`
  (SMAPI log, plus the per-run launcher log in `logs/launcher/launcher-<YYYYMMDD-HHMMSS>.log`), `/switch/StardewMAPI-nx/tmp`.

---

## 5. Installing: DBI + MTP (read-only probe of the live device)

The Switch is connected with DBI's MTP responder active. `Shell.Application` (`NameSpace(17)` → `Switch` →
children) lists the MTP device `Switch` (`\\?\usb#vid_057e&pid_201d#...`) with these storages:

| MTP storage (name as shown) | SID | Bytes in SID |
|---|---|---|
| `1: SD Card` | `SID-{10001,,250337001472}` | 250,337,001,472 (≈233 GiB) |
| `5: SD Card install` | `SID-{10005,,250337001472}` | 250,337,001,472 |
| `6: NAND install` | `SID-{10006,,27903639552}` | 27,903,639,552 (≈26.0 GiB) |
| `7: Saves` | `SID-{10007,,250337001472}` | — |
| `8: Album` | `SID-{10008,,0}` | — |

(`mtp-tool ls` reads the `1: SD Card` storage only: SD root has `atmosphere bootloader config SaltySD switch
Nintendo DBIsaves stardew …`; `/switch/StardewMAPI-nx/StardewMAPI-nx.nro`, `/switch/StardewMAPI-nx/{Content,logs,home,tmp}`
exist from the v5 hardware run.)

**Install routes (no extra SD file copying):**

1. **DBI MTP install (preferred)** — DBI README "Run MTP responder": storages `5: SD install` / `6: NAND
   install`: "Drop or copy your NSP/NSZ/XCI or XCZ files in this folder. When the transfer is complete the game
   will be installed on the SD card / internal memory" (NSZ/XCZ are decompressed on the fly and need the full
   uncompressed space). On this console the folders are named `5: SD Card install` and `6: NAND install`.
   From the PC: open `Switch` in Explorer and paste `StardewMAPI-nx-<version>.nsp` into the chosen folder; DBI
   installs and removes the transferred file. `tools/mtp-tool` currently only resolves the storage that
   `EndsWith("SD Card")` (`GetSdStorageItem` in `tools/mtp-tool/Program.cs`), so a scripted MTP install needs a
   storage selector (choose item whose name starts with `5:`/`6:` or the SID `{10005…}`/`{10006…}`) — or just
   Explorer drag&drop.
2. **Copy to SD + DBI "Browse SD Card"** — `mtp-tool copy <nsp> Nintendo/…` (or root) → DBI → Browse SD Card →
   select the NSP → Install (target NAND/SD/AUTO; "Delete after install" optional). Works with the existing
   mtp-tool unchanged.
3. dbibackend/USB, DBI "Home server", etc. (not needed).

After install: home menu tile "StardewMAPI-nx" (icon from `control/icon_AmericanEnglish.dat`); DBI "Browse
installed applications" shows Title ID `0100535444570000`, type Application. Uninstall through DBI removes
the NCA/records; SD `/switch/StardewMAPI-nx/home` (saves/config) is untouched.

---

## 6. Prototype (built and verified in temp)

All under `C:\Users\DreadLord\AppData\Local\Temp\opencode\nsp\` (repo never touched). Tools:
`tools\hactool\hactool.exe` (hactool 1.4.0 release zip), `tools\hacbrewpack` (built from `hbp-src`,
392,120 B, SHA-256 `c1845e2d3161c16e5781363004ad32154c6478d5ae3ff18fd7d0c55933aaafea`), `npdm.json`,
`icon-256.jpg` (8,496 B, 256×256 JPEG, no EXIF).

### 6.1 hacbrewpack build (Linux, in the toolchain image)

```bash
docker run --rm --platform linux/amd64 -v "C:/Users/DreadLord/AppData/Local/Temp/opencode/nsp:/work" -w /work \
  stardewmapi-nx-toolchain:20260219-rel3 /bin/bash -lc \
  'cp -a hbp-src build-hbp && cd build-hbp && cp config.mk.template config.mk && make -j4 && cp hacbrewpack /work/tools/hacbrewpack'
```

(mbedtls is vendored in the repo, gcc/make from the image; no Windows build attempted — no mingw in the image.
The image's `npdmtool` needs the modern JSON: only one of `allow_debug`/`force_debug`/`force_debug_prod`;
`program_id`/`title_id`, `program_id_range_min`/`title_id_range_min` … are both accepted,
`switch-tools/src/npdmtool.c`.)

### 6.2 Smoke NSP (small ELF → NSO → NSP)

Inputs: `native/smoke/stardewmapi-smoke.elf` (2,879,296 B) + `native/smoke/stardewmapi-smoke.nacp`.
Commands (in `/work/test-smoke`): `elf2nso …/stardewmapi-smoke.elf exefs/main` (84,117 B) → `npdmtool
/work/npdm.json exefs/main.npdm` (972 B) → `hacbrewpack -k /keys/prod.keys --exefsdir exefs --romfsdir romfs
--controldir control --nologo --keygeneration 1 --titleid 0100535444570000 --nspdir out --ncadir nca --tempdir
temp`. Result `test-smoke/out/0100535444570000.nsp` **309,464 B**, SHA-256
`4c42dbc09b00649613accd9cba97808cb6ba05861e7f11185f2e731de6fa49f2`; PFS0 = `569757f8….cnmt.nca` 4,096 B +
`bd23529b….nca` (Control) 117,760 B + `c8dd66f1….nca` (Program) 187,392 B.

### 6.3 Full vanilla NSP (v5 ELF + link RomFS + Content)

Script `build-full.sh`; inputs: `bringup-v5/work/build/link/{StardewMAPI-nx.elf, romfs/, build/StardewMAPI-nx.nacp}`,
`bringup-v5/nexium-data/sdmc/switch/StardewMAPI-nx/Content` (3,561 files, 561,627,419 B), `nsp/npdm.json` (title id
`0100535444570000`), `nsp/icon-256.jpg`, keys mounted `-v …/switch-keys:/keys:ro`. (The prototype reuses the
retained v5 link outputs; later commits such as `a68020b` only change the AOT trampoline defaults, i.e. the ELF
input for a rebuild — `elf2nso`/`npdmtool`/`hacbrewpack` steps are identical.)

```bash
docker run --rm --platform linux/amd64 \
  -v "…/nsp:/work" -v "…/bringup-v5:/v5:ro" -v "…/switch-keys:/keys:ro" \
  stardewmapi-nx-toolchain:20260219-rel3 /bin/bash /work/build-full.sh
# inside: cp -a /v5/work/build/link/romfs/. /work/full/romfs/
#         cp -a /v5/nexium-data/sdmc/switch/StardewMAPI-nx/Content /work/full/romfs/Content   (parallel)
#         elf2nso /v5/work/build/link/StardewMAPI-nx.elf /work/full/exefs/main
#         npdmtool /work/npdm.json /work/full/exefs/main.npdm
#         cp /v5/work/build/link/build/StardewMAPI-nx.nacp /work/full/control/control.nacp
#         cp /work/icon-256.jpg /work/full/control/icon_AmericanEnglish.dat
#         /work/tools/hacbrewpack -k /keys/prod.keys --exefsdir exefs --romfsdir romfs --controldir control \
#           --nologo --keygeneration 1 --titleid 0100535444570000 --nspdir out --ncadir nca --tempdir temp --keepncadir
```

Timings (Docker Desktop, Windows bind mounts: dominates): Content copy 92 s, `elf2nso` 92 s (parallel),
`hacbrewpack` **255 s** (IVFC SHA-256 + AES-CTR over 677 MB + writing through the bind mount); total 354 s.
Local disk/Linux should be several times faster.

**Result**: `nsp/full/out/0100535444570000.nsp` — **677,697,240 B (646.3 MiB)**, SHA-256
`32451f0bb44ec20837c82331d9763a08c5270e582068b7a04e34ac3ae035b689`.

Structure (`hactool --disablekeywarns -k prod.keys -t pfs0 -i` / `-t nca -i` / `-y`):

```text
PFS0 (3 files, no ticket, no cert):
  0fe5cb8eff97c8e842fc6aa77c539f5b.nca        677,575,168 B  (0x2862FA00)  Program
  d3c3ce08b2d789e72766e5e89307649a.cnmt.nca         4,096 B  (0x1000)      Meta / CNMT
  fb4b5981ac78238d56f530c2664e956a.nca            117,760 B  (0x1CC00)     Control
CNMT (Application_0100535444570000.cnmt, 192 B):
  title id 0100535444570000, version 0, meta type 0x80 (Application)
  extended data: patch id 0100535444570800, required system version 0, required app version 0
  records: Program 0fe5cb8e… 677,575,168 B | Control fb4b5981… 117,760 B | Meta d3c3ce08… 4,096 B
Program NCA (NCA3; Title ID 0100535444570000; SDK 0.12.17.0; Download; Master Key Revision 0x0;
             Key Area Encryption Key 0; Keygeneration 1; encrypted key area Key 2 = 0x04×16):
  NPDM: META, MMU flags 3, priority 44, default CPU 0, stack 0x100000, name "Application"
        ACID: is_retail 1, pool partition 0, id range 0100000000000000-01ffffffffffffff
        ACI0: title id 0100535444570000; Application Type Application; handle table 512;
              FS raw permissions 0xffffffffffffffff; hosts * / accesses *; min kernel 48;
              Allow Debug YES, Force Debug NO; CPU 0..2
  Section 0: ExeFS  offset 0xC00      size 0x03FCAE00 (66,890,240 B)  hash block 0x10000
             -> PFS0: main (NSO0) 66,856,958 B + main.npdm 972 B (PFS0 size 0x3FC2C2A, PFS0 offset 0x8000)
  Section 1: RomFS  offset 0x03FCBA00 size 0x24664000 (610,681,856 B) IVFC 6 levels, hash block 0x4000
             Level 4 hash table 0x124000 (1.2 MB), Level 5 data 0x2452C6D8 (609,290,968 B)
NSO header (exefs/main): "NSO0", version 0, flags 0x3f (all 3 segments LZ4-compressed + SHA-256 hashes)
  text   DstOff 0x0         DecompSz 0x6967C20 (110,525,472) -> CompSz 0x27A28C9 (41,559,241)
  rodata DstOff 0x6968000   DecompSz 0x43E420C ( 71,189,004) -> CompSz 0x17F884B (25,134,155)
  data   DstOff 0xAD4D000   DecompSz 0x9C140   (    639,296) -> CompSz 0x275EA   (   161,258); bss 0x388E00
  file size 66,856,958 B (vs 182,362,112 B NRO body; 366,015,904 B ELF, 3 PT_LOAD)
Control NCA (117,760 B): RomFS = control.nacp (16,384 B: "StardewMAPI-nx" / "StardewMAPI-nx contributors" /
  version "0.1.0-bringup-v" (nacptool truncates the 15-char field), title id 0100535444570000, LogoHandling
  auto) + icon_AmericanEnglish.dat (8,496 B)
hactool -y: Fixed-Key Signature FAIL (zero sig1 — expected, self-signed), NPDM Signature GOOD,
            IVFC levels 1–5 GOOD, section superblock hashes GOOD
```

RomFS parity: extracted with `hactool -k keys -t nca -x --exefsdir=… --romfsdir=…` → 3,636 files == staged
`full/romfs` (3,636 files; 0 differences in name+size), and SHA-256 matched for `Stardew Valley.dll`
(5,387,776 B trimmed), `icudt77l.dat` (31,895,376), `aot_config.ini` (868), `Content/ContentHashes.json`
(243,130), `Content/Data/Objects.xnb` (23,772), `Content/XACT/Wave Bank.xwb` (460,453,688),
`Content/Effects/ShadowRemoveMG3.8.0.xnb` (1,416). Staged tree: `link/romfs` = 75 files / 47,548,795 B
(73 `aot/romfs` files + `aot_config.ini` 868 B, the hardware template with
`file_io_redirect = sdmc:/switch/StardewMAPI-nx/logs/launcher.log`, `exit_process_on_end = true`, + a 199 B leftover
`aot_config.ini.svc-bak` from the v5 bring-up) + `Content/` 3,561 files / 561,627,419 B (includes the
`Effects/ShadowRemoveMG3.8.0.xnb` overlay) = 3,636 files / 609,176,214 B of file data. A production
`stage_nsp.sh` should stage from a clean link stage (no `*.svc-bak`).

### 6.4 Artifacts kept

* `C:\Users\DreadLord\AppData\Local\Temp\opencode\nsp\full\out\0100535444570000.nsp` (677,697,240 B, full
  vanilla NSP built from the **current** v5 ELF — see the test caveat in §10).
* `nsp\full\nca\` (same NCAs), `nsp\full\hacbrewpack.log`, `nsp\full\program-nca-info.txt`,
  `nsp\test-smoke\out\0100535444570000.nsp`, `nsp\build-full.sh`, `nsp\npdm.json`, `nsp\icon-256.jpg`,
  `nsp\tools\{hacbrewpack,hactool\hactool.exe}`, `nsp\hbp-src`, `nsp\hactool-src` (both with `.git`),
  `nsp\ultranx\Ultra.zip` (UltraNX 3.1 R4), `nsp\decomp\` (ilspycmd dumps), `nsp\compress-check.sh`.
  Large extracted copies were deleted. **Not copied to the SD card.**

---

## 7. Content root: how the game resolves `Content/` and the exact change needed

### 7.1 What the code actually does (decompiled + compat MonoGame + libnx)

1. `StardewValley.GameRunner..ctor` (`StardewValley.GameRunner.cs:49`): `Content.RootDirectory = "Content";`
   — the only place the content root is set. Copies in `Game1.LoadContent` (`CreateContentManager(...,
   Content.RootDirectory)` at `Game1.cs:2645`), `Game1.InitializeSounds` (`Game1.cs:2582`-`2589`, XACT),
   `FrameRateCounter`, `GameLocation.cs:1824`, `AudioCueModificationManager.cs:30` all inherit it.
2. compat `MonoGame.Framework.dll` (the one the AOT uses): `ContentManager.OpenStream`: `TitleContainer.OpenStream(Path.Combine(RootDirectory, assetName) + ".xnb")`;
   `TitleContainer.PlatformInit`: `Location = AppContext.BaseDirectory` (compat build uses
   `AppContext.BaseDirectory`, not `AppDomain.BaseDirectory`); `PlatformOpenStream`:
   `MG.OpenRead(MGP.Platform_MakePath(Location, safeName))` → native `MGP_Platform_MakePath(location, path)`
   (`location + "/" + path` if location non-empty, else `path`) → `MG_Asset_Open` → `fopen(path, "rb")`.
   `TitleContainer.OpenStream` only rejects paths for which .NET `Path.IsPathRooted` is true (on Unix: first
   char `/`), so `romfs:/…` passes.
3. `AppContext.BaseDirectory` (mono-nx `System.Private.CoreLib`): `GetData("APP_CONTEXT_BASE_DIRECTORY")` is
   not set → `GetBaseDirectoryCore()` = directory of `Assembly.GetEntryAssembly()?.Location` + "/" → in
   mono-nx `Assembly.GetEntryAssembly()?.Location` yields no directory (inferred from the CoreLib code and
   from every observed open path: relative `Content/…` → `/switch/StardewMAPI-nx//Content/…`), so
   **`AppContext.BaseDirectory == ""`** and `TitleContainer.Location == ""`. Hence
   `MakePath("", "Content/Data/x.xnb") == "Content/Data/x.xnb"` (a *relative* path) — which is why the NeXium
   logs showed `IFileSystem.OpenFile path="/switch/StardewMAPI-nx//Content/…"`
   (libnx `fsdev_getfspath`: relative path → `cwd + "/" + path`, and `fsdev_chdir` stores cwd with a trailing
   `/`, so `/switch/StardewMAPI-nx/` + `/` + `Content/…` = `/switch/StardewMAPI-nx//Content/…`).
4. libnx `fsdev_getfspath` (`libnx/nx/source/runtime/devices/fs_dev.c:212-220`): `path[0] == '/'` → path used
   **as-is on the cwd/default device** (device-root-relative, NOT cwd-relative); otherwise → cwd + "/" +
   path. Device prefixes (`sdmc:`, `romfs:`) are matched at the first character; any other path goes to the
   device of the last `chdir` (`fsdev_fsdevice_cwd`).
5. `LocalizedContentManager.GetContentRoot()` (`LocalizedContentManager.cs:292-298`) =
   `Path.Combine(TitleContainer.Location, RootDirectory)` and is used **only** at line 121:
   `File.Exists(Path.Combine(GetContentRoot(), "ContentHashes.json"))` + `ContentHashParser.ParseFromFile` —
   plain .NET `System.IO`, which calls `Path.GetFullPath`: rooted paths stay, **relative paths are prefixed
   with `Environment.CurrentDirectory` (getcwd → `"sdmc:/switch/StardewMAPI-nx/"` or `"romfs:/"`)**. That is why the log
   shows ContentHashes at `/switch/StardewMAPI-nx/Content/ContentHashes.json` (single slash: `GetFullPath` produced
   `sdmc:/switch/StardewMAPI-nx/Content/ContentHashes.json`) while XNBs are opened relative (double slash).
6. Managed SD paths (`HOME=/switch/StardewMAPI-nx/home`, XDG dirs, TMPDIR) are POSIX-rooted and therefore land on the **cwd
   device**: `vanilla-nro-bringup-v2.md` §2.4 documents both failed variants — `HOME=sdmc:/…` (`Path.GetFullPath`
   joins the cwd → `romfs:/sdmc:/…` → Debug.Assert in `FileSystem.CreateDirectory`) and rooted `/switch/StardewMAPI-nx/home`
   with cwd still `romfs:/` (`Sys.Access` stat on romfs fails → `GetFolderPath` returns `""` →
   `CreateDirectory("StardewValley")` relative → same assert). The working launcher (v2–v5) sets HOME/XDG
   rooted, creates the SD dirs with explicit `sdmc:` paths, and `chdir("sdmc:/switch/StardewMAPI-nx")` before `mono_jit_exec`.

### 7.2 Why a bare `chdir("romfs:/")` is NOT the fix

With cwd = `romfs:/`, managed `System.IO` and `HOME`/XDG all resolve on **romfs** (read-only): saves,
`startup_preferences`, NVK cache, `ErrorLogs`, SMAPI logs and the ContentHashes check break (v2 §2.4 attempt
2). Conversely with cwd = `sdmc:/switch/StardewMAPI-nx`, `System.IO` can only reach SD (paths not starting with `/` get
`CurrentDirectory` prefixed → `sdmc:/switch/StardewMAPI-nx/romfs:/…`; rooted paths have no device prefix → cwd device
sdmc). A process-wide cwd flip cannot serve both filesystems; managed code can only read RomFS through a
path that carries the `romfs:` device prefix **and bypasses .NET's `Path.GetFullPath`** — which is exactly
what the native `MG_Asset_Open` path does (`TitleContainer` → `MGP_Platform_MakePath("", "romfs:/Content/…")`
→ `fopen("romfs:/Content/…")` → libnx finds the `romfs:` device).

### 7.3 Recommended change set (NSP build variant)

| File | Symbol / place | Change | Why |
|---|---|---|---|
| GamePatcher (new pass, e.g. `nsp-content-root`; option `stage_patch.sh --content-root romfs:/Content` or env) | `StardewValley.GameRunner::.ctor` — the single `ldstr "Content"` stored into `Content.RootDirectory` (verify shape as `IsLdarg0`…`stfld ContentManager.RootDirectory`; the pass must fail clean if not found) | replace with `ldstr "romfs:/Content"` | all XNB / XACT / xTile / temporary content loads then build `"romfs:/Content/…"` → not rooted → `TitleContainer.OpenStream` → `PlatformOpenStream` → `MakePath("", …)` → native `fopen("romfs:/Content/…")` → libnx `romfs:` devoptab (including spaces/parentheses after `NormalizeRelativePath`'s `Uri` round-trip: `file:///romfs%3A/Content/Data/Big%20Craftables.xnb` → `romfs:/Content/Data/Big Craftables.xnb`, checked) |
| same GamePatcher pass | `StardewValley.LocalizedContentManager::GetContentRoot()` (`LocalizedContentManager.cs:292`; only caller line 121) | replace body with `if (_CachedContentRoot == null) _CachedContentRoot = "/switch/StardewMAPI-nx/Content"; return _CachedContentRoot;` (or return the string directly; one `ldstr` + `stfld`) | `ContentHashes.json` is read with `System.IO`, which cannot reach romfs under cwd = sdmc; it must point at the SD mirror |
| `src/native/main.c` | new helper before `mono_jit_exec` (after `romfsInit()`, before/after env setup; keep `chdir("sdmc:/switch/StardewMAPI-nx")` unchanged) | if `access("romfs:/Content/ContentHashes.json", R_OK) == 0`: `mkdir("sdmc:/switch/StardewMAPI-nx/Content")`, then copy `romfs:/Content/ContentHashes.json` (243,130 B) to `sdmc:/switch/StardewMAPI-nx/Content/ContentHashes.json` when missing or size differs (C `fopen`/`fread`/`fwrite`; log `stardewmapi-nx: NSP romfs Content detected, ContentHashes.json mirrored to SD` via `io_debugf`) | 243 KB single file on SD; the game's own manifest check passes with the real 3,560 entries; auto-detected so the SD/NRO layout (no `romfs:/Content`) is unaffected and one launcher source serves both |
| `src/native/aot_config.ini` | — | **no change** (`file_io_redirect = sdmc:/switch/StardewMAPI-nx/logs/launcher.log`, `exit_process_on_end = true`, `default_assembly = /Stardew Valley.dll`, `icu = romfs:/icudt77l.dat`) | launcher.log stays on SD and is the test oracle |
| SMAPI host (`src/StardewMAPI.Nx.Host/SwitchHostPaths.cs`, `SwitchPlatformHost.cs`) — other agent's work, not verified here | `ContentPath` | `romfs:/Content` for the NSP build (SMAPI passes it to `IPlatformHost.ContentPath`; `SCore.CheckContentIntegrity` then logs a warning and returns, or set `smapi-internal/config.json` `CheckContentIntegrity: false`) | SMAPI's `Directory.GetFiles(ContentPath…)` / `FileInfo.Exists` are `System.IO` → they cannot enumerate romfs; warn-only |
| same | `ModsPath`, `LogDir`, `DataPath`, `SavesPath`, `InternalFilesPath` | keep SD but use **POSIX-rooted** strings (`/switch/StardewMAPI-nx/Mods`, `/switch/StardewMAPI-nx/logs`, `/switch/StardewMAPI-nx/home/.local/share/StardewValley`, `/switch/StardewMAPI-nx/smapi-internal`) instead of `sdmc:/…` | by `vanilla-nro-bringup-v2.md` §2.4 a `sdmc:/…` string sent through .NET `System.IO` is treated as relative and mangled (`sdmc:/switch/StardewMAPI-nx/sdmc:/switch/StardewMAPI-nx/…`); flag for the SMAPI-host owner |
| mod data (`Mods/<folder>/{manifest.json,assets,i18n,config.json}`), `smapi-internal/{config.json,i18n}` | `stage_bake`/`stage_package`/launcher | remain on SD (`sdmc:/switch/StardewMAPI-nx/Mods/<folder>`, `sdmc:/switch/StardewMAPI-nx/smapi-internal`) or are mirrored from romfs by the launcher like ContentHashes.json; baked DLLs live in the NSP RomFS root (already in `aot/romfs` via `stage_aot --extra-assemblies-dir`) | SMAPI/mod code uses `System.IO` on those paths; open design point of the SMAPI bootstrap task |

Tested/derived, not yet implemented: the three repo-side changes are IL pass + `main.c` helper (+ option
plumbing in `stage_patch.sh`). If a GamePatcher pass is undesirable, a second option is a custom devoptab
wrapper in the launcher that mounts the real RomFS under another name and re-exports a `romfs` device routing
`/switch/StardewMAPI-nx/...` to `sdmc:` (no managed patch, but a non-trivial C devoptab to maintain) — not recommended
first. Patching `PlatformEnsureManifestInitialized` instead of `GetContentRoot()` is harder (method has
exception handlers) and equally needs the SD copy or a native open.

### 7.4 What does NOT need to change

* AOT objects, `stage_aot.sh`, `stage_link.sh` (the linked ELF is the NRO input AND the `elf2nso` input).
* `content-readers` (`BakedContentReaders`) — they read from the `ContentReader` stream opened via
  `TitleContainer` → romfs works.
* Saves: `HOME=/switch/StardewMAPI-nx/home` unchanged → NRO saves are picked up by the NSP title; no save migration.
* `Content/` file list or `ContentHashes.json` content (the overlay `Effects/ShadowRemoveMG3.8.0.xnb` with
  its updated MD5 is already in the prototype RomFS).

---

## 8. Proposed `scripts/stage_nsp.sh` stage (design, doc only)

Runs in the toolchain image (gcc/make for hacbrewpack, `elf2nso`/`npdmtool`/`nacptool`/`hactool` from
devkitPro tools, all present in `stardewmapi-nx-toolchain:20260219-rel3`); repo mounted read-only, workdir rw,
keys mounted read-only.

```text
scripts/stage_nsp.sh --workdir PATH [options]
  --link-dir PATH        default <workdir>/build/link   (StardewMAPI-nx.elf, StardewMAPI-nx.nro,
                                                         build/StardewMAPI-nx.nacp, romfs/, link-manifest.json)
  --prepare-dir PATH     default <workdir>/build/prepare (game/Content, overlay/content, mods/, prepare.json)
  --patch-dir PATH       default <workdir>/build/patch   (content-overlay/)
  --bake-dir PATH        default <workdir>/build/bake    (bake.json; optional smapi-internal/ + mod data staging)
  --keys PATH            REQUIRED (or $STARDEWMAPI_NX_KEYS; fallback ~/.switch/prod.keys); never copied/echoed
  --title-id HEX         default 0100535444570000 ("STDW"; 0x0100000000000000-0x0fffffffffffffff, lower-case)
  --title / --author / --version   defaults: link-manifest / StardewMAPI-nx / prepare.json version
  --icon PATH            256x256 JPEG (no EXIF); default: <repo>/scripts/nsp/icon-256.jpg (official Switch icon, EXIF stripped)
  --key-generation N     1..32 (default 1 -> key_area_key_application_00)
  --sdk-version HEX      default 000C1100
  --logo-dir PATH        optional (default: --nologo; Nintendo logo assets are not shipped)
  --user-content PATH    repeatable Content overlay (same merge order as stage_package.sh)
  --no-content           skip Content (structure/debug NSP)
  --nsz                  optional: also produce <dist>/<name>.nsz with nicoboss/nsz (if installed in image)
  --out-dir PATH         default <workdir>/dist
  --keep-intermediate    keep <workdir>/build/nsp/{exefs,control,romfs,nca,temp}
  --dry-run | --clean | -h
```

Steps: (1) preflight (files, key **names** present for the chosen keygen, title id, icon 256×256 JPEG, free
space ≥ ~2.5× the expected NSP size, i.e. ~2 GB for the vanilla build); (2) `elf2nso link/StardewMAPI-nx.elf nsp/exefs/main` (requires exactly 3
PT_LOAD segments — current ELF has 3); (3) generate `nsp/npdm.json` from a template in `scripts/` (title id,
range min `0x0100000000000000` / max `0x01ffffffffffffff`, stack 0x100000, priority 44, cpu id 0, version 0,
pool 0, is_64_bit, address_space_type 1, is_retail true, fs perms `0xFFFFFFFFFFFFFFFF`, service host/access
`*`, syscall set 0x00–0x78 + application_type 1 + min_kernel_version 0x30 + handle_table_size 512,
debug_flags `allow_debug:true, force_debug:false, force_debug_prod:false`) → `npdmtool`; (4) control:
`nacptool --create "$TITLE" "$AUTHOR" "$VERSION" --titleid="$TID" control.nacp` (or reuse the link one) + icon
as `icon_AmericanEnglish.dat`; (5) RomFS: copy `link/romfs` (trimmed DLLs, ICU, aot_config.ini, patch/prepare
overlays), then merge Content in `stage_package.sh` order (`prepare/game/Content` → `overlay/content` →
`patch/content-overlay` → `--user-content`), require `Content/ContentHashes.json`, record file count/bytes;
(later) add `smapi-internal/…` files if staged; (6) `hacbrewpack -k "$KEYS" --exefsdir exefs --romfsdir romfs
--controldir control --nologo --keygeneration N --titleid "$TID" --nspdir out --ncadir nca --tempdir temp`;
(7) validate: `hactool --disablekeywarns -t pfs0 -i` (3 entries, no unexpected), each NCA `-t nca -i`/`-y`
(Program has ExeFS + RomFS, title id, keygen, SDK; IVFC GOOD; NPDM sig GOOD expected), optional sample
extraction; key values must never appear in logs; (8) publish `dist/StardewMAPI-nx-<version>.nsp` (copy from
`<tid>.nsp`), `dist/nsp-manifest.json` (`schema stardewmapi-nx.nsp/1`, status, version, titleId, title, author,
keyGeneration, sdkVersion, nsp {bytes, sha256}, program/control/meta NCA ids+sizes, romfs {files, bytes,
contentFiles, contentBytes, icuSha, hashesJsonSha}, inputs (link manifest sha, prepare manifest sha), tool
hashes (hacbrewpack, elf2nso/npdmtool/nacptool), installHint; **no key material or key file contents**), print install hint
(DBI MTP `5: SD Card install` / `6: NAND install`, or SD copy + DBI Browse SD Card); (9) cleanup unless
`--keep-intermediate`.

Integration: `stage_package.sh` stays the SD/NRO layout + fallback; `stage_nsp.sh` consumes the same
`prepare/patch/link` dirs. NSP builds require the content-root variant: `stage_patch.sh
--content-root romfs:/Content` (new flag → GamePatcher pass from §7.3; `patch.json` records
`contentRoot.mode = "romfs"`), `stage_aot.sh` and `stage_link.sh` unchanged. Host side: add `nsp` to
`src/StardewMAPI.Nx.Cli/StageScripts.cs` (`new("nsp", "scripts/stage_nsp.sh")`), `DoctorCommand` checks
(hacbrewpack in toolchain, keys path present), `stardewmapi-nx build --nsp` flag/help, `scripts/README.md`
row, `scripts/docker/Containerfile.toolchain` adds hacbrewpack (built from pinned source + hash) and optionally
nsz. Native Windows `hacbrewpack.exe` is possible (mingw-w64 + vendored mbedtls) but not needed: all stages
already run in the toolchain container.

Fallback (only if the NSP route is rejected on hardware): keep `stage_package.sh` (NRO + SD Content) and add
an hbloader-based forwarder NSP (hacbrewpack + nx-hbloader fork with `nextNroPath =
sdmc:/switch/StardewMAPI-nx/StardewMAPI-nx.nro`, or a title-override stub) — explicitly the secondary goal.

---

## 9. Risks and unknowns

| Risk | Detail / mitigation |
|---|---|
| Unsigned NSP needs sys-patch / sigpatches | no ticket/cert, sig1 zeros, self-signed NPDM/ACID. UltraNX 3.1 R4 ships sys-patch (`420000000000000B`, boot2, config groups es_19.0.0+, fs noncasigchk_17.0.0+/nocntchk_21.0.0+, ldr noacidsigchk) and the SD has it. Not tested on HOS 23.6.0 yet; check `/config/sys-patch/log.ini` / overlay. Stock OFW: will not work (by design). |
| Install/launch on HOS 23.6.0 not yet tested on hardware | DBI/ES may still refuse a ticket-less NSP on 23.6 (unverified). Prototype artifacts exist for the test (§6.4, §10). |
| NPDM details | `Allow Debug: YES` (template default) and `main_thread_stack_size 0x100000`; if loader refuses allow_debug → set false; if managed main overflows stack → raise in `npdm.json` (no AOT impact). `npdmtool` in the image rejects the 2019 template's `allow_debug+force_debug` both true (already fixed in `nsp/npdm.json`). |
| Content root changes not implemented | until §7.3 lands, the NSP behaves like the SD-content NRO (reads `sdmc:/switch/StardewMAPI-nx/Content`; fails if absent). Needs the GamePatcher pass + launcher mirror + re-patch/AOT/link + NSP rebuild. |
| ContentHashes.json on SD | 243 KB SD mirror + hardcoded `/switch/StardewMAPI-nx/Content` in `GetContentRoot` (same coupling as `HOME=/switch/StardewMAPI-nx/home`). |
| SMAPI / mods | host paths `sdmc:/…` likely need POSIX form (§7.3); `ContentPath` → `romfs:/Content`; mod data files / `smapi-internal` stay on SD or must be mirrored; SMAPI content integrity check warns on romfs. Owned by the SMAPI bootstrap task. |
| Read-only Content | fine for vanilla (verified); mods that write into Content cannot. Saves/logs stay on SD. |
| Space | 677.7 MB installed + optional NSP file on SD; NAND 26.0 GiB / SD 233 GiB free. FAT32-safe (<4 GiB). |
| Startup cost | NSO LZ4 decompress (~182 MB), IVFC hashing of 610 MB on read, same SD read volume as before; NAND install faster. |
| hacbrewpack is from 2019 (v3.05, mirror of deleted repo) | GPL-2.0, vendored mbedtls, builds with current gcc; NSP/NCA3 format stable; keygen up to 32; no ticket/cert. No maintained successor needed so far. |
| Key hygiene | `hactool` 1.4.0 echoes unknown-key values unless `--disablekeywarns`; stage scripts must pass it and never log key files. User must place a copy of `prod.keys` on the build PC (the copy at `…\Temp\opencode\switch-keys\prod.keys` works; source on SD `/switch/prod.keys`). |
| `.nsz` | optional; DBI installs NSZ; compression gain modest (Wave Bank 74.8 % with xz; expect ~10–20 % with zstd); nsz on ticket-less NCA unverified. |
| Title ID | `0100535444570000` ("STDW") in the homebrew range; configurable; if a future conflict, change `--title-id` (NPDM/NACP/CNMT all come from it). |

---

## 10. Hardware test plan (for the coordinator / user)

**A. Prototype NSP (current v5 ELF, validates packaging/install/launch mechanics only).** It still resolves
Content through cwd → SD, so:
1. With `/switch/StardewMAPI-nx/Content` **still present** on the SD (current state): install
   `C:\Users\DreadLord\AppData\Local\Temp\opencode\nsp\full\out\0100535444570000.nsp` via DBI MTP (Explorer →
   `Switch` → `6: NAND install` or `5: SD Card install` → paste; wait for "Installation complete"; the source
   is removed by DBI), or copy it to the SD (`mtp-tool`) and use DBI → Browse SD Card → Install.
   Expect: home-menu tile "StardewMAPI-nx"; launch (no title takeover) → black screen during init → game
   title screen; `sdmc:/switch/StardewMAPI-nx/logs/launcher.log` (read via `tools\mtp-tool ls --path switch/StardewMAPI-nx/logs`, copy it
   read-only) shows `--- starting log ---`, `libnx heap: … (~15xx MB)`, `mono heap: … (~15xx MB)` (proves the
   **Application memory split**, not the 1024/512 MB applet/NeXium numbers), `ICU initialized`, `CLDR
   version: 47.0.0.0`, `registering AOT modules`, `managed HOME=/switch/StardewMAPI-nx/home`, `mono_jit_init`, `Loading
   assembly /Stardew Valley.dll`, `mono_jit_exec`, then SDL/Vulkan/NVK lines and game log lines; **no**
   `ErrorLogs/` under `sdmc:/switch/StardewMAPI-nx/home/.local/share/StardewValley/`, `startup_preferences` updated, NVK
   cache written. Exit with HOME; relaunch once.
2. Negative content-root probe (same prototype): temporarily rename SD `/switch/StardewMAPI-nx/Content` →
   `/switch/StardewMAPI-nx/Content.bak` (or delete after a backup) → launch the prototype NSP → it must fail at content
   load (launcher.log ends in a content/FileNotFound error; the ErrorLogs dir or a fatal error applet may
   appear). This proves the content root is still SD and that the RomFS Content is not being used yet; restore
   the folder afterwards. (If you only want to test whether RomFS Content is visible at all without the
   follow-up patch, no managed observation exists — skip this and wait for the follow-up build.)
3. Uninstall via DBI → Browse installed applications → delete title → confirm space returns; confirm
   `/switch/StardewMAPI-nx/home` (saves/config) is untouched.

**B. Follow-up NSP build (after §7.3 lands: GamePatcher content-root pass + launcher mirror).**
1. Build with `stage_patch.sh --content-root romfs:/Content` → `stage_aot.sh` → `stage_link.sh` →
   `stage_nsp.sh`; install via DBI MTP.
2. Move `/switch/StardewMAPI-nx/Content` away (keep a backup elsewhere on the PC). Launch the NSP from the home menu.
   Success: title screen + 60 Hz loop (as in v5 NeXium), `launcher.log` contains the NSP-content line
   (`NSP romfs Content detected, ContentHashes.json mirrored to SD`) and reaches the game loop; SD now has
   only `/switch/StardewMAPI-nx/Content/ContentHashes.json` (243,130 B), `/switch/StardewMAPI-nx/{logs,home,tmp}`; no `ErrorLogs/`,
   no per-asset errors in the log; `launcher.log` shows the 1.5 GB/1.5 GB heap split.
3. Save the game once (new farm or load) and verify files under
   `sdmc:/switch/StardewMAPI-nx/home/.local/share/StardewValley/Saves/…`; reload, quit, relaunch.
4. If install fails: note DBI's exact error; check `/config/sys-patch/log.ini` (or sys-patch overlay) that
   `es`, `fs` (nocntchk/noncasigchk), `ldr` patches are "Patched"; reboot CFW (UltraNX) so sys-patch runs at
   boot2; retry. If launch fails with "corrupted data": DBI "Check integrity" on the title, sys-patch status,
   and try `--key-generation 17` (uses `key_area_key_application_10`, present) or the NRO fallback.
5. Only after B passes: retire the SD Content copy / NRO (keep `stage_package.sh` as the documented fallback).

---

## 11. Links

* hacBrewPack (mirror, v3.05): https://github.com/rlaphoenix/hacBrewPack (template: `template/npdm.json`, `template/Makefile`; README key list, `--keygeneration`)
* hactool 1.4.0: https://github.com/SciresM/hactool/releases/tag/1.4.0
* switch-tools `elf2nso` (LZ4 compression, NsoHeader): https://github.com/switchbrew/switch-tools/blob/master/src/elf2nso.c ; `npdmtool`: `.../src/npdmtool.c`
* libnx: https://github.com/switchbrew/libnx (`nx/source/runtime/devices/fs_dev.c` `fsdev_getfspath`/`fsdev_chdir`; `nx/source/runtime/devices/romfs_dev.c` `romfsMountFromCurrentProcess`/`romfsMountCommon`; `nx/include/switch/runtime/devices/romfs_dev.h` `romfsInit`)
* Atmosphère 1.12.3 (23.6.0 support, hbl 2.4.5, hbmenu 3.6.1): https://github.com/Atmosphere-NX/Atmosphere/releases/tag/1.12.3 ; 1.12.0 (23.0.0, `IStorageForBatchRead`): https://github.com/Atmosphere-NX/Atmosphere/releases/tag/1.12.0
* UltraNX 3.1 R4: https://github.com/Ultra-NX/UltraNX/releases/tag/3.1-R4
* sys-patch: https://github.com/impeeza/sys-patch (README patch groups, `config.ini` in Ultra.zip)
* DBI: https://github.com/rashevskyv/dbi (README §Run MTP responder: storages 1–9, NSZ support; latest release 912ru)
* NSZ: https://github.com/nicoboss/nsz
* Homebrew guide FAQ (sigpatches): https://switch.homebrew.guide/faq.html
* Homebrew title IDs / hacbrewpack range: https://wiki.gbatemp.net/wiki/List_of_Switch_homebrew_titleID
* hbloader-based NSP forwarder (fallback): https://gamebrew.org/wiki/Homebrew_Menu_Loader_Switch , https://github.com/Lesking72/HBMenu-Forwarder , forwarder `nextNroPath`: https://gbatemp.net/threads/generate-retroarch-nsp-forwarders-with-proper-icon-and-title.528775
* Project docs referenced: `vanilla-nro-bringup-v2.md` §2.4 (HOME/chdir evidence), `vanilla-nro-bringup-v3.md` §2/§3 (content opens at `/switch/StardewMAPI-nx//Content/…`), `vanilla-nro-bringup-v5.md`, `mod-bake-stage.md`, `native-launcher.md`.

---

## 12. Implementation

Implemented and validated on 2026-12-20: `scripts/stage_nsp.sh` (new stage), `scripts/build_hacbrewpack.sh` +
`scripts/docker/Containerfile.toolchain` (hacbrewpack v3.05), `scripts/nsp/{npdm.json,icon-256.jpg}`,
`src/native/main.c` (`ContentHashes.json` RomFS→SD mirror + `STARDEWMAPI_NX_CONTENT_ROOT`), the SMAPI host path
fixes (`src/StardewMAPI.Nx.Host`), README/notices updates and an end-to-end NSP build (678,531,800 B, SHA-256
`3d966dd34aed94d4803f3f78200291afa38b269f3b4075fedb6212cdbe9e077b`, hactool validation passed). The GamePatcher
`nsp-content-root` pass + `stage_patch.sh --content-root`, CLI `nsp` stage and the hardware test remain follow-ups;
see [nsp-implementation.md](nsp-implementation.md) for the stage contract, outputs, tooling, host/launcher
changes, e2e results and remaining gaps.

**Update 2026-12-21 (branch `work/nsp-content-root`):** the GamePatcher `nsp-content-root` pass and
`stage_patch.sh --content-root [ROOT]` are now implemented (`GameRunner..ctor` becomes an environment-gated root:
`romfs:/Content` when the launcher sets `STARDEWMAPI_NX_CONTENT_ROOT`, `"Content"` on SD otherwise;
`LocalizedContentManager.GetContentRoot()` returns `"/switch/StardewMAPI-nx/Content"`), the launcher mirrors `romfs:/smapi-internal`
and `romfs:/Mods` to the SD paths SMAPI reads (preserving user config files), and Baking's default
`HostModsPath`/`BakedModEntry.DirectoryPath` moved to `/switch/StardewMAPI-nx/Mods`. The NSP itself must be rebuilt through
`stage_patch --content-root romfs:/Content` → `stage_aot` → `stage_link` → `stage_nsp` and hardware-tested; see
[nsp-implementation.md](nsp-implementation.md) §8 for the pass IL, resolution matrix, mirror policy, real-DLL proof
and verification.
