# NSP size comparison: official Stardew Valley NSPs (1.5 GB) vs StardewMAPI-nx NSP (~700 MB)

Date: 2026-12-22. Read-only inspection; no repo files changed except this new file; no commits/push.
No key material is reproduced here (only key names / derived facts). The official NSPs were mounted read-only.

Inputs:

| Image | Bytes | Notes |
|---|---:|---|
| `Stardew Valley [0100E65002BB8000][v0].nsp` | 921,195,344 (921.20 MB / 878.52 MiB) | official base, title `0100e65002bb8000`, CNMT version 0, NACP display version **1.2.34** |
| `Stardew Valley [0100E65002BB8800][v1310720].nsp` | 703,008,592 (703.01 MB / 670.44 MiB) | official update, patch title `0100e65002bb8800`, CNMT version 0x00140000 = 1,310,720, NACP display version **1.6.15.13** |
| `StardewMAPI-nx-0.1.0-mods-json-sdk-v9023.nsp` | 673,819,352 (673.82 MB / 642.60 MiB) | ours, title `0100535444570000`, CNMT version 0, NACP display version `0.1.0-mods-json` |
| desktop `Steam/.../Stardew Valley/Content` | 561,626,710 (3,561 files) | reference for our embedded content |

Tools: `hactool` 1.4.0 (devkitPro build 2022-02-24) inside `stardewmapi-nx-toolchain:20260219-rel3`, plus small
Python/C helpers (in `%TEMP%\opencode\nsp-size-analysis\tools\`) for PFS0/CNMT/NCA-header/NSO/RomFS parsing and for
the update's BKTR patch NCA (hactool 1.4.0 rejects that NCA with `Invalid BKTR layout!`, see §6). The reconstructed
update RomFS was verified against the NCA's full IVFC SHA-256 hash chain (levels 0–5 all match).

---

## 1. Short answer

1. **The 1.5 GB is two full images, not one game.** Official base (921.2 MB) + official update (703.0 MB) =
   **1,624.2 MB (1.51 GiB)**. The update is a *patch title* (`0100e65002bb8800`, CNMT type `0x81`): it does **not**
   replace or delete the base title on the console — the base NCAs stay installed and the update adds its own
   NCAs. So the official installed footprint for 1.6.15.13 is ~1.62 GB, of which ~900 MB is the old 1.2.34 base copy.
2. **Our 673.8 MB is one standalone current-version title** (base + update combined, 1.6.15 game data, 3 NCAs).
   It is almost exactly the size of the official **update alone** (703.0 MB): 673.8 vs 703.0 MB.
3. **Nothing gameplay-relevant is missing in ours.** Our RomFS `Content/` is the complete desktop 1.6.15
   `Content` tree: 3,561 files / 561,626,710 B, path-for-path and byte-size identical to
   `Steam/.../Stardew Valley/Content`. Official Switch `Content` has the *same* game files (3,553 of them) plus
   `manifest.txt`; the differences are packaging, not extra content: Switch XNB files are rebuilt for platform
   `S` with LZ4 compression (flag 0x40) instead of desktop platform `w` with LZX (flag 0x81), so they are
   ~1.45–1.54× bigger; Switch XWB banks are ~21 MB bigger; and the Switch build has no `.fnt` files / no
   `ContentHashes.json`.
4. **It is not compression of the NSP.** None of the NCAs is compressed at NCA/RomFS level: no LZ4 section
   compression, no sparse sections; RomFS data is stored raw inside the NCA (IVFC hash tree + raw data). Official
   and ours use the same scheme. The only compression is inside the NSO executable (LZ4, used by both) and inside
   individual desktop XNB files. The update's BKTR "delta" saves only **1.21 MB** (0.2 %) against the base.
5. **Where the ~950 MB difference actually comes from** (our 673.8 MB vs official 1,624.2 MB):
   - **−921.2 MB**: we do not ship the old 1.2.34 base image. Base is bigger mostly because its RomFS is 887.8 MB
     (1,990 files, v1.2.34 assets stored much less compactly: e.g. `LooseSprites/Cursors.xnb` 6.35 MB in base vs
     0.43 MB in 1.6.15; plus the 410.3 MB `Wave Bank.xwb`).
   - **+44.5 MB on the official update side**: Switch `Content` 606.2 MB vs desktop 561.6 MB (platform-`S` LZ4 XNB
     ~+27 MB, Switch XWB audio ~+21 MB, a few smaller differences).
   - **+30.3 MB on the official update side**: official ExeFS 91.5 MB (main NSO 85.2 MB compressed from 210.3 MB
     decompressed, plus `rtld` 10 KB + `sdk` 6.2 MB Nintendo SDK modules) vs ours 61.2 MB (main NSO 61.16 MB
     compressed from 153.0 MB; our runtime is statically linked).
   - **−49.3 MB on our side** (not present officially): our AOT payload inside RomFS (84 root files 49.06 MB:
     `icudt77l.dat` 31.9 MB + managed/AOT DLLs ~17.2 MB) + `Mods/` 0.12 MB + `smapi-internal/` 0.11 MB.
   - **−2.45 MB on our side**: official update adds a Manual NCA (0.17 MB), a 2.48 MB Control NCA (26 icons in
     13 languages incl. `Acd_1/`, vs our 0.20 MB), a slightly bigger Meta NCA, ticket/cert (2.5 KB) and a 400 B
     PFS0 header (base Program NCA also has a 96 KB Logo section).
6. **Compression view:** ours stores 673.8 MB for 858.9 MB of raw inputs (ELF 247.7 MB + RomFS image 611.2 MB) =
   78.5 %; official update stores 703.0 MB for ~828.8 MB of decompressed parts = 84.8 %. Ours is if anything
   slightly *more* compressed per byte of content; the 1.5 GB is base+update duplication, old base assets and the
   different Switch asset/binary packaging — not a compression win.

---

## 2. PFS0 entries, versions, title IDs

`hactool -k prod.keys -t nca -i` on the extracted NCAs + own PFS0/CNMT parser (`tools/pfs0.py`, `tools/cnmtparse.py`).

### 2.1 PFS0 listings

Official base (921,195,344 B; PFS0 header 400 B; sum of entries 921,194,944 B):

| Size | Entry | Role |
|---:|---|---|
| 704 | `0100e65002bb80000000000000000003.tik` | ticket (Rights ID `0100e65002bb80000000000000000003`) |
| 1,792 | `0100e65002bb80000000000000000003.cert` | cert chain |
| 3,584 | `6dedbca3597fc40a7134aaf229dcf56e.cnmt.nca` | Meta (CNMT) |
| 920,256,512 | `1650ab6235ae16751ca5e220b414c3f1.nca` | **Program** |
| 823,296 | `947c6ed675ac0b628f3aeeb5fd21ac0d.nca` | Control |
| 109,056 | `47499eec0d5baf210c0b9206ac04b273.nca` | Manual |

Official update (703,008,592 B; PFS0 header 400 B; sum of entries 703,008,192 B):

| Size | Entry | Role |
|---:|---|---|
| 704 | `0100e65002bb88000000000000000003.tik` | ticket (Rights ID `0100e65002bb88000000000000000003`) |
| 1,792 | `0100e65002bb88000000000000000003.cert` | cert chain |
| 8,192 | `9acc01211dd5530b34c593d4f0810e0f.cnmt.nca` | Meta (CNMT) |
| 700,355,072 | `d11817aed845099f66eac23f95545d78.nca` | **Program** (BKTR patch NCA) |
| 2,476,032 | `af613c75def9d2c18ac87388426a2f9c.nca` | Control |
| 166,400 | `99636bbd132fcd13853be957a1c1ac42.nca` | Manual |

Ours (673,819,352 B; PFS0 header 216 B; sum of entries 673,819,136 B):

| Size | Entry | Role |
|---:|---|---|
| 4,096 | `6dbb38a7f651610575c9c1d6fa76fbb8.cnmt.nca` | Meta (CNMT), no `.tik`/`.cert` |
| 199,680 | `b7b8a4ae1215ee8055da8758ef26fdf3.nca` | Control |
| 673,615,360 | `bd52da7651eda6bc7f85bbc561fadaa9.nca` | **Program** |

### 2.2 Identity / versions

| | Official base | Official update | Ours |
|---|---|---|---|
| Base title ID (Program/Control/Manual NCA, CNMT title) | `0100e65002bb8000` | `0100e65002bb8000` (update title ID `0100e65002bb8800` in CNMT header) | `0100535444570000` |
| CNMT type | `0x80` Application | `0x81` Patch | `0x80` Application |
| CNMT version | 0 | `0x00140000` = 1,310,720 | 0 |
| NACP display version | **1.2.34** | **1.6.15.13** | `0.1.0-mods-json` |
| CNMT content entries | 3: Program, Control, Manual | 7: Program, Control, Manual + 4 entries of CNMT content type 6 (not present in the NSP; 109.8 + 2.5 + 0.21 + 0.05 MB = 112.6 MB; delta/fragment-type entries referenced in the CNMT's trailing history section) | 2: Program, Control |
| SDK version | Program 3.5.0.0, Control/Manual 3.5.0.0, Meta 4.1.0.0 | Program/Control/Manual 21.4.3.0, Meta 22.2.0.0 | 0.12.17.0 (hacbrewpack default) |
| NCA crypto | Program: Titlekey crypto (rights ID `...8000...0003`), Control/Manual: Standard crypto | Program: Titlekey crypto (rights ID `...8800...0003`), Control/Manual: Standard crypto | Standard crypto only (kaek index 0, key-area key default `0x04`), header sig zero → unsigned homebrew |
| Master key revision | 2 | 2 | 0 |
| Distribution | Download | Download | Download (hacbrewpack) |

Ticket/cert exist only in the official NSPs. The ticket's 16-byte encrypted title-key block (ticket offset 0x180)
is decrypted with `titlekek_02` via AES-128-ECB; the resulting title key decrypts the Program NCA's sections
(used only to inspect the images). hactool 1.4.0 accepts the encrypted block directly via `--titlekey=`.

---

## 3. Per-NCA layout

`tools/ncadump` (AES-XTS header decrypt) + `hactool -t nca -i`; sizes in bytes.

### 3.1 Official base Program NCA `1650ab62…` — 920,256,512 B (NCA3, Program, titlekey crypto)

| Part | Offset | Size | Details |
|---|---:|---:|---|
| NCA header | 0x0 | 3,072 | (+ 13,312 padding to 0x4000) |
| Section 2: Logo (PFS0) | 0x4000 | 98,304 | unencrypted (`crypt=1`); 2 files 20,489 + 51,019 B (Nintendo logo + startup movie) |
| Section 1: RomFS (IVFC) | 0x1c000 | 889,585,664 | IVFC hash tables (level 5 offset 0x1b8000 = 1,802,240) + RomFS image **887,774,436** + 8,988 pad |
| Section 0: ExeFS (PFS0) | 0x3507c000 | 30,556,160 | hash table 29,824 (0x7480) + PFS0 @0x8000, size 0x1d1b3ee = 30,520,302: `main` 26,331,822, `main.npdm` 1,476, `rtld` 7,099, `sdk` 4,179,745 |

### 3.2 Official update Program NCA `d11817ae…` — 700,355,072 B (NCA3, Program, titlekey crypto)

| Part | Offset | Size | Details |
|---|---:|---:|---|
| NCA header | 0x0 | 3,072 | (+ 13,312 padding to 0x4000) |
| Section 1: **BKTR** Patch RomFS | 0x4000 | 608,866,816 | `fs_type=ROMFS`, `crypt=4` (BKTR). Virtual IVFC space 607,663,616 B (hash tables 1,261,568 + RomFS image **606,401,864** + 184). Stored physically: patch data 606,454,480 B inside a 608,784,384 B span, relocation table 32,768 @0x24495000 (373 entries), subsection table 32,768 @0x2449d000 (631 entries), 16,896 trailer. 369 of 373 relocation ranges are patch; base-referenced bytes = **1,209,136** |
| Section 0: ExeFS (PFS0) | 0x244ad200 | 91,471,872 | hash table 44,640 (0xae60) + PFS0 @0xc000, size 0x572cae0 = 91,409,120: `main` 85,193,220, `main.npdm` 1,604, `rtld` 10,109, `sdk` 6,204,027 |

### 3.3 Ours Program NCA `bd52da76…` — 673,615,360 B (NCA3, Program, Standard crypto)

| Part | Offset | Size | Details |
|---|---:|---:|---|
| NCA header | 0x0 | 3,072 | |
| Section 0: ExeFS (PFS0) | 0xc00 | 61,194,752 | hash table 29,888 (0x74c0) + PFS0 @0x7600, size 0x3a54a81 = 61,164,161: `main` 61,163,093, `main.npdm` 972 |
| Section 1: RomFS (IVFC) | 0x3a5ce00 | 612,417,536 | IVFC hash tables (level 5 offset 0x134000 = 1,261,568) + RomFS image **611,150,332** + 5,636 pad |

No Logo section (hacbrewpack `--nologo`), no BKTR, no extra ExeFS modules (`rtld`/`sdk`). `hactool -y` on this NCA:
superblock hashes and IVFC levels 0–5 GOOD; NPDM signature GOOD (matches the self-signed ACID key);
Fixed-Key Signature and ACID Signature are zeros → FAIL, expected for unsigned homebrew (hacbrewpack self-signs).

### 3.4 Control / Manual / Meta NCAs

| NCA | Bytes | Layout |
|---|---:|---|
| base Control `947c6ed6…` | 823,296 | header 3,072 + RomFS 820,224 (image 737,948: `control.nacp` 16,384 + 8 icons × 90,062 = 736,880) |
| base Manual `47499eec…` | 109,056 | header 3,072 + RomFS 105,984 (image 24,044; 12 HTML/CSS/JS/XML support, health & legal notice files) |
| base Meta `6dedbca3…` | 3,584 | header 3,072 + CNMT section 512 |
| update Control `af613c75…` | 2,476,032 | header 3,072 + RomFS 2,472,960 (image 2,390,736; 28 files: 13 root icons × 90,062 + `control.nacp` 16,384 + `Acd_1/` with 13 icons × 91,144 + its own `control.nacp` 16,384) |
| update Manual `99636bbd…` | 166,400 | header 3,072 + RomFS 163,328 (image 81,244; 14 HTML/CSS/JS/XML files, incl. China/HK/TW/KR pages and a larger `ipnotices`) |
| update Meta `9acc0121…` | 8,192 | header 3,072 + CNMT section 5,120 |
| ours Control `b7b8a4ae…` | 199,680 | header 3,072 + RomFS 196,608 (image 107,108: `control.nacp` 16,384 + 1 icon 90,062) |
| ours Meta `6dbb38a7…` | 4,096 | header 3,072 + CNMT section 1,024 |

---

## 4. ExeFS / NSO binary comparison

`tools/exefs.py`, `tools/nso_nums.py` (NSO0 headers: flags `0x3f`, all three segments LZ4-compressed in all three).

| ExeFS | Official base | Official update | Ours |
|---|---:|---:|---:|
| `main` (NSO0) | 26,331,822 | 85,193,220 | 61,163,093 |
| — decompressed (text+ro+data) | 76,230,628 (38.35 + 34.72 + 3.16 MB) | 210,271,744 (130.31 + 64.80 + 15.16 MB) | 153,034,996 (113.09 + 39.18 + 0.77 MB) |
| — compression ratio (comp/decomp) | 0.345 | 0.405 | 0.400 |
| `main.npdm` | 1,476 | 1,604 | 972 |
| `rtld` (NSO0, Nintendo SDK) | 7,099 (9,988 decomp) | 10,109 (16,244 decomp) | — |
| `sdk` (NSO0, Nintendo SDK) | 4,179,745 (9,592,741 decomp) | 6,204,027 (12,078,852 decomp) | — |
| ExeFS PFS0 files total | 30,520,142 | 91,408,960 | 61,164,065 |
| ExeFS section in NCA | 30,556,160 | 91,471,872 | 61,194,752 |

Ours: the linked ELF is 247,693,088 B; `elf2nso` LZ4-compresses it to a 61,163,093 B NSO (24.7 % of ELF; NSO
also drops non-loaded ELF data). Official `main` is also an LZ4 NSO; it is bigger decompressed (210.3 MB vs
153.0 MB) and has two extra LZ4 NSO modules (`rtld`, `sdk`). Our devkitPro/libnx/MonoGame AOT runtime is linked
statically into `main` instead.

---

## 5. RomFS comparison (file counts, sizes, content)

Parsed directly from the RomFS images (`tools/romfs.py` → `logs/romfs-{base,update,ours}.json`;
official update image reconstructed from the BKTR NCA, §6).

| | Official base (1.2.34) | Official update (1.6.15.13) | Ours | Desktop Content (1.6.15) |
|---|---:|---:|---:|---:|
| RomFS image size | 887,774,436 | 606,401,864 | 611,150,332 | — |
| Files under `Content/` | 1,990 | 3,554 | 3,561 | 3,561 |
| `Content/` bytes | 887,647,231 | 606,176,441 | 561,626,710 | 561,626,710 |
| Other files | 0 | 0 | 122 (49,292,412 B) | — |
| Total files / bytes | 1,990 / 887,647,231 | 3,554 / 606,176,441 | 3,683 / 610,919,122 | 3,561 / 561,626,710 |

Ours `Content/` is identical (same 3,561 paths and byte sizes) to the desktop Content tree;
`ours-romfs.img` metadata overhead = 611,150,332 − 610,919,122 = 231,210 B (+512 B data offset).

### 5.1 Per top-level folder in `Content/` (count / bytes)

| Folder | Official update | Desktop (= ours Content) | Official base |
|---|---:|---:|---:|
| XACT | 4 / 518,924,236 | 4 / 497,745,846 | 3 / 410,343,616 |
| Fonts | 50 / 23,116,223 | 55 / 21,287,585 | 27 / 34,993,907 |
| Maps | 563 / 32,413,970 | 563 / 20,082,542 | 346 / 158,394,054 |
| LooseSprites | 156 / 11,156,285 | 156 / 7,417,062 | 69 / 83,696,049 |
| Data | 851 / 4,517,074 | 851 / 3,487,668 | 484 / 4,518,166 |
| Minigames | 53 / 4,936,860 | 53 / 3,467,984 | 27 / 31,079,543 |
| Characters | 872 / 4,649,503 | 872 / 3,350,538 | 705 / 13,665,108 |
| Strings | 732 / 3,424,998 | 732 / 2,691,460 | 98 / 1,451,649 |
| TileSheets | 41 / 1,759,220 | 41 / 1,104,080 | 18 / 18,323,962 |
| Portraits | 101 / 522,610 | 101 / 331,668 | 44 / 4,165,276 |
| `Content/` root | 1 / 118,257 | 1 / 243,130 | 93 / 104,062,689 |
| Buildings | 47 / 255,952 | 47 / 162,952 | 17 / 1,258,917 |
| TerrainFeatures | 38 / 201,434 | 38 / 131,252 | 30 / 19,168,694 |
| Animals | 43 / 141,458 | 43 / 96,822 | 26 / 1,640,610 |
| VolcanoLayouts | 1 / 37,810 | 1 / 23,990 | 0 |
| Effects | 1 / 551 | 3 / 2,131 | 0 |
| Mines | 0 | 0 | 3 / 884,991 |

### 5.2 Official update `Content/` vs desktop `Content/`

- Only in update: `manifest.txt` (118,257 B, plain CRLF file list) — replaces desktop `ContentHashes.json`
  (243,130 B JSON of MD5s).
- Only in desktop (not in official Switch update): `ContentHashes.json`, `Effects/ShadowRemove.mgfxo` (962 B),
  `Effects/ShadowRemoveMG3.8.0.xnb` (707 B), and 5 `.fnt` bitmap-font descriptors (`Fonts/Chinese.fnt` 910,907;
  `Fonts/Chinese_round/Chinese.fnt` 1,026,944; `Fonts/Japanese.fnt` 303,600; `Fonts/Korean.fnt` 1,376,828;
  `Fonts/Russian.fnt` 52,596). Total desktop-only ≈ 3.10 MB.
- Common: 3,553 files; 3,535 differ in size; sum(update − desktop) over common = **+48,347,148 B**. Overall
  update Content is +44,549,731 B (+7.9 %) vs desktop.
- **XNB packaging** (header bytes 0–5 of each file): desktop = `XNB` + platform `w` + version 5 + flags `0x81`
  (LZX-compressed, HiDef) for 3,541 of 3,549 XNB; official Switch = platform **`S`** + version 5 + flags `0x40`
  (LZ4-compressed) for 3,535 files, 14 files stay `w` (8 LZX + 6 uncompressed). Over the common XNB files:
  desktop 59,965,190 B vs Switch 87,133,948 B (**×1.45**; per-file ratios for files >10 KB: median 1.54, range
  0.18–1.85). The Switch rebuild is not "uncompressed vs compressed": it is a Switch-platform build compressed
  with LZ4 instead of LZX, so it is ~45–54 % larger.
- **XACT audio**: `Wave Bank.xwb` 479,954,030 (desktop 460,453,688, +19,500,342); `Wave Bank(1.4).xwb`
  38,936,740 (desktop 37,258,692, +1,678,048); `Sound Bank.xsb` 32,062 and `FarmerSounds.xgs` 1,404 identical
  size. Switch XWB banks are +21,178,390 B.

### 5.3 Official base (1.2.34) vs update (1.6.15.13)

Base `Content/` (1,990 files, 887,647,231 B) is an old, differently packed build:
- 548 files only in base (145,732,691 B), e.g. `busPeople.xnb` 7,569,493 at Content root, `Mines/*`, old map
  names; 2,112 files only in update (88,987,202 B); 1,439 common files with different sizes, where base is much
  larger: sum base(common) 741,047,686 vs update(common) 516,322,385 (+224.7 MB on base).
- Examples (base → update): `LooseSprites/Cursors.xnb` 6,352,981 → 432,628; `TileSheets/animations.xnb`
  8,519,765 → 70,581; `Fonts/Chinese_0.xnb` 4,194,389 → 700,498; `Wave Bank.xwb` 410,317,055 → 479,954,030
  (base's bank is smaller, update added the 1.6 audio).
- Net: base 887.6 MB vs update 606.2 MB → base 281.4 MB larger.

### 5.4 Ours: non-Content payload inside RomFS (49,292,412 B, 122 files)

| Path | Files | Bytes |
|---|---:|---:|
| Root (AOT runtime + managed/AOT DLLs) | 84 | 49,059,632 |
| `Mods/` (NPCMapLocations: manifest, assets, 16 i18n json) | 19 | 119,300 |
| `smapi-internal/` (metadata, config, blacklist, 16 i18n json) | 19 | 113,480 |

Largest root files: `icudt77l.dat` 31,895,376; `Stardew Valley.dll` 5,391,872; `System.Private.CoreLib.dll`
2,764,288; `System.Private.Xml.dll` 1,330,688; `SaveSerialization.dll` 1,298,944; `MonoGame.Framework.dll`
764,928; `StardewModdingAPI.dll` 660,480; `System.Net.Http.dll` 546,304; `System.Linq.Expressions.dll` 481,792;
... down to `aot_config.ini` 1,504. These are the trimmed managed/AOT assemblies and ICU data; official Switch
ships no managed assemblies (its game logic is native ARM code in the Program NSO + `sdk`).

---

## 6. The official update Program NCA is a BKTR patch (and why base+update are both kept)

- Update CNMT is a Patch (`type 0x81`, title `0100e65002bb8800`, version 0x00140000), with Program NCA
  `d11817ae…` using `crypt_type=4` = **BKTR** (patch RomFS) for Section 1.
- BKTR superblock (in the decrypted NCA header): relocation table at 0x24495000 size 0x8000 (`BKTR`, v1, 373
  entries), subsection table at 0x2449d000 size 0x8000 (`BKTR`, v1, 631 entries).
- Reconstructed virtual data: 607,663,616 B = **606,454,480 B patch data + 1,209,136 B read from base**
  (369 of 373 relocation ranges are patch; the 4 base ranges are: part of `Content/Fonts/SmallFont.ja-JP.xnb`
  392,592 B, part of `Content/Fonts/SmallFont.zh-CN.xnb` 79,728 B, part of `Content/Fonts/SpriteFont1.ja-JP.xnb`
  472,864 B and one 263,952 B chunk inside `Content/XACT/Wave Bank.xwb` — bytes unchanged since 1.2.34). I.e. the
  update's RomFS reuses only ~1.2 MB from the base NCA; the old base is so different (1.2.34 → 1.6.15) that delta
  compression buys almost nothing.
- Validity check: the reconstructed virtual section passes the full IVFC hash chain from the NCA header:
  `sha256(level0) == superblock master_hash`, and levels 1..5 hashes match their parent tables (all True,
  including the last partial 0x3548-byte block zero-padded to 0x4000 as the format requires).
- Because the update Program NCA is a patch NCA referencing the base Program NCA, the base title must stay
  installed. Installing base + update therefore stores:
  - base: 920,256,512 + 823,296 + 109,056 = 921,188,864 B (+ ticket/cert/CNMT/PFS0 = 921,195,344 B image)
  - update: 700,355,072 + 2,476,032 + 166,400 = 702,997,504 B (+ ticket/cert/CNMT/PFS0 = 703,008,592 B image)
  - total ≈ **1,624.2 MB (1.51 GiB)** on SD/NAND, no NCA-level dedup (only the 1.2 MB virtual base reads).
- Note on tooling: the container's `hactool` 1.4.0 refuses the update Program NCA with `Invalid BKTR layout!`
  because it requires `subsection_header.offset + subsection_header.size == section size` exactly, while here
  the subsection table ends at 0x244a5000 and the section ends at 0x244a9200 (0x4200 trailer). The same equality
  check is present in hactool master `nca.c` (`nca_process_bktr_section`). Extraction was therefore done with
  `tools/bktr_meta.py` + `tools/bktr_reconstruct.py` (AES-128-CTR with titlekey; BKTR per-subsection counter
  values; relocation mapping; verified by IVFC).

---

## 7. Ours: 673,819,352 B composition

| Component | Bytes | Notes |
|---|---:|---|
| PFS0 header | 216 | 3 entries |
| Meta CNMT NCA | 4,096 | header 3,072 + 1,024 |
| Control NCA | 199,680 | header 3,072 + RomFS 196,608 (1 icon + NACP) |
| Program NCA | 673,615,360 | header 3,072 + ExeFS 61,194,752 + RomFS 612,417,536 |
| — ExeFS section | 61,194,752 | hash table 29,888 + PFS0 @0x7600 (61,164,161) + 383 pad |
| — ExeFS PFS0 content | 61,164,065 | `main` NSO 61,163,093 (LZ4 of 153,034,996 decompressed; ELF 247,693,088) + `main.npdm` 972 |
| — RomFS section | 612,417,536 | IVFC hash tables 1,261,568 (level 5 offset 0x134000) + RomFS image 611,150,332 + 5,636 pad |
| — RomFS image | 611,150,332 | metadata 231,210 (+512) + file data 610,919,122 |
| — — `Content/` | 561,626,710 | 3,561 files = desktop 1.6.15 Content exactly |
| — — root AOT files | 49,059,632 | 84 files (`icudt77l.dat` 31,895,376 + 17,164,256 in managed/AOT DLLs + `aot_config.ini`) |
| — — `Mods/` | 119,300 | 19 files |
| — — `smapi-internal/` | 113,480 | 19 files |

All NCAs are encrypted with AES-CTR/XTS (Standard crypto, key area key derived from
`key_area_key_application_00`), i.e. the payload is *encrypted, not compressed*. Our NSP's "raw" equivalent is
ELF 247.69 MB + RomFS image 611.15 MB = 858.84 MB → 673.82 MB stored (78.5 %); the 186.5 MB saved vs the ELF
is `elf2nso` LZ4 compression. Official update: main NSO 210.27 MB + rtld/sdk 12.09 MB + RomFS 606.40 MB =
828.76 MB decompressed → 703.01 MB stored (84.8 %). Official base: main 76.23 + rtld/sdk 9.60 + RomFS 887.77 =
973.60 MB → 921.20 MB stored (94.6 %).

---

## 8. Why 1.5 GB vs ~700 MB — arithmetic

| | Bytes | MB / MiB |
|---|---:|---:|
| Official base NSP | 921,195,344 | 921.20 / 878.52 |
| Official update NSP | 703,008,592 | 703.01 / 670.44 |
| **Official base + update** | **1,624,203,936** | **1,624.20 / 1,548.96** |
| Ours NSP | 673,819,352 | 673.82 / 642.60 |
| Difference | 950,384,584 | 950.38 / 906.36 |

Exact reconciliation (all terms are measured NCA/PFS0 byte counts; 1,624,203,936 − 673,819,352 =
950,384,584):

| Step | Bytes | Running |
|---|---:|---:|
| Official base NSP — not shipped by ours at all | −921,195,344 | 703,008,592 |
| Official update NSP vs ours NSP → break down the remaining 29,189,240 B: | | |
| — RomFS section: update 608,866,816 vs ours 612,417,536 | | |
|    update `Content/` 606,176,441 vs ours `Content/` 561,626,710 (Switch build +44,549,731) | +44,549,731 | |
|    non-content inside RomFS section: update 2,690,375 (IVFC hash tables 1,261,568 + RomFS metadata/pad 225,423 + virtual leftover 184 − base-referenced bytes 1,209,136 + unreferenced physical span 2,329,904 + BKTR relocation table 32,768 + subsection table 32,768 + trailer 16,896) vs ours 50,790,826 (IVFC hash tables 1,261,568 + metadata 231,210 + pad 5,636 + non-Content files 49,292,412) | −48,100,451 | −3,550,720 |
| — ExeFS section: update 91,471,872 vs ours 61,194,752 | +30,277,120 | 26,726,400 |
| — update Program NCA padding 0xc00→0x4000 (13,312) vs none in ours | +13,312 | 26,739,712 |
| — Control NCA: update 2,476,032 vs ours 199,680 | +2,276,352 | 29,016,064 |
| — Manual NCA: update 166,400 vs none | +166,400 | 29,182,464 |
| — Meta NCA: update 8,192 vs ours 4,096 | +4,096 | 29,186,560 |
| — ticket + cert: update 2,496 vs none | +2,496 | 29,189,056 |
| — PFS0 header: update 400 vs ours 216 | +184 | **29,189,240** |
| Official base (921,195,344) + update-vs-ours delta (29,189,240) | | **950,384,584** |

The big, easy-to-remember terms: **−921.2 MB** (no old 1.2.34 base image), **+44.5 MB** (official Switch
`Content/` bigger than desktop `Content/`), **+30.3 MB** (official update ExeFS bigger than ours), **−49.3 MB**
(our AOT payload in RomFS that official has no equivalent of), **+2.5 MB** (official Manual + bigger Control),
**+13 KB** (update Program NCA padding) — net 29.19 MB difference between the official update and our NSP,
plus the 921.2 MB base image = 950.4 MB.

---

## 9. Is anything missing in our build that matters?

| Item official has | Size | In ours? | Does it matter for gameplay? |
|---|---:|---|---|
| Game data `Content/` (all XNB, XWB, XSB, XGS, fonts) | 606.2 MB (Switch build) | Yes — full desktop 1.6.15 `Content/`, 561.6 MB, 3,561 files = exact desktop set | No content missing. Same 3,553 game files; Switch variants are platform-`S` LZ4 XNBs and slightly larger XWB audio of the *same* assets. Our MonoGame/AOT runtime loads the desktop XNBs (platform `w`, LZX) — this is the asset set the port was brought up with. |
| `manifest.txt` (Switch file list) | 118 KB | No; ours uses desktop `Content/ContentHashes.json` (243 KB) | No — our game code reads `ContentHashes.json` (desktop behaviour); `manifest.txt` is only Switch's own file list. |
| `.fnt` bitmap font descriptors (5 files) | 3.10 MB | No (not in Switch build either) | No — desktop-only BmFont descriptors; official Switch uses its rebuilt XNB fonts. Ours uses desktop fonts + .fnt as shipped on desktop. |
| Manual NCA (HTML support/health/legal pages) | 166 KB | No | No — digital manual/legal notices only. |
| Control NCA extras (26 icons in 13 languages, `Acd_1/` icons) | 2.48 MB vs our 0.20 MB | 1 icon, English NACP only | No — home-menu metadata; ours boots/installs fine with 1 icon. |
| Logo section (Nintendo logo + startup movie) | 96 KB (base Program NCA) | No (`--nologo`) | No — boot logo/movie only. |
| `rtld` + `sdk` ExeFS modules (Nintendo SDK runtime) | 6.21 MB (update) | No — libnx/devkitPro runtime + AOT code statically in `main` NSO | No — our `main` is 61.16 MB (153 MB decompressed) and self-contained. |
| Ticket + cert | 2.5 KB / NSP | No (unsigned homebrew) | Not gameplay; requires ES/FS/loader signature patches (UltraNX sys-patch), as already documented for the NSP. |
| Switch-format XNB/XWB rebuild | +44.5 MB | Uses desktop files | No gameplay content difference; official-only size difference. |
| (ours only) AOT runtime payload in RomFS | 49.06 MB (84 files: `icudt77l.dat` 31.9 MB + DLLs 17.2 MB) + Mods/smapi-internal 0.23 MB | Yes | Needed by our MonoGame/.NET AOT + SMAPI build; explains why our RomFS image (611.2 MB) is close to the official update's (606.4 MB) even though our Content is 44.5 MB smaller. |

Nothing in the official images corresponds to missing game assets, maps, audio, localizations or code needed by
StardewMAPI-nx. The official-only items are platform packaging (Manual, bigger Control, logo, ticket/cert,
Nintendo SDK modules) or the same game assets re-encoded for Switch (`S` XNB / XWB).

---

## 10. Reproduction / verification commands

Scratch: `%TEMP%\opencode\nsp-size-analysis\` (`tools/`, `logs/`, extracted NCAs/RomFS were temporary).
Official NSPs were bind-mounted read-only; keys were bind-mounted read-only (`prod.keys`; only key names ever
read/used; no key bytes printed or written to the repo).

```sh
# inside stardewmapi-nx-toolchain:20260219-rel3 (bind mounts: /official, /unified, /keys ro; /work = scratch)
python3 /work/tools/pfs0.py list "/official/Stardew Valley [0100E65002BB8000][v0].nsp" \
  "/official/Stardew Valley [0100E65002BB8800][v1310720].nsp" \
  "/unified/StardewMAPI-nx-0.1.0-mods-json-sdk-v9023.nsp"
python3 /work/tools/pfs0.py extract <nsp> /work/nsp-<x>            # NCAs
python3 /work/tools/cnmtparse.py                                    # CNMT: title id/version/type/contents
hactool -k /keys/prod.keys -t nca -i --disablekeywarns <nca>        # NCA info (ours + official Control/Manual/Meta)
hactool -k /keys/prod.keys --titlekey=<titlekey from ticket> -t nca -i <base Program NCA>
/work/ncadump <nca> /keys/prod.keys                                 # AES-XTS header decrypt: sections, IVFC, BKTR superblock
python3 /work/tools/ticket.py <tik>                                 # titlekey (AES-128-ECB, titlekek_02) — never printed
python3 /work/tools/bktr_meta.py                                    # BKTR relocation/subsection metadata (373 / 631 entries)
python3 /work/tools/bktr_reconstruct.py                             # rebuild virtual RomFS; IVFC levels 0..5 verified True
python3 /work/tools/romfs.py <romfs.img> /work/logs/romfs-<x>.json  # file lists + per-folder sizes
python3 /work/tools/compare.py                                      # base / update / ours / desktop diffs
python3 /work/tools/xnbcheck.py                                     # XNB platform+flags histogram, size sums
python3 /work/tools/exefs.py ; python3 /work/tools/nso_nums.py      # ExeFS PFS0 entries and NSO0 segment sizes
```

Key results that ground the conclusions:
- PFS0 listings: §2.1 (sums equal file sizes exactly for all three NSPs).
- `hactool`/`ncadump` NCA sizes and section offsets: §3 (all sum checks equal NCA sizes; e.g. ours
  3,072 + 61,194,752 + 612,417,536 = 673,615,360).
- NSO0 headers: §4 (`main` compressed/decompressed sizes/ratios; `rtld`/`sdk` present only officially).
- RomFS: §5 (ours Content = desktop Content: 3,561 files / 561,626,710 B, `diff count: 0`; update vs desktop:
  3,553 common + `manifest.txt`, 3,535 size diffs, +48,347,148 B over common; XNB flags desktop `w/0x81` vs
  Switch `S/0x40`; common XNB sizes 59,965,190 vs 87,133,948 B; XWB +21,178,390 B).
- BKTR: relocation 373 entries, virtual 607,663,616 B = 606,454,480 patch + 1,209,136 base; IVFC chain levels
  0–5 all match (`bktr-reconstruct.txt`).
- Desktop Content: `3,561 files / 561,626,710 B` (PowerShell `Get-ChildItem -Recurse -File`), identical to
  ours Content.

## 11. Caveats

- `hactool` 1.4.0 cannot dump the update Program NCA directly (`Invalid BKTR layout!`); its info was obtained by
  local header decryption and the RomFS by the custom BKTR reconstructor, cross-checked by the IVFC SHA-256
  chain. The IVFC chain covers the whole 606.4 MB virtual RomFS image (37,012 blocks), so the extracted update
  file list is byte-exact.
- The 4 CNMT content-type-6 entries of the update (112.6 MB, not in the update NSP) were not extracted; they are
  not part of the NSP from the user either and do not affect the size comparison of the NSP images.
- "Installed footprint" counts NCA bytes as-is (1,624.2 MB official base+update vs 673.8 MB ours); console
  filesystem overhead, tickets in NAND and save data are not included.
