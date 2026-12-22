# Toolchain and build-script layout

**Date:** 2026-12-19
**Status:** Research + proposed layout; `scripts/` and `tools/` scaffolding is implemented. `prepare`, `patch` and `package` are smoke-tested on host; the derived toolchain image builds and `aot` has been smoke-tested inside it with a framework assembly root. Stardew-specific AOT hardening and the real native launcher (`link`) remain placeholders/TODO; missing prerequisites fail with exit code 3.
**Scope:** pinned container images, the five build stages (`prepare`, `patch`, `aot`, `link`, `package`), cache/work-directory layout, how the .NET CLI should call the scripts, Windows/WSL/Docker handling, environment variables, and expected inputs/outputs.

> **No game files, NROs or user mods belong in this repository.** Every script copies user-supplied inputs into an external work directory and refuses repository-local output by default. The SD payload is generated locally only; it is not a release artifact to upload.

Related documents: [mono-nx and terrabuilder-nx research](mono-nx.md), [Switch assets research](switch-assets-input.md), [architecture](../ARCHITECTURE.md), [system design](../superpowers/specs/2026-12-19-stardewmapi-nx-design.md).

---

## 1. Summary

- The pipeline is `prepare → patch → aot → link → package`, with per-stage directories under `<workdir>/build/<stage>/`.
- `prepare`, `patch` and `package` are ordinary host/WSL scripts. `aot` and `link` need Linux x86-64 devkitA64 tooling and are intended to run inside a pinned `devkitpro/devkita64` container; a derived toolchain image also carries the pinned .NET SDKs and mono-nx SDK.
- Pinned base image: `docker.io/devkitpro/devkita64:20260219@sha256:1fc388c3a0d34bd2045a6dadcb1020e069d5f876a187fd705de14b4440c00282`.
- Pinned mono-nx SDK: `mono-nx-sdk-linux-x64.zip` from `rel-3`, SHA-256 `3248d136503e50af337b0ba373771d471fb48a85bf777b5010e570f47de2c098` (71,924,144 bytes; hash re-verified on 2026-12-19).
- Two .NET SDKs are involved: the repository CLI/Patcher target **.NET 11** (`global.json` pins `11.0.101`), while mono-nx's `illink.dll` targets **net10.0** in the default `.NET 10 LTS` Release SDK (`sdk-release-net10`, image `stardewmapi-nx-toolchain:20260219-rel3-sdk-net10`; legacy v9.0.23/rel-3 SDKs target **net9.0**, pinned `9.0.102`). `scripts/docker/Containerfile.toolchain` installs both (.NET 11.0.101 + 9.0.102; the net10 ILLink 10.0.0.0 runs on the .NET 11 runtime inside the image).
- Current automation status:

| Stage | Script | Status | Runs in |
| --- | --- | --- | --- |
| prepare | `scripts/stage_prepare.sh` | Implemented and smoke-tested | Host/Linux/WSL or container |
| patch | `scripts/stage_patch.sh` | Invokes the real `StardewMAPI.Nx.Patcher.Cli` when built; exit 3 otherwise | Host/Linux/WSL (or toolchain container with .NET 11) |
| aot | `scripts/stage_aot.sh` | Working baseline mono-nx flow (ILLink → `mono-aot-cross`); smoke-tested in the toolchain image with a framework assembly root; Stardew descriptors/MVID checks/LLVM TODO; exit 3 when toolchain missing | Toolchain container |
| link | `scripts/stage_link.sh` | Placeholder; expects a future `src/native/Makefile`, exit 3 if absent; checks devkitPro/AOT inputs/RomFS/NRO magic; exercised with a synthetic Makefile/NRO | Toolchain or devkitPro container |
| package | `scripts/stage_package.sh` | Implemented and smoke-tested | Host/Linux/WSL or container |

---

## 2. Verified pins and upstream findings

### 2.1 Proposed image and artifact pins

All image digests below were verified against the registries on 2026-12-19. Always use `tag@sha256:...`; `:latest` must not appear in CI or scripts.

| Role | Reference | Pin | Notes |
| --- | --- | --- | --- |
| Base devkitA64 image (AOT/build/link) | `docker.io/devkitpro/devkita64:20260219` | index digest `sha256:1fc388c3a0d34bd2045a6dadcb1020e069d5f876a187fd705de14b4440c00282` (amd64 manifest `sha256:82575ea7…`, arm64 `sha256:645416b7…`) | Used unchanged by terrabuilder-nx; contains devkitA64 (GCC 15.2), libnx, switch-tools (`elf2nro`), portlibs (SDL2, SDL2_image, mesa 20.1.0-5, OpenAL, freetype, …), CMake/make. The local `:latest` tag inspected on 2026-12-19 resolved to the same image ID prefix `1fc388c3a0d3`. No `ENTRYPOINT`; `CMD ["bash"]`. |
| Derived toolchain image (recommended for `aot`/`link`/`patch`) | local tag `stardewmapi-nx-toolchain:20260219-rel3` built from `scripts/docker/Containerfile.toolchain` | `FROM` the base pin above; `.NET SDK 11.0.101` + `.NET SDK 9.0.102`; mono-nx SDK SHA-256 below | Adds `unzip`, `zip`, `python3`, `libicu-dev`, `libssl-dev`, `make`, both .NET SDKs, and extracts the verified mono-nx SDK to `/opt/mono-nx-sdk`. Forces `linux/amd64` because the SDK host compiler is x86-64. |
| Optional .NET 9 SDK image | `mcr.microsoft.com/dotnet/sdk:9.0.102-noble` | `sha256:5011988a910aaddede98b82692e67fcbf0c2ce0c38450faf4d916f2a9ed6fa60` | Only if ILLink is split into a separate image or the legacy `.NET 9` v9.0.23 SDK is used; the derived toolchain image already includes 9.0.102 (the default `.NET 10` SDK's ILLink runs on the image's .NET 11 runtime). .NET 11 tags use Ubuntu `resolute`, not `noble`; do not guess an MCR digest for 11.0.101. |
| Older devkitA64 image (optional Mesa 20.1.0-5 rebuild) | `docker.io/devkitpro/devkita64:20250728` | index digest `sha256:28cce88c59218bd0044f27625d2e4fc2c0a299ed719901cbb6d9ed45d5a437a3` | terrabuilder-nx uses this r28 toolchain to rebuild devkitPro's OpenGL Mesa because newer devkitA64 builds ran ~2× slower on GPU. Not part of the default pipeline; only relevant if the OpenGL fallback is rebuilt. |
| mono-nx prebuilt SDK | `https://github.com/exelix11/mono-nx/releases/download/rel-3/mono-nx-sdk-linux-x64.zip` | SHA-256 `3248d136503e50af337b0ba373771d471fb48a85bf777b5010e570f47de2c098`; 71,924,144 bytes | Produced by `mono-nx:gather_sdk.sh`. Debug baseline: ICU 77.1, Debug libnx Mono/BCL DLLs, Debug non-LLVM Linux x64 `mono-aot-cross`, `illink`, native `.a` libraries, ILLink XML configs. mono-nx warns it is tied to the devkitPro base (`20260219`). |
| terrabuilder prebuilt toolchain (future upgrade candidate) | `https://github.com/JohnUzoka/terrabuilder-nx/releases/download/toolchain-2026-11-01/terrabuilder-toolchain-2026-11-01.tar.xz` | SHA-256 `952ef74b0e346e635c10bf58dde64ab66235eeb78ce1dc670d06dfc749802a87`; 287,313,340 bytes | Has Release runtime/CoreLib, LLVM `mono-aot-cross`, framework AOT and toolchain manifest. Not consumed by the current scaffold; see [mono-nx.md](mono-nx.md) §2.5 for its component layout. terrabuilder-nx has **no license file**, so only its architecture/ideas are reused. |

Optional renderer stacks (open decisions, not baked into the default toolchain image):

- `danfromtico/mesa-switch` (`main` inspected at `4a04094393d9e0521cf30c377086e339767c3a0f`, Mesa 26.3.1): static NVK `libvulkan.a`, NVC0 GL/GLES/EGL and Zink; its `build-switch.sh` uses a `Docker.rust` based on unpinned `devkitpro/devkita64:latest`, so it would need pinning/forking before reproducible use.
- `jhuz0/nvk-switch`: prebuilt drop-in Mesa 25.0.7 NVK `libvulkan.a` release for `switch-mesa-25.0.7`; experimental on Tegra X1.
- The design target is **MonoGame DesktopVK + NVK + SDL2 + FFAudio** with Mesa OpenGL as bring-up fallback. Upstream MonoGame has no open Switch backend (console platforms are listed under registered developers), so the Switch overlay/native port is a project deliverable, not an upstream download.

### 2.2 mono-nx AOT flow (what `stage_aot.sh` mirrors)

Sources: `exelix11/mono-nx` (`native/aot/build_aot.sh`, `native/aot/Makefile`, `gather_sdk.sh`, `notes/aot.md`), `JohnUzoka/terrabuilder-nx` (`docs/BUILDING.md`, `scripts/compile_terraria_aot.py`).

1. Build the managed root assembly set (already staged by `stage_patch.sh`).
2. **Trim** with ILLink using the SDK's `ILLink.Descriptors.xml` and `ILLink.LinkAttributes.xml`:
   `dotnet illink.dll -x ILLink.Descriptors.xml -x ILLink.LinkAttributes.xml --feature System.Resources.UseSystemResourceKeys true -d <game> -d <mono-libnx> -d <runtime-libnx> --trim-mode link -out trimmed -a <root.dll> ...`
3. **AOT compile** each trimmed DLL to an ARM64 object:
   `mono-aot-cross --path=<trimmed> --path=<mono-libnx> --path=<runtime-libnx> --aot=full,static,direct-icalls,direct-pinvoke,outfile=<obj>.pending,tool-prefix=aarch64-none-elf- <dll>`
   - `--path` may be repeated; never pass a colon-joined path.
   - `tool-prefix` requires devkitA64's `aarch64-none-elf-gcc`/`as` on `PATH`.
   - Objects are written to `.pending` then renamed, and a compile requires the exact MVID-matched original DLL to stay in RomFS (AOT code contains only native code; Mono loads metadata from the DLL).
   - `direct-icalls,direct-pinvoke` (mono-nx sample) avoids the dynamic dl-shim but requires every referenced P/Invoke symbol to exist at link time. terrabuilder-nx instead uses `full,interp,static` with `MONO_AOT_MODE_INTERP` and a dl-shim. Override flags with `AOT_FLAGS`.
   - LLVM mode (`--llvm` plus `llvm-path`, `llvm-outfile`, separate `temp-path`, `opt`/`llc`) produces a main object and `-llvm.o` sidecar; the prebuilt rel-3 SDK does **not** include the LLVM compiler, so LLVM is a next-step upgrade (terrabuilder toolchain bundle/from-source build).
4. **Registration**: collect exported `mono_aot_module_*_info` symbols (mono-nx greps `Linking symbol: '…'` in the log; terrabuilder uses `nm` on objects/sidecars), emit a header, and register each with `mono_aot_register_module()` in the launcher before `mono_jit_init`. CoreLib must be registered first. Our scaffold emits `STATIC_MONO_SYM(...)` lines like mono-nx's sample and marks the launcher macro as TODO.
5. **Link + package**: link launcher objects, AOT objects, Mono/ICU/native libraries and libnx, then `elf2nro <elf> <nro> --nacp=… --romfsdir=<dir>`.
6. Stardew-specific gaps: trimming descriptors/rooting policy, MVID binding checks, LLVM optimization policy and game-specific patches are not yet implemented. The full implementation should follow terrabuilder-nx's checks (single exported module symbol per object, method-table `CALL26` validation, image_table MVID validation, header exactness, no RWX segments).

### 2.3 terrabuilder-nx patterns worth keeping

- Pin every image/artifact; mount repo read-only (`/work` there, `/repo` here), workdir read-write; fixed container workdir keeps GCC debug paths stable.
- Stage outputs include manifests with SHA-256 hashes; downstream stages validate inputs rather than trusting filenames. AOT objects are not byte-reproducible (random AOT ID/padding), so hashes are provenance, not cache keys.
- `.pending`/atomic renames for outputs; always-rebuilt or content-addressed stages; `.heavy.lock` for RAM-heavy LLVM AOT (not needed for the placeholder).
- Container engine quirks: snap Docker cannot read some hidden cache folders; rootful Docker bind mounts need `--user "$(id -u):$(id -g)"`; Docker Desktop WSL integration must be on; check `docker info`, not just `docker --version`.

### 2.4 NRO format note

`switch-tools` `elf2nro.c` writes a 16-byte `NroStart` (HOMEBREW header) followed by `NroHeader.Magic = "NRO0"`. Therefore `NRO0` is at **offset 0x10**, not offset 0; the built `native/smoke/out/stardewmapi-smoke.nro` confirms bytes `HOMEBREW` at 0 and `NRO0` at 0x10. `stage_link.sh` and `stage_package.sh` require `NRO0` at offset 0x10, and tolerate a nonstandard `NRO0` at offset 0 with a warning so fixtures/payloads produced by the early in-repo packaging prototype still interoperate during bring-up.

> Integration note (resolved): `src/StardewMAPI.Nx.Packaging/SdPayloadBuilder.cs` `ValidateNroMagicAsync` now checks for `NRO0` at offset `0x10` and rejects the legacy offset-0 form; the packaging tests use a 16-byte `NRO0`-at-`0x10` fixture.

---

## 3. Stage contract

### 3.1 Calling model

```
prepare ──► patch ──► aot ──► link ──► package
 (host/WSL)  (host/WSL)  (container)  (container)  (host/WSL)
```

- Stages communicate only through files under `<workdir>/build/` and explicit CLI arguments; each stage re-reads the prior manifest.
- `prepare` and `package` never need a container. `patch` needs .NET 11 and the built Patcher CLI. `aot` and `link` run in the toolchain image with stable paths (`/repo` read-only, `/workdir` read-write), so host path translation is only needed for user inputs passed to `prepare` or `package`.
- Every stage is idempotent for fixed inputs and rebuilds its own output directory from scratch (no stale patched DLLs/objects).

### 3.2 `prepare` (`scripts/stage_prepare.sh`)

Runs on host/WSL (or a container with input mounts). Validates inputs and copies them into an isolated workspace; source game/mods are read-only.

- **Inputs:** `--game-dir` (required; `Stardew Valley.dll` + `Content/` + `MonoGame.Framework.dll` required by default), optional `--content-dir`, `--assemblies-dir`, `--mods-dir` (or auto `<game>/Mods`), `--overlay` (default `<repo>/assets/switch` or `$STARDEWMAPI_NX_OVERLAY_DIR`; required unless `--allow-missing-overlay`), `--workdir`, `--version`.
- **Transform:** validate `Content/` non-empty; copy `Content/`; copy top-level `*.dll`, `*.json`, `*.exe`, `*.config` from the assemblies directory; copy mods; copy overlay.
- **Outputs under `<workdir>/build/prepare/`:**
  - `game/Content/` — complete desktop Content copy;
  - `game/managed/` — top-level game assemblies and runtime/config files;
  - `mods/` — staged mod folders (may be empty);
  - `overlay/` — Switch assets overlay (may be empty);
  - `prepare.json` — schema `stardewmapi-nx.prepare/1`: version, source paths, counts/bytes, SHA-256/size of required game assemblies, mod manifest count, overlay file count.
- **Overlay conventions (optional subdirectories):** `overlay/sdcard/` files merged into the final SD root; `overlay/romfs/` added to NRO RomFS; `overlay/content/` Content overrides; `overlay/managed/` Switch-specific managed assemblies; `overlay/native/` native launcher inputs. The overlay is supplied locally (e.g. CLI plugin output, user asset overlay) and is never game files checked into git.
- **Guards:** workdir and stage dir must be outside the repo unless `STARDEWMAPI_NX_ALLOW_WORKDIR_IN_REPO=1`.

### 3.3 `patch` (`scripts/stage_patch.sh`)

Runs on host/WSL with .NET 11, or in the toolchain container.

- **Inputs:** prepare stage; built `StardewMAPI.Nx.Patcher.Cli.dll` (searched at `src/StardewMAPI.Nx.Patcher/Cli/bin/{Release,Debug}/<tfm>/StardewMAPI.Nx.Patcher.Cli.dll`, `$STARDEWMAPI_NX_PATCHER_DLL`, `--patcher-dll`, or `<workdir>/toolchain/patcher/`). Build once with:
  `dotnet build src/StardewMAPI.Nx.Patcher/Cli/StardewMAPI.Nx.Patcher.Cli.csproj -c Release`
- **Invocation (real Patcher CLI contract):**
  `dotnet StardewMAPI.Nx.Patcher.Cli.dll apply --target-dir <prepare>/game/managed --output-dir <patch>/patcher-output --report <patch>/patch-application-report.json --mod <mod.dll...>`
- **Transform:** seed `game/managed/` from the prepared assemblies; overlay raw patched target DLLs; merge `overlay/managed/`; write `patch.json`.
- **Outputs under `<workdir>/build/patch/`:**
  - `game/managed/*.dll` — complete managed set for AOT (modified targets overwritten, untouched ones copied through);
  - `patcher-output/` — raw patcher outputs (only modified target assemblies);
  - `patch-application-report.json` / `patcher.log` — when the patcher ran;
  - `patch.json` — schema `stardewmapi-nx.patch/1` summary (mode `patcher-cli` or `passthrough-no-mods`, counts, paths).
- **No mods:** copies assemblies unchanged, mode `passthrough-no-mods`.
- **Missing Patcher CLI DLL:** clear TODO log + **exit 3**.
- **TODO:** the Patcher is an early prototype; desktop-API stubs, full Harmony forms and game coverage remain open. Unsupported patches are reported by the patcher, not silently invented here.

### 3.4 `aot` (`scripts/stage_aot.sh`)

Working baseline flow with Stardew-specific hardening TODO; must run inside the toolchain image (Linux x86-64).

- **Smoke test performed 2026-12-19:** built `stardewmapi-nx-toolchain:20260219-rel3`; ran `stage_aot.sh --assemblies System.Collections.dll` inside it against a copy of the SDK's `System.Collections.dll`. ILLink produced 5 DLLs, `mono-aot-cross` produced 5 ARM64 objects (including `System.Private.CoreLib.o`), `mono_aot_modules.h`/`aot-manifest.json` were written and ICU data (31,895,376 bytes) was staged. A specific mod fixture referencing an absent `StardewModdingAPI.dll` failed with the compiler log as expected. Real Stardew/MonoGame/mod sets are not yet tested.

- **Inputs:** `--workdir`; `GAME_ASSEMBLIES` / `--assemblies-dir` (default `<patch>/game/managed`); `MONO_NX_SDK` / `--sdk` (default `<workdir>/toolchain/mono-nx-sdk`, then `/opt/mono-nx-sdk` baked into the image); optional `AOT_ASSEMBLIES`, `AOT_EXCLUDE`, `AOT_FLAGS`, `AOT_TOOL_PREFIX` (`aarch64-none-elf-`), `--dry-run`.
- **Preflight (fails with exit 3 and instructions):** SDK directory and required files (`illink.dll`, both ILLink XML files, `mono-aot-cross`, libnx/runtime DLL directories); executable bit on `mono-aot-cross`; `dotnet`; `GAME_ASSEMBLIES` with DLLs; devkitA64 `aarch64-none-elf-gcc`/`as` on `PATH` (sources `/etc/profile.d/devkit-env.sh`).
- **Transform:** ILLink trim roots with `--trim-mode link` and `System.Resources.UseSystemResourceKeys=true`; then `mono-aot-cross` for every trimmed DLL with `--aot=$AOT_FLAGS,outfile=<pending>,tool-prefix=aarch64-none-elf-`; rename `.pending` → `.o`; collect `Linking symbol:` entries; stage RomFS; write manifest.
- **Outputs under `<workdir>/build/aot/`:**
  - `trimmed/*.dll` — ILLink output;
  - `obj/*.o` — ARM64 AOT objects (sanitized filenames, e.g. `Stardew_Valley.dll.o`);
  - `romfs/` — trimmed DLLs (Mono metadata) + `icudt77l.dat` when present in SDK;
  - `mono_aot_modules.h` — `STATIC_MONO_SYM(mono_aot_module_*_info);` lines (TODO: confirm launcher macro);
  - `aot-modules.txt`, `aot-modules.tsv`, `logs/*.log`, `logs/*.symbols`;
  - `aot-manifest.json` — schema `stardewmapi-nx.aot/1`: roots with SHA-256, per-module trimmed path/SHA-256, object path/SHA-256/size, primary symbol, log paths, symbol list, ICU flag, TODO notes.
- **Not yet done:** Stardew-specific ILLink descriptors/rooting, MVID/image_table verification, LLVM objects/sidecars + custom linker script sections, CoreLib trampoline pool sizing, prebuilt framework AOT, game-specific module policy. Exit 3 when prerequisites are missing; compile errors exit with the compiler status.

### 3.5 `link` (`scripts/stage_link.sh`)

Placeholder until the native launcher exists; runs inside the toolchain (or base devkitPro) image.

- **Inputs:** `--workdir`; AOT stage (`aot-manifest.json` status `complete`, `obj/*.o`, `mono_aot_modules.h`); prepare stage overlay (`overlay/romfs`, `overlay/native`); optional patch-stage RomFS; `MONO_NX_SDK`; native launcher directory `src/native` (or `$STARDEWMAPI_NX_NATIVE_DIR`/`--native-dir`) containing a `Makefile`; optional `--title`, `--author`, `--version`, `--icon`.
- **Preflight:** devkitPro (`/opt/devkitpro`), `aarch64-none-elf-gcc`, `elf2nro`, SDK; fails with exit 3 and a pinned Docker invocation example when missing.
- **Transform:** stage RomFS at `<link>/romfs` (AOT romfs → patch romfs → overlay romfs); invoke `make -C <native-dir>` with:
  `TARGET=StardewMAPI-nx`, `APP_TITLE`, `APP_AUTHOR`, `APP_VERSION`, `MONO_NX_SDK`, `MONO_NX_ROOT`, `AOT_DIR`, `AOT_OBJECTS`, `AOT_HEADER`, `ROMFS_DIR`/`ROMFS`, `OVERLAY_DIR`, `NATIVE_OVERLAY_DIR`, `OUT_DIR`, `BUILD_DIR`, optional `ICON`.
  Expected command shape: compile launcher `main.c` against `AOT_HEADER`, link `AOT_OBJECTS` + mono-nx runtime archives + libnx/portlibs/Vulkan or OpenGL libs with `aarch64-none-elf-gcc`, then `elf2nro StardewMAPI-nx.elf StardewMAPI-nx.nro --nacp=… --romfsdir=<romfs> [--icon=…]`.
- **Outputs under `<workdir>/build/link/`:** `StardewMAPI-nx.nro` (validated non-empty and `NRO0` at offset 0x10; offset 0 accepted with a warning for prototype compatibility), optional `StardewMAPI-nx.elf` / `StardewMAPI-nx.map`, `build.log`, `romfs/`, `link-manifest.json` (schema `stardewmapi-nx.link/1`, hashes, version, devkitPro pin).
- **Current result:** without `src/native/Makefile` it verifies prerequisites where available, reports exactly what is missing, and exits 3. `native/smoke` is a separate smoke-test NRO and is not the product launcher. The orchestration path (RomFS staging, Makefile variable passing, NRO magic check, manifest) was exercised with a synthetic Makefile that emitted a minimal `NRO0` file.

### 3.6 `package` (`scripts/stage_package.sh`)

Runs on host/WSL (file operations only). Assembles the SD-card layout; game content and mods are copied only from user-supplied inputs into the external output directory.

- **Inputs:** `--workdir`; prepare stage (`game/Content`, `overlay/sdcard`, `overlay/content`, `mods`); optional `patch/content-overlay`; `--nro` (default `<link>/StardewMAPI-nx.nro`, validated as NRO with `NRO0` at offset 0x10, offset 0 tolerated with warning); repeated `--user-content` (Content overlays) and `--user-mods` (mod root folders); `--out-dir` (default `$STARDEWMAPI_NX_OUT_DIR` or `<workdir>/dist`); `--version`; optional `--zip`.
- **Merge order:** overlay `sdcard/` → built NRO (always wins) → Content: prepared Content, `overlay/content`, `patch/content-overlay`, `--user-content` dirs → mods: prepared `mods/`, `--user-mods` dirs → `mods-builtin.json` (overlay `sdcard/stardew/mods-builtin.json` if present, otherwise generated empty placeholder with `"status": "placeholder"`) → metadata.
- **Outputs under `<out-dir>/`:**
  ```
  sdcard/
    switch/StardewMAPI-nx.nro
    stardew/Content/...
    stardew/mods-builtin.json
    stardew/Mods/...                  (only if mods were staged/supplied)
    stardew/version.json              (schema stardewmapi-nx.sd-metadata/1)
    ...                               (other overlay/sdcard files)
  package-manifest.json               (schema stardewmapi-nx.package/1)
  StardewMAPI-nx-<version>.zip        (only with --zip)
  ```
- **Metadata:** version, UTC timestamp, NRO size/SHA-256, Content file count/bytes, mods-builtin.json size/SHA-256, user-mod folder count, prepare manifest SHA-256, `gameContentIncludedInRepository: false`, notes.
- **Guards:** out-dir must be outside the repo unless `STARDEWMAPI_NX_ALLOW_OUT_IN_REPO=1`; the `sdcard/` staging directory is rebuilt each run.
- **Naming:** aligned with the sibling `StardewMAPI.Nx.Packaging` library: `stardew/mods-builtin.json` and `stardew/version.json` (the script additionally stages `stardew/Mods/` when mod folders are supplied and writes `stardew/overlay/` from the overlay).

---

## 4. Work and cache directory layout

Default workdir: `${STARDEWMAPI_NX_WORKDIR:-${XDG_CACHE_HOME:-$HOME/.cache}/stardewmapi-nx}` (Linux/WSL). The workdir may be large (game Content copy, trimmed DLLs, objects, final SD payload); it must be outside the git repo.

```text
<workdir>/
├── cache/                         # reserved: downloads/NuGet/checksums (not populated by these scripts)
├── toolchain/                     # optional local toolchain; mounted read-only when present
│   ├── mono-nx-sdk/               # extracted mono-nx-sdk-linux-x64.zip (or use image /opt/mono-nx-sdk)
│   └── patcher/                   # optional StardewMAPI.Nx.Patcher.Cli.dll + deps
├── build/                         # STARDEWMAPI_NX_BUILD_DIR overrides
│   ├── prepare/
│   │   ├── game/Content/...
│   │   ├── game/managed/...
│   │   ├── mods/...
│   │   ├── overlay/...
│   │   └── prepare.json
│   ├── patch/
│   │   ├── game/managed/...
│   │   ├── patcher-output/...
│   │   ├── patch-application-report.json
│   │   ├── patcher.log
│   │   └── patch.json
│   ├── aot/
│   │   ├── trimmed/...
│   │   ├── obj/*.o
│   │   ├── romfs/...
│   │   ├── logs/...
│   │   ├── mono_aot_modules.h
│   │   ├── aot-modules.txt / aot-modules.tsv
│   │   └── aot-manifest.json
│   └── link/
│       ├── romfs/...
│       ├── build/...
│       ├── StardewMAPI-nx.nro
│       ├── StardewMAPI-nx.elf / .map (optional)
│       ├── build.log
│       └── link-manifest.json
└── dist/                          # default package output (STARDEWMAPI_NX_OUT_DIR overrides)
    ├── sdcard/
    │   ├── switch/StardewMAPI-nx.nro
    │   ├── stardew/Content/...
    │   ├── stardew/mods-builtin.json
    │   ├── stardew/Mods/...
    │   └── stardew/version.json
    ├── package-manifest.json
    └── StardewMAPI-nx-<version>.zip (optional)
```

Container mount convention for `aot`/`link`:

```text
<repo>        -> /repo      (ro)
<workdir>     -> /workdir   (rw)
container env: STARDEWMAPI_NX_WORKDIR=/workdir, MONO_NX_SDK=/opt/mono-nx-sdk (image), DEVKITPRO=/opt/devkitpro
```

Because only `/workdir` and `/repo` are mounted, CLI passes `--workdir /workdir` inside containers and never passes host paths to `aot`/`link`.

---

## 5. CLI integration contract

### 5.1 Wrappers (`tools/stardewmapi-nx.sh`, `tools/stardewmapi-nx.ps1`)

- Both wrappers resolve the repo root from their own path without changing the caller's working directory (relative user paths keep working).
- They export `STARDEWMAPI_NX_ROOT` (read by the CLI's `RepoLocator`) and `STARDEWMAPI_NX_REPO_ROOT` (read by stage scripts), plus `STARDEWMAPI_NX_DOTNET`, `DOTNET_NOLOGO=1`, `DOTNET_CLI_TELEMETRY_OPTOUT=1`.
- CLI project: `src/StardewMAPI.Nx.Cli/StardewMAPI.Nx.Cli.csproj` (targets `net11.0`; `AssemblyName` is `stardewmapi-nx`, so its DLL is `stardewmapi-nx.dll`).
- Resolution order: explicit `STARDEWMAPI_NX_CLI_DLL` → newest glob match under `bin/Release/*/stardewmapi-nx.dll` (then `publish`, project-name fallback, Debug) → `dotnet run --project <project> --configuration Release -- <args>`. Set `STARDEWMAPI_NX_USE_DOTNET_RUN=1` to force `dotnet run` while iterating on the CLI.
- Arguments are forwarded verbatim (`"$@"` in bash, `@args` in PowerShell); exit code is preserved. Overrides: `STARDEWMAPI_NX_CLI_PROJECT`, `STARDEWMAPI_NX_CONFIGURATION`, `STARDEWMAPI_NX_DOTNET`/`DOTNET`.

### 5.2 How the CLI should call the stages

The CLI currently has a scaffold `build` command that writes read-only `build-plan.json` and generated placeholder scripts at `<output>/stages/{prepare,patch,aot,link,package}.sh`. Wiring the real pipeline should replace those placeholder invocations with calls to the canonical scripts below (or generate thin forwarding scripts that `exec` them), while still writing `build-plan.json` for auditability.

Recommended mapping from a future `stardewmapi-nx build --game <dir> --mods <dir> --output <dir> --renderer <vulkan|gl>`:

1. Resolve `WORKDIR` (`--workdir` or `STARDEWMAPI_NX_WORKDIR`); stage dirs are derived automatically. `--output` is passed to `stage_package.sh --out-dir <output>` (note the payload lands in `<output>/sdcard/`).
2. Build the Patcher CLI once if needed (`dotnet build src/StardewMAPI.Nx.Patcher/Cli/StardewMAPI.Nx.Patcher.Cli.csproj -c Release`), or pass `--patcher-dll`.
3. Host/WSL stages:
   ```sh
   scripts/stage_prepare.sh --game-dir "$GAME" --mods-dir "$MODS" --overlay "$OVERLAY" --workdir "$WORKDIR" --version "$VERSION"
   scripts/stage_patch.sh   --workdir "$WORKDIR"
   ```
4. Container stages (container engine = `docker` or `podman`; pinned image; no `sudo`):
   ```sh
   "$ENGINE" run --rm --platform linux/amd64 \
     -v "$REPO:/repo:ro" -v "$WORKDIR:/workdir" \
     -e STARDEWMAPI_NX_WORKDIR=/workdir \
     "$TOOLCHAIN_IMAGE" \
     /bin/bash /repo/scripts/stage_aot.sh --workdir /workdir

   "$ENGINE" run --rm --platform linux/amd64 \
     -v "$REPO:/repo:ro" -v "$WORKDIR:/workdir" \
     -e STARDEWMAPI_NX_WORKDIR=/workdir \
     "$TOOLCHAIN_IMAGE" \
     /bin/bash /repo/scripts/stage_link.sh --workdir /workdir --version "$VERSION" --title "StardewMAPI-nx"
   ```
   (`$TOOLCHAIN_IMAGE` = `stardewmapi-nx-toolchain:20260219-rel3` built from `scripts/docker/Containerfile.toolchain`; it contains the mono-nx SDK at `/opt/mono-nx-sdk` and devkitA64.)
5. Host/WSL final stage:
   ```sh
   scripts/stage_package.sh --workdir "$WORKDIR" --out-dir "$OUTPUT" --version "$VERSION" --zip
   ```
6. If the CLI runs natively on Windows without WSL, run `prepare`/`package` in the same Linux container with extra read-only mounts (`-v "<game>:/input/game:ro" -v "<mods>:/input/mods:ro"` and `--game-dir /input/game --mods-dir /input/mods`); the CLI must convert Windows paths or stage inputs via Docker Desktop volumes — never pass `C:\...` strings to Linux scripts.
7. Parse stage manifests (`prepare.json`, `patch.json`, `aot-manifest.json`, `link-manifest.json`, `package-manifest.json`) and preserve logs; treat exit code `3` as "stage toolchain/component unavailable", not as a generic internal error.

### 5.3 Exit codes

| Code | Meaning |
| --- | --- |
| 0 | Stage completed (or `--dry-run` succeeded) |
| 1 | Invalid input, file operation failure, ILLink/`mono-aot-cross`/patchers/make failure, invalid artifact |
| 2 | Usage error from the CLI/Patcher |
| 3 | Scaffold placeholder: required toolchain, mono-nx SDK, patcher CLI DLL, AOT stage or native launcher is not available yet |
| other | Propagated from the failing child tool (e.g. `mono-aot-cross`) |

### 5.4 Environment variables

| Variable | Consumed by | Meaning / default |
| --- | --- | --- |
| `STARDEWMAPI_NX_WORKDIR` | all stage scripts, CLI, `common.sh` | Work/cache root; default `${XDG_CACHE_HOME:-$HOME/.cache}/stardewmapi-nx` |
| `STARDEWMAPI_NX_BUILD_DIR` | stage path helpers | Override `<workdir>/build` |
| `STARDEWMAPI_NX_TOOLCHAIN_DIR` | SDK/patcher lookup | Default `<workdir>/toolchain` |
| `STARDEWMAPI_NX_OUT_DIR` | `stage_package.sh` | Default output dir `<workdir>/dist` |
| `STARDEWMAPI_NX_VERSION` | scripts | Default version fallback (`git describe`/prepare manifest/`0.0.0-dev`) |
| `STARDEWMAPI_NX_OVERLAY_DIR` | `stage_prepare.sh` | Default Switch assets overlay (`<repo>/assets/switch`) |
| `STARDEWMAPI_NX_REQUIRED_ASSEMBLIES` | `stage_prepare.sh` | Comma-separated required DLL names (default `Stardew Valley.dll,MonoGame.Framework.dll`) |
| `STARDEWMAPI_NX_PATCHER_DLL` | `stage_patch.sh` | Path to `StardewMAPI.Nx.Patcher.Cli.dll` |
| `STARDEWMAPI_NX_NATIVE_DIR` | `stage_link.sh` | Native launcher dir containing `Makefile` (default `<repo>/src/native`) |
| `STARDEWMAPI_NX_JOBS` | `stage_link.sh` | `make -j` value (default `nproc`, fallback 2) |
| `DOTNET` | `stage_patch.sh`, `stage_aot.sh`, `common.sh` | dotnet executable (default `dotnet`) |
| `MONO_NX_SDK` | `stage_aot.sh`, `stage_link.sh` | Extracted mono-nx SDK root; then `<workdir>/toolchain/mono-nx-sdk`, then `/opt/mono-nx-sdk` |
| `GAME_ASSEMBLIES` | `stage_aot.sh` | Default `<patch>/game/managed` |
| `AOT_ASSEMBLIES` | `stage_aot.sh` | Optional comma-separated root DLL file names |
| `AOT_EXCLUDE` | `stage_aot.sh` | Optional comma-separated DLL file names to skip |
| `AOT_FLAGS` | `stage_aot.sh` | `--aot=` flags without `outfile`/`tool-prefix` (default `full,static,direct-icalls,direct-pinvoke`) |
| `AOT_TOOL_PREFIX` | `stage_aot.sh` | Default `aarch64-none-elf-` |
| `MONO_AOT_CROSS` | `stage_aot.sh` | Override path to `mono-aot-cross` |
| `DEVKITPRO` | `stage_aot.sh`, `stage_link.sh` | devkitPro root; sourced from `/etc/profile.d/devkit-env.sh` when present (default `/opt/devkitpro`) |
| `STARDEWMAPI_NX_ALLOW_WORKDIR_IN_REPO=1` | prepare/patch/aot/link/package | Allow workdir inside repo (not recommended) |
| `STARDEWMAPI_NX_ALLOW_OUT_IN_REPO=1` | `stage_package.sh` | Allow SD output inside repo (not recommended) |
| `STARDEWMAPI_NX_ALLOW_REPO_OUTPUT=1` | `common.sh` default | Generic repo-output guard override |
| `STARDEWMAPI_NX_ROOT` | CLI (`RepoLocator`) | Repository root override; wrappers set it automatically |
| `STARDEWMAPI_NX_REPO_ROOT` | stage scripts/wrappers | Repository root override; derived from `scripts/common.sh` if unset |
| `STARDEWMAPI_NX_CLI_DLL`, `STARDEWMAPI_NX_CLI_PROJECT`, `STARDEWMAPI_NX_CONFIGURATION`, `STARDEWMAPI_NX_USE_DOTNET_RUN`, `STARDEWMAPI_NX_DOTNET` | wrappers | CLI launch overrides |

---

## 6. Windows / WSL / Docker handling

**Recommended setup (Windows):**

1. Install WSL2 (Ubuntu) and Docker Desktop with WSL integration enabled for that distro (or Docker Engine inside WSL).
2. Keep the repository in the Linux filesystem when working from WSL (or mount it read-only at `/repo` for container stages). Keep `<workdir>` in the Linux filesystem (`~/.cache/stardewmapi-nx`), **not** under `/mnt/c`, for speed and reliable permissions.
3. Use `tools/stardewmapi-nx.ps1` (PowerShell 5.1+) or `tools/stardewmapi-nx.sh` (WSL/bash). The wrapper runs the .NET 11 CLI; the CLI handles Docker/WSL invocation and path conversion.
4. Run `scripts/stage_*.sh` directly inside WSL for `prepare`/`patch`/`package`; run `aot`/`link` through Docker with the pinned toolchain image. Docker Desktop handles Linux ownership on Windows bind mounts.

**Native Windows without WSL:** PowerShell wrapper runs the CLI; all Linux stages run in Docker. Mount the game, mods and output directories explicitly (Docker Desktop file sharing). The CLI must turn `C:\...` paths into container mount points (or use `wslpath`/`cygpath` when running from Git Bash/WSL). Git Bash/MSYS is useful for `bash -n` and light scripts, but MSYS path conversion (`/c/...`) can surprise Docker; scripts such as `native/smoke/build.sh` use `cygpath -m` and `MSYS_NO_PATHCONV=1` for that reason. For real builds prefer WSL2.

**Docker invocation notes:**

- Build the toolchain image once:
  ```sh
  docker build --platform linux/amd64 \
    -f scripts/docker/Containerfile.toolchain \
    -t stardewmapi-nx-toolchain:20260219-rel3 scripts/docker
  ```
- Run stages with `/repo:ro` and `/workdir` mounts. The base devkitPro image has no `ENTRYPOINT`; the derived image also leaves no entrypoint, so pass `/bin/bash /repo/scripts/stage_<name>.sh --workdir /workdir`.
- Use `--platform linux/amd64` on arm64 hosts: the bundled `mono-aot-cross` is a Linux x86-64 ELF binary and the image is forced to `linux/amd64`.
- On rootful Docker (Linux), add `--user "$(id -u):$(id -g)" -e HOME=/tmp` or pre-create workdirs with matching ownership; rootless Docker/Podman and Docker Desktop map ownership. terrabuilder-nx uses `--userns=keep-id` for Podman and `--user uid:gid` for rootful Docker.
- Avoid snap-packaged Docker on Linux (it cannot read hidden cache folders such as `~/.cache`); use distro packages/Docker Desktop.
- Never mount the game directory read-write; mount inputs `:ro` and keep generated data in `/workdir`.

---

## 7. Legal / repository hygiene

- **No game files in git:** `stage_prepare.sh`/`stage_package.sh` guard against workdirs/outputs inside the repository, and the repository's `.gitignore` should continue to exclude workspaces, NROs, dumps and keys. The SD payload contains the user's Content and must stay local.
- **User-supplied inputs only:** the desktop game, mods and optional Switch presentation assets must come from the user's own legal copies. No download logic for Stardew Valley assets is included.
- **Third-party toolchains:** devkitPro, mono-nx, Mono, Mesa, SDL2, FAudio and NVK have their own licenses/notices; terrabuilder-nx publishes no license, so only its architectural patterns (not its files) are referenced. Mono-nx SDK artifacts are fetched by URL/SHA-256 into the container, not committed here.
- **Provenance:** manifests record SHA-256 hashes for inputs and outputs; AOT objects are not byte-reproducible across runs (random AOT ID/padding), so do not use their hashes as cache keys.

---

## 8. Open gaps and integration notes

1. **AOT/LLVM gap:** the rel-3 prebuilt SDK contains a Debug, non-LLVM `mono-aot-cross`; the design's default profile wants full static AOT + LLVM and no interpreter. Next step is to adopt terrabuilder-nx's prebuilt toolchain layout (Release runtime/CoreLib, LLVM cross compiler, framework AOT) or reproduce its from-source build with pinned sources, then teach `stage_aot.sh` to add `--llvm`, sidecars, linker-script sections and MVID checks.
2. **Native launcher + graphics stack missing:** `src/native` does not exist yet; `stage_link.sh` exits 3 without `src/native/Makefile`. MonoGame DesktopVK/NVK/SDL2/FFAudio static libraries and WSI glue are unresolved (`docs/research/mono-nx.md` §8; `docs/ARCHITECTURE.md` §9). `native/smoke` only proves a minimal devkitPro NRO builds.
3. **Offline Harmony/patcher coverage:** `StardewMAPI.Nx.Patcher` is a prototype (attribute prefix/postfix subset); desktop API stubs, dynamic Harmony analysis, iterator/async targets and game-specific patches remain TODO. `stage_patch.sh` passes all mod DLLs to the patcher and copies untouched assemblies through.
4. **SD naming (resolved):** `stage_package.sh` now uses the same canonical names as `StardewMAPI.Nx.Packaging`: `stardew/mods-builtin.json` + `stardew/version.json` (plus `stardew/Mods/` when mod folders are supplied).
5. **NRO magic check (resolved):** `SdPayloadBuilder.ValidateNroMagicAsync` now checks for `NRO0` at offset `0x10` (real `elf2nro` layout); the legacy offset-0 form is rejected.
6. **CLI stage wiring:** the current CLI `build` command writes placeholder `stages/*.sh`; replace with calls to `scripts/stage_*.sh` and pass `--workdir`/`--out-dir` consistently. Add a `doctor` check for the pinned toolchain image and mono-nx SDK path.
7. **Containerfile build verified locally:** the derived image built successfully with Docker Desktop on 2026-12-19 (both SDKs installed; mono-nx SDK SHA-256 verified). Docker emits a benign `FromPlatformFlagConstDisallowed` warning for the forced `linux/amd64` base. No CI job builds or runs it yet; a future job should build it and run a smoke `--dry-run`/AOT test without game files.
8. **`src/Directory.Build.props` / Patcher:** Patcher CLI targets `net11.0`; running it inside the toolchain container requires the .NET 11 SDK installed there (added to `Containerfile.toolchain`), or running `stage_patch.sh` on the host/WSL instead.
9. **No hashes on `Content` files:** `prepare.json` stores Content count/bytes, not a per-file manifest; large Content (~1 GB) hashing is deferred. If reproducibility requires it, add an optional per-file SHA-256/MD5 manifest (Stardew also uses `ContentHashes.json` MD5 for modified overlays).

---

## 9. References

- `exelix11/mono-nx` (master `285b277d`): <https://github.com/exelix11/mono-nx> — `Dockerfile`, `gather_sdk.sh`, `native/aot/build_aot.sh`, `native/aot/Makefile`, `notes/aot.md`, release `rel-3`.
- `JohnUzoka/terrabuilder-nx` (main `2ecd8625`): <https://github.com/JohnUzoka/terrabuilder-nx> — `toolchain.lock.json`, `terrabuilder_pkg/containers.py`, `scripts/toolchain/Containerfile`, `scripts/mesa/Containerfile`, `scripts/compile_terraria_aot.py`, `scripts/native/link_nro.py`, `docs/BUILDING.md`.
- `switchbrew/switch-tools` `elf2nro.c`: <https://github.com/switchbrew/switch-tools/blob/master/src/elf2nro.c> — NRO header layout (`NroStart` 0x10 bytes, then `NRO0`).
- `danfromtico/mesa-switch` (main `4a040943`): <https://github.com/danfromtico/mesa-switch>; `jhuz0/nvk-switch`: <https://github.com/jhuz0/nvk-switch>; `danfromtico/switch-dev`: <https://github.com/danfromtico/switch-dev>.
- `MonoGame/MonoGame` README (Switch listed under registered-developer consoles): <https://github.com/MonoGame/MonoGame>.
- Docker Hub tags/digests for `devkitpro/devkita64` (verified 2026-12-19): <https://hub.docker.com/r/devkitpro/devkita64/tags>; MCR manifest for `dotnet/sdk:9.0.102-noble`; local verification of `mono-nx-sdk-linux-x64.zip` SHA-256 and `native/smoke/out/stardewmapi-smoke.nro` bytes.
