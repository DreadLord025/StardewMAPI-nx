# NSP packaging implementation (`stage_nsp.sh`, hacbrewpack tooling, launcher/host NSP support)

Status: **implemented and host-verified** (2026-12-20). `scripts/stage_nsp.sh` builds a complete unsigned
homebrew NSP from the `bringup-v5` link outputs and the 3,561-file `Content/` tree inside
`stardewmapi-nx-toolchain:20260219-rel3`; the launcher `ContentHashes.json` mirror and the SMAPI host path fixes
are in the tree and compile/test clean (not yet linked into a new ELF/NSP). The GamePatcher `nsp-content-root`
IL pass and `stage_patch.sh --content-root` are a separate follow-up; the CLI `nsp` stage and the hardware test
remain open. Design and rationale: [nsp-packaging.md](nsp-packaging.md).

No game files or keys were written to the repository; the built NSP lives only in
`C:\Users\DreadLord\AppData\Local\Temp\opencode\nsp-e2e\out\`; no SD/MTP write was performed; nothing was
committed or pushed.

---

## 1. Files changed

| File | Change |
|---|---|
| `scripts/stage_nsp.sh` (new) | NSP packaging stage: preflight (inputs, key **names**, icon 256×256 JPEG, free space), `elf2nso`, `npdmtool` (pinned NPDM template), `nacptool`, RomFS staging (link romfs + Content + overlays + optional `smapi-internal/`/`Mods/` data), `hacbrewpack`, python3 PFS0 check + `hactool` NCA verification, publish `<out>/StardewMAPI-nx-<version>.nsp` + `nsp-manifest.json`, cleanup. |
| `scripts/build_hacbrewpack.sh` (new) | Reproducible hacbrewpack v3.05 build from the pinned tarball (`--source-dir` offline option) into `<workdir>/toolchain/hacbrewpack`; re-executes itself in the toolchain image when run on a Docker host. |
| `scripts/docker/Containerfile.toolchain` | Adds `HACBREWPACK_COMMIT`/`HACBREWPACK_URL`/`HACBREWPACK_SHA256` args and a layer that verifies the tarball SHA-256, builds hacbrewpack with `make`, installs it at `${DEVKITPRO}/tools/bin/hacbrewpack` and copies `LICENSE`, `LICENSES/` and `README.md` to `/usr/share/doc/hacbrewpack`. |
| `scripts/nsp/npdm.json` (new) | NPDM template (`Application`, pool 0, 3 cores `highest_cpu_id 2`, 1 MiB stack, priority 44, FS permissions `0xFFFFFFFFFFFFFFFF`, service `*`, syscalls 0x00–0x78, `allow_debug`, `application_type 1`, `min_kernel_version 0x30`, handle table 512); `--title-id` substitutes `title_id`. |
| `scripts/nsp/icon-256.jpg` (new) | Generated 256×256 JPEG default icon (4,237 B, no EXIF, simple geometric star; no copyrighted art). |
| `scripts/README.md` | `stage_nsp.sh` + `build_hacbrewpack.sh` status rows, NSP quick-start step, stage contract/outputs/manifest/exit codes/tooling, env vars (`STARDEWMAPI_NX_PROD_KEYS`/`_KEYS`, `_HACBREWPACK`, `_HACTOOL`), exit codes. |
| `src/native/main.c` | `launcher_mirror_romfs_content_manifest()`: when `romfs:/Content/ContentHashes.json` exists, sets `STARDEWMAPI_NX_CONTENT_ROOT=romfs:/Content`, creates `sdmc:/stardew/Content`, compares/copies `ContentHashes.json` (16 KiB chunks) and logs the NSP-content line; no-op for NRO/SD builds. |
| `src/StardewMAPI.Nx.Host/SwitchHostPaths.cs` | POSIX-rooted SD paths (`/stardew`, `/stardew/Mods`, `/stardew/logs`, `/stardew/home/.local/share/StardewValley`, `/stardew/smapi-internal`), `SdContentPath`, `RomfsContentPath`, `ContentRootEnvVar`, `ContentPath` property + `ResolveContentPath()`. |
| `src/StardewMAPI.Nx.Host/SwitchPlatformHost.cs`, `SwitchHostBootstrap.cs` | XML docs updated for the POSIX paths and the `ContentPath` resolution (code defaults already use `SwitchHostPaths`). |
| `tests/StardewMAPI.Nx.Baking.Tests/BootstrapTests.cs` | Updated the path expectations to the POSIX values and added `Host_ContentPath_UsesLauncherRomfsEnvironment` (SD fallback, `STARDEWMAPI_NX_CONTENT_ROOT=romfs:/Content` override, blank value fallback). |
| `THIRD_PARTY_NOTICES.md` | hacbrewpack (GPL-2.0, vendored mbedtls, `LICENSES/hactool.LICENSE` + `LICENSES/switch-tools.LICENSE`), hactool and switch-tools rows. |
| `docs/research/nsp-implementation.md` (this file) + pointer in `docs/research/nsp-packaging.md` | Implementation contract/results. |

Not modified: `src/StardewMAPI.Nx.GamePatcher`, `scripts/stage_patch.sh`, `src/StardewMAPI.Nx.Cli`,
`scripts/stage_package.sh`/`stage_aot.sh`/`stage_bake.sh`/`stage_prepare.sh`/`stage_link.sh`, `src/StardewMAPI.Nx.Baking`
(including `StardewMAPI.Nx.Baking.csproj` — the existing `<EmbeddedResource>` items already embed the three Host
sources, so no csproj change was needed), `.sln`, README×4, `docs/ARCHITECTURE.md`, the plan.

---

## 2. `scripts/stage_nsp.sh`

```sh
/repo/scripts/stage_nsp.sh --workdir /workdir --keys /keys/prod.keys [options]
```

| Option | Default | Meaning |
|---|---|---|
| `--workdir PATH` | `$STARDEWMAPI_NX_WORKDIR` / `~/.cache/stardewmapi-nx` | Work root; stage dir `<workdir>/build/nsp`. |
| `--link-dir PATH` | `<workdir>/build/link` | Inputs `StardewMAPI-nx.elf`, `romfs/`, `build/StardewMAPI-nx.nacp`, optional `link-manifest.json` (title/author/version defaults). |
| `--prepare-dir PATH` | `<workdir>/build/prepare` | `game/Content`, `overlay/content`, `mods/`, `prepare.json`. |
| `--patch-dir PATH` | `<workdir>/build/patch` | `content-overlay/`. |
| `--bake-dir PATH` | `<workdir>/build/bake` | `smapi-internal/`, `bake.json` (optional). |
| `--content-dir PATH` | `<prepare-dir>/game/Content` | Content tree to embed (requires `ContentHashes.json`); required unless `--no-content`. |
| `--no-content` | off | Structure/debug NSP without `Content/`. |
| `--user-content PATH` | — | Extra Content overlay, repeatable, merged last. |
| `--smapi-internal-dir PATH` | `<bake-dir>/smapi-internal` if present | Embedded at `romfs:/smapi-internal/`. |
| `--mods-dir PATH` | `<prepare-dir>/mods` if present | Non-DLL/non-PDB files embedded at `romfs:/Mods/<folder>/`. |
| `--no-mod-data` | off | Skip both optional mod-data trees. |
| `--keys PATH` | `$STARDEWMAPI_NX_PROD_KEYS` → `$STARDEWMAPI_NX_KEYS` → `~/.switch/prod.keys` | `prod.keys`, read-only. A path inside the repo is refused; only key **names** are checked/logged. |
| `--title-id HEX` | `0100535444570000` | Must match `^01[0-9a-f]{14}$` after lower-casing / stripping `0x`. |
| `--title`, `--author`, `--version` | `link-manifest.json` title/author; version from `$STARDEWMAPI_NX_VERSION` → `prepare.json` → `link-manifest.json` → `git describe` → `0.0.0-dev` | NACP fields; `nacptool --titleid=<id>` sets the title id. |
| `--icon PATH` | `<repo>/scripts/nsp/icon-256.jpg` | 256×256 JPEG; non-JPEG/wrong dimensions exit 1; EXIF warns. |
| `--key-generation N` | `1` | 1..32 → `key_area_key_application_<N-1 in 2-digit hex>`. |
| `--hacbrewpack PATH` | `$STARDEWMAPI_NX_HACBREWPACK` → PATH → `<workdir>/toolchain/hacbrewpack` → `/opt/devkitpro/tools/bin/hacbrewpack` | Missing → exit 3 with build hint. |
| `--hactool PATH` | `$STARDEWMAPI_NX_HACTOOL` → PATH → `/opt/devkitpro/tools/bin/hactool` | Optional; absent → warn + `validation.status: "skipped"`. |
| `--out-dir PATH` | `$STARDEWMAPI_NX_OUT_DIR` / `<workdir>/dist` | Must be outside the repo unless `STARDEWMAPI_NX_ALLOW_OUT_IN_REPO=1`. |
| `--keep-work` / `--keep-intermediate`, `--dry-run`, `--clean`, `-h/--help` | | Keep staged trees; preflight + print plan; accepted no-op (stage always rebuilt); help. |

**Preflight.** Tools (`elf2nso`, `npdmtool`, `python3`; `nacptool` optional — the link NACP is copied when absent;
`hacbrewpack`; `hactool` optional); input files and ELF magic; title id and keygen; key file exists/readable/outside
repo and contains `header_key` (or `header_kek_source` + `header_key_source`) and
`key_area_key_application_XX` (or the `key_area_key_application_source` + `aes_kek_generation_source` +
`aes_key_generation_source` triple) — values are never read into logs; Content dir + `ContentHashes.json`; icon
JPEG 256×256; free space ≥ 2.5× the estimated staged tree under the workdir and ≥ 1.5× under the out dir. A leftover
`*.svc-bak` in the link RomFS only warns.

**Steps.** (1) `elf2nso <elf> exefs/main`, verify `NSO0`; (2) `sed` title id into `npdm.json` + `npdmtool`
(`npdmtool`'s "Failed to get … (field not present)" lines are expected and go to `validation/npdmtool.log`), verify
`META`; (3) `nacptool --create <title> <author> <version> control.nacp --titleid=<id>`, verify NACP ≥ 0x4000, copy
icon to `control/icon_AmericanEnglish.dat`; (4) RomFS = `cp -a link/romfs/.` → Content (`--content-dir`, then
`prepare/overlay/content`, `patch/content-overlay`, `--user-content`) → optional `smapi-internal/` + `Mods/` data;
re-verify `Content/ContentHashes.json`; record counts/bytes/hashes; (5) `hacbrewpack -k <keys> --exefsdir …
--romfsdir … --controldir … --nologo --keygeneration N --titleid <id> --nspdir … --ncadir … --tempdir …
--backupdir …` (log redirected to `hacbrewpack.log`, never echoed); (6) python3 PFS0 validation: exactly 3 `.nca`
entries, one `.cnmt.nca`, non-empty, header + entries == file size → `validation/pfs0.json`; (7) when `hactool` is
present: `--disablekeywarns -k <keys> -t pfs0 -i/-x` then `-t nca -i` and `-y` on every extracted NCA → logs under
`validation/`, gate requires NCA3 magic, matching `Title ID`, a Program NCA (`Content Type: Program`) with
`NPDM Signature (GOOD)` and `IVFC Level 0..5 (GOOD)`; `Fixed-Key Signature (FAIL)` and ACID `Signature (FAIL)` are
expected for the self-signed homebrew NSP; (8) publish and write the manifest; (9) remove staging trees unless
`--keep-work` (keep `validation/` + `nsp-manifest.json`).

**Outputs.**
- `<out-dir>/StardewMAPI-nx-<SAFE_VERSION>.nsp` — naming decided to match `stage_package.sh`'s
  `StardewMAPI-nx-<version>.zip` (same `[^A-Za-z0-9._-] → _` sanitizing); hacbrewpack's raw `<title-id>.nsp` in
  `<workdir>/build/nsp/out/` is moved to this name (`nsp-manifest.json` records both the title id and the
  file name). No duplicate 678 MB copy is kept.
- `<out-dir>/nsp-manifest.json` = `<workdir>/build/nsp/nsp-manifest.json` (schema `stardewmapi-nx.nsp/1`): `status`,
  `version`, `titleId`, `title`, `author`, `keyGeneration`, `keys` {source note, `namesUsed`}, `content`
  {`embedded`, `romfsRoot` (`romfs:/Content`), `files`, `bytes`, `contentHashesJsonSha256`, `overlaysApplied`},
  `modData` {smapiInternal, mods}, `romfs` {files, bytes, `icuSha256`, `aotConfigSha256`}, `nsp` {path, fileName,
  bytes, sha256, format}, `pfs0` (header size + entries), `ncas` (name/role/bytes from hactool), `inputs`
  (link/prepare/bake manifest SHA-256, ELF bytes/SHA-256, link NACP, control NACP SHA-256, icon source/SHA-256),
  `tools` (hacbrewpack path/version/bytes/SHA-256; elf2nso/npdmtool/nacptool/hactool path/SHA-256 + hactool build
  string), `validation` {status, pfs0Structure, hactool, logs}, `timings` {buildSeconds, hacbrewpackSeconds},
  `installHint` (DBI MTP `5: SD Card install`/`6: NAND install` or SD copy + DBI Browse SD Card; unsigned needs
  signature patches; saves/logs stay on SD), `notes`. JSON is written by python3 and re-validated after the rename.
  No key material or key path is recorded.
- `<workdir>/build/nsp/validation/`: `npdmtool.log`, `pfs0.json`, `pfs0-info.txt`, `pfs0-extract.txt`,
  `ncas.json`, `<nca>.info.txt`, `<nca>.verify.txt`; with `--keep-work` also `npdm.json`, `exefs/`, `control/`,
  `romfs/`, `nca/`, `temp/`, `backup/`, `out/`, `hacbrewpack.log`.

**Exit codes.** `0` success/`--dry-run`; `1` invalid input, missing/unreadable keys or missing key names, missing
Content, hacbrewpack failure, failed PFS0/hactool validation; `3` missing `elf2nso`/`npdmtool`/`python3`/`hacbrewpack`.

**Key hygiene.** The key file is mounted read-only and passed to hacbrewpack/hactool in place; never copied into the
workdir or repo (a repo path is rejected); only key names are extracted (via `sed` on names) and logged; hactool is
always called with `--disablekeywarns`; hacbrewpack output is redirected to a log and not echoed (its summary prints
the public default key-area key 2 `04…`, not key material). Manifest carries key names only.

**Slot-in for the GamePatcher follow-up.** `stage_nsp.sh` consumes the same `<link-dir>` as `stage_package.sh` and
has no dependency on the patch pass: once `stage_patch.sh --content-root romfs:/Content` produces a content-root
patched ELF (via `stage_aot`/`stage_link`), `stage_nsp.sh` needs no interface change (optional follow-up: read
`patch.json` `contentRoot.mode` and record/warn in the manifest). Today the game still resolves Content from SD
(`/stardew/Content`) unless the ELF carries that pass; the NSP embeds `Content/` at `romfs:/Content` regardless.

---

## 3. hacbrewpack tooling

- **Pins** (in `Containerfile.toolchain`, `build_hacbrewpack.sh`): `rlaphoenix/hacBrewPack` v3.05 commit
  `745b16ecfc9ce055743067d200572204cb2aac6c`; tarball
  `https://github.com/rlaphoenix/hacBrewPack/archive/745b16ecfc9ce055743067d200572204cb2aac6c.tar.gz` SHA-256
  `73e1d7473ec7a744f2b39425392bad6de64d725f8bbbe6671f7c5ed2d1eb6817` (downloaded and hashed in the toolchain
  container on 2026-12-20). Licence: GPL-2.0 (`LICENSE`), vendored mbedtls, bundled
  `LICENSES/hactool.LICENSE` (ISC, SciresM) and `LICENSES/switch-tools.LICENSE` (ISC, libnx authors).
- **Image layer.** `Containerfile.toolchain` verifies the tarball, builds with `make` (gcc 12.2 in the base image),
  installs `/opt/devkitpro/tools/bin/hacbrewpack`, copies the licence/readme files to `/usr/share/doc/hacbrewpack`
  and removes the build tree. **The 4.8 GB image was not rebuilt here**; the same commands were verified through
  `build_hacbrewpack.sh` inside the existing `stardewmapi-nx-toolchain:20260219-rel3` image.
- **`scripts/build_hacbrewpack.sh`** builds the same source into `<workdir>/toolchain/hacbrewpack` (already-present
  binary kept unless `--force`; `--source-dir PATH` uses an existing checkout/tree and checks `version.h` is
  `v3.05`; default downloads + verifies the pinned tarball; `--dry-run`; on a host without devkitPro it re-executes
  itself in the toolchain image with repo `:ro` and workdir rw — `--no-docker` forces a local build).
  Verified in the container:
  - `--source-dir /src/hbp-src` (the research checkout at the same commit): built 392,120 B, SHA-256
    `c1845e2d3161c16e5781363004ad32154c6478d5ae3ff18fd7d0c55933aaafea` — identical to the researcher's prototype
    binary.
  - Default download path (container-local workdir): tarball SHA-256 verified, same 392,120 B binary and hash;
    second run `hacbrewpack already present`; `--dry-run --force` prints the plan.
- `hacbrewpack` detection in `stage_nsp.sh`: `--hacbrewpack` → `$STARDEWMAPI_NX_HACBREWPACK` → PATH →
  `<workdir>/toolchain/hacbrewpack` → `/opt/devkitpro/tools/bin/hacbrewpack`; missing → exit 3 with both build
  hints. `hactool` is already in the base devkitPro image at `/opt/devkitpro/tools/bin/hactool` (1.4.0, built
  08:21:46 Feb 24 2022, SHA-256 `85f35fbf…4103`).

---

## 4. Launcher (`src/native/main.c`)

Added, before `main()`:

- `launcher_files_equal(a, b)` — `stat` size equality then chunked (`16 KiB`) byte compare.
- `launcher_copy_file(src, dst)` — `fopen`/`fread`/`fwrite` copy, 16 KiB buffer, checks write/close errors.
- `launcher_mirror_romfs_content_manifest()`:
  1. `access("romfs:/Content/ContentHashes.json", R_OK) != 0` → return (NRO/SD layout: no env var, no log, no
     filesystem change);
  2. `setenv("STARDEWMAPI_NX_CONTENT_ROOT", "romfs:/Content", 1)` (read by `SwitchHostPaths.ResolveContentPath`);
  3. `mkdir("sdmc:/stardew/Content", 0777)` (EEXIST ignored);
  4. existing SD file equal → log `stardewmapi-nx: NSP romfs Content detected, ContentHashes.json already up to date on SD`;
     otherwise copy → log `stardewmapi-nx: NSP romfs Content detected, ContentHashes.json mirrored to SD` (failure
     logs `failed to mirror ContentHashes.json to SD`).

Called right after `application_initialize("romfs:/aot_config.ini")` (so stdio `file_io_redirect =
sdmc:/stardew/logs/launcher.log` is active and the line lands in `launcher.log`) and before
`mono_set_assemblies_path("romfs:/")`. `chdir("sdmc:/stardew")` and all other launcher behaviour are unchanged;
`aot_config.ini` is untouched.

**Verification.** Compiled in the toolchain image with the project's compiler flags
(`aarch64-none-elf-gcc -std=gnu17 -Wall -Wextra -Wpedantic -Werror -march=armv8-a+crc+crypto -mtune=cortex-a57
-mtp=soft -fPIE -D__SWITCH__ -DU_DISABLE_RENAMING=1 -DDLSHIM_DISABLE=1` + the Makefile's `-I`/`-isystem` paths,
empty `mono_aot_modules.h`): syntax check and `-c` compile both **0 warnings / 0 errors**, `main.o` 10,944 B with
`launcher_files_equal`, `launcher_copy_file`, `launcher_mirror_romfs_content_manifest` present. Not linked into a
new NRO/NSP here (no full AOT/link run in this task).

---

## 5. SMAPI host path fixes (`src/StardewMAPI.Nx.Host`)

| `SwitchHostPaths` member | Before | After |
|---|---|---|
| `GamePath` | `sdmc:/stardew` | `/stardew` |
| `ContentPath` | `const "sdmc:/stardew/Content"` | static property → `ResolveContentPath()`: `$STARDEWMAPI_NX_CONTENT_ROOT` (trimmed, non-blank) → else `File.Exists("romfs:/Content/ContentHashes.json")` probe → else `/stardew/Content` |
| `SdContentPath` (new) | — | `/stardew/Content` |
| `RomfsContentPath` (new) | — | `romfs:/Content` |
| `ContentRootEnvVar` (new) | — | `STARDEWMAPI_NX_CONTENT_ROOT` |
| `ContentHashesFile` (new) | — | `ContentHashes.json` |
| `InternalFilesPath` | `sdmc:/stardew/smapi-internal` | `/stardew/smapi-internal` |
| `DataPath` | `sdmc:/stardew/home/.local/share/StardewValley` | `/stardew/home/.local/share/StardewValley` |
| `LogDir` | `sdmc:/stardew/logs` | `/stardew/logs` |
| `ModsPath` | `sdmc:/stardew/Mods` | `/stardew/Mods` |
| `SavesPath` | `sdmc:/stardew/home/.local/share/StardewValley/Saves` | `/stardew/home/.local/share/StardewValley/Saves` |
| `ModDirectory(folder)` | `sdmc:/stardew/Mods/<folder>` | `/stardew/Mods/<folder>` |

Rationale: the launcher moves the cwd to `sdmc:/stardew` before `mono_jit_exec`, newlib resolves device-less rooted
paths on the cwd device (`sdmc:`), and .NET's Unix `Path.GetFullPath` treats `sdmc:/…` as relative and mangles it
(`vanilla-nro-bringup-v2.md` §2.4, `smapi-bootstrap.md` §7.3). `ContentPath` follows the same split as the launcher:
NSP builds read Content through MonoGame's native `fopen("romfs:/Content/…")` and advertise
`STARDEWMAPI_NX_CONTENT_ROOT=romfs:/Content` so SMAPI's `IPlatformHost.ContentPath` reports the RomFS root (its
`Directory.GetFiles` integrity check remains `System.IO` and warn-only); NRO/SD builds resolve `/stardew/Content`.
`SwitchPlatformHost`'s defaults already delegate to `SwitchHostPaths` (`ContentPath { get; init; } =
SwitchHostPaths.ContentPath`), so instances pick up the resolution at construction; `SwitchPlatformHost` and
`SwitchHostBootstrap` docs were updated. The Host sources are embedded into `StardewMAPI.Nx.Baking` through the
existing `<EmbeddedResource>` items, so no Baking csproj change was required.

**Verification.**
- `dotnet build src\StardewMAPI.Nx.Host\StardewMAPI.Nx.Host.csproj -c Release` against the real no-JIT
  `StardewModdingAPI.dll` (1,036,288 B): **0 warnings / 0 errors**.
- `dotnet test tests\StardewMAPI.Nx.Baking.Tests\StardewMAPI.Nx.Baking.Tests.csproj -c Release`: **77 passed /
  0 failed** (76 existing + new `Host_ContentPath_UsesLauncherRomfsEnvironment`; the generated host sources are
  compiled by the test fixture and exercised via reflection: SD fallback `/stardew/Content`, env override
  `romfs:/Content`, blank env fallback, `ModsPath` unchanged `/stardew/Mods`).

**Known mismatch to follow up:** `StardewMAPI.Nx.Baking` still defaults `BakingOptions.HostModsPath` /
`stardewmapi-nx-baking --host-mods-path` to `sdmc:/stardew/Mods`, so generated `BakedModEntry.DirectoryPath` values
remain `sdmc:/stardew/Mods/<folder>` (Baking tests assert that). Those should move to `/stardew/Mods` in a Baking
change (out of scope here; `GeneratorTests`/`CompileAndRunTests`/`ApiProxyTests` unchanged and still pass).

---

## 6. End-to-end validation (2026-12-20)

Environment: Docker Desktop on Windows, image `stardewmapi-nx-toolchain:20260219-rel3`, repo mounted `:ro`, inputs
mounted `:ro` (`bringup-v5/work/build/link`, `bringup-v5/nexium-data/sdmc/stardew/Content`, `switch-keys/prod.keys`,
`nsp/hbp-src`), script workdir container-local (`/tmp/nsp-work`, fast), out dir on the Windows temp bind mount
`C:\Users\DreadLord\AppData\Local\Temp\opencode\nsp-e2e\out`. No SD/MTP writes.

Inputs: link version `0.1.0-bringup-v5-hw2` (newer than the 2026-12-20 research prototype's ELF — ELF 371,694,488 B
vs 366,015,904 B, hence a +834 KB Program NCA), link RomFS 75 files / 47,548,795 B (warned: leftover
`aot_config.ini.svc-bak`), Content 3,561 files / 561,627,419 B, `ContentHashes.json` SHA-256
`b9d48050ff646aa3d3db1ab58e520b89f50004469a34db438df325c34892d856`, keys mounted read-only (254 entries, names
only), hacbrewpack built into the workdir by `build_hacbrewpack.sh --source-dir` (392,120 B, SHA-256
`c1845e2d…aafea`), default icon `scripts/nsp/icon-256.jpg`.

**Full NSP result.** `nsp-e2e/out/StardewMAPI-nx-0.1.0-bringup-v5-hw2.nsp` — **678,531,800 B**, SHA-256
`3d966dd34aed94d4803f3f78200291afa38b269f3b4075fedb6212cdbe9e077b`; `nsp-manifest.json` 5,228 B.

- RomFS: 3,636 files / 609,176,214 B (link romfs + `Content/` 3,561 files + 75 link files, incl. the leftover
  `aot_config.ini.svc-bak`). Content embedded at `romfs:/Content`.
- PFS0 (3 entries, no ticket/cert): `<meta>.cnmt.nca` 4,096 B, Program NCA 678,409,728 B, Control NCA 117,760 B
  (e.g. this run: `471f57fa…cnmt.nca`, `77a7aff0…nca`, `c609cdee…nca`). **NCA ids/names and the NSP SHA-256 vary per
  run** because hacbrewpack signs the NPDM/ACID and NCA header with a fresh RSA keypair each build; the Control NCA
  id (`c609cdee…`) stayed constant because control.nacp + icon are deterministic.
- `hactool --disablekeywarns -k /keys/prod.keys` (in-image 1.4.0): PFS0 lists 3 entries; each NCA `-t nca -i`:
  `Magic: NCA3`, `Title ID: 0100535444570000`, `SDK Version: 0.12.17.0`, `Master Key Revision: 0x0`, `Key
  generation 1`, Program `Content Type: Program`; `-t nca -y`: `NPDM Signature (GOOD)`,
  `IVFC Level 0`–`Level 5 (GOOD)`, `Hash Table (GOOD)`, `Superblock Hash (GOOD)`; `Fixed-Key Signature (FAIL)` and
  ACID `Signature (FAIL)` are the expected all-zero unsigned signature. Manifest `validation.status: "passed"`,
  `ncas` roles `meta`/`program`/`control`.
- Timings: build inside the container **118 s** (`elf2nso` + `npdmtool` + `nacptool` + RomFS staging + hacbrewpack
  **37 s** + publish move to the bind mount + SHA-256 + hactool extract/verify); hacbrewpack source build 14 s;
  outer wall 180 s. (The 2026-12-20 prototype took 354 s with the workdir also on the Windows bind mount; container-
  local staging + fast hacbrewpack IVFC/AES is the difference.)

**`--no-content` smoke** (same link dir, workdir container-local, explicit `--hacbrewpack` from the workdir binary):
`StardewMAPI-nx-0.1.0-bringup-v5-hw2.nsp` 115,577,560 B SHA-256 `b3734d208da7ad6ce764f1969daf2f5d73306efad45b272811535030372c80e2`,
19 s (hacbrewpack 2 s); Program 115,455,488 B / Control 117,760 B / Meta 4,096 B; hactool validation passed (roles
program/meta/control).

**Other checks.** `bash -n` clean for `stage_nsp.sh` and `build_hacbrewpack.sh`; `--help` exit 0 for both; `--dry-run`
prints the plan and writes nothing (exit 0); missing `--keys` path and unset env both exit **1** with the hint;
missing Content dir exits **1**; `--keys` defaults (`STARDEWMAPI_NX_PROD_KEYS`) and workdir hacbrewpack discovery
exercised by the dry-run. The prototype NSP already placed on the SD card by the coordinator was not touched.

---

## 7. What remains

1. **GamePatcher `nsp-content-root` pass + `stage_patch.sh --content-root romfs:/Content`** (other agent): replace
   `GameRunner..ctor`'s `ldstr "Content"` with `ldstr "romfs:/Content"` and
   `LocalizedContentManager.GetContentRoot()` with `"/stardew/Content"`, recorded in `patch.json`
   (`contentRoot.mode = "romfs"`). After `stage_patch → stage_aot → stage_link`, `stage_nsp.sh` builds the
   self-contained NSP unchanged (no interface change needed). The NSP validated here uses the pre-change v5 ELF, so
   it still reads Content from SD unless rebuilt after the pass.
2. **Launcher/host changes not yet in a linked ELF/NSP.** `main.c` was compiled with `-Werror` and the host sources
   build/test, but no `stage_link.sh`/`stage_nsp.sh` run with them was made in this task (the full AOT object set
   for the `bringup-v5` link is a retained scratch artifact); the next real `stage_link` picks them up automatically.
3. **Hardware test** with the follow-up build: install the NSP (DBI MTP or SD copy), move `/stardew/Content` away,
   expect the title screen, the `launcher.log` line `NSP romfs Content detected, ContentHashes.json mirrored to SD`,
   SD containing only `/stardew/Content/ContentHashes.json` (243,130 B), saves under `/stardew/home/...` (see
   `nsp-packaging.md` §10.B). Not performed here; no SD/MTP writes.
4. **CLI wiring** (not in this task's scope): add `nsp` to `src/StardewMAPI.Nx.Cli/StageScripts.cs`, `doctor` checks
   (`hacbrewpack`, keys path), `build --nsp` flag/help, root READMEs.
5. **SMAPI/mod data on NSP:** `smapi-internal/` and non-DLL `Mods/` data are embedded in the RomFS when present, but
   the launcher does not mirror them to SD yet and SMAPI still reads `/stardew/smapi-internal` and `/stardew/Mods`
   on SD; align `BakingOptions.HostModsPath`/`BakedModEntry.DirectoryPath` (still `sdmc:/stardew/Mods/...`) to
   `/stardew/Mods`, then add the launcher mirror.
6. **Toolchain image rebuild** has not been executed (`Containerfile.toolchain` layer is the same verified commands
   as `build_hacbrewpack.sh`); until then use `scripts/build_hacbrewpack.sh` or rebuild
   `stardewmapi-nx-toolchain:20260219-rel3`.
7. **Optional features not implemented:** `.nsz` output, `--sdk-version`/`--logo-dir` overrides (hacbrewpack defaults:
   SDK `000C1100`, `--nologo`), deterministic NSP output (would need a fixed RSA keypair, not provided by
   hacbrewpack), and `stage_nsp.sh` verification that the link ELF carries the content-root patch.
