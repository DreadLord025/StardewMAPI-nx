# .NET 10 LTS port — status and first full-game build (2026-12-22; default flipped 2026-12-23)

**Scope:** wire the .NET 10 LTS mono-nx SDK (`sdk-release-net10` / `libnx-net10`) into the
StardewMAPI-nx toolchain as an **opt-in** release, run the full game + SMAPI + NPC Map Locations
managed pipeline (ILLink → AOT → link → NRO) in Docker on it, fix what broke, and keep the default
v9.0.23 flow unchanged. No hardware access; no change to the default toolchain image.

> **Update 2026-12-23 — .NET 10 LTS is now the default.** The repository defaults were flipped to
> `.NET 10 LTS`: default toolchain image `stardewmapi-nx-toolchain:20260219-rel3-sdk-net10`,
> default SDK archive `mono-nx-sdk-net10-linux-x64-release.tar.gz` (`sdk-release-net10`,
> SHA-256 `b38c0abf…f24830`), default TFM `net10.0` for SDK path detection (`stage_aot.sh`,
> `stage_link.sh`, `src/native/Makefile`, CLI/GUI Docker image defaults, `doctor` image check,
> `scripts/README.md` and docs). `scripts/docker/build_release_sdk_image.sh` defaults to
> `--release net10`. The legacy v9.0.23 (.NET 9) flow stays opt-in:
> `build_release_sdk_image.sh --release v9023` (image `stardewmapi-nx-toolchain:20260219-rel3-sdk-v9023`,
> `STARDEWMAPI_NX_MONO_NX_SDK_V9023_*` constants in `scripts/common.sh`, `MONO_NX_TFM=net9.0` /
> `MONO_NX_CONFIG=Release` to force detection on a mixed tree). The statements below about the
> "default v9.0.23 flow" describe the state when this port was developed (§3–§4) and are kept as
> the validation record.

Companion doc: `docs/research/mono-dotnet10-port.md` (the runtime rebase, SDK build and hello
validation that precede this work).

---

## 0. Verdict

- **The full managed pipeline now runs on .NET 10 in Docker.** With the net10 image
  (`stardewmapi-nx-toolchain:20260219-rel3-sdk-net10`) the production mod configuration
  (`stage_aot.sh --extra-library-trim --aot-dedup --llvm` → `stage_link.sh`) completes:
  84 trimmed DLLs, 85 AOT modules (incl. the dedup container), 149,252/150,060 methods,
  `stage_link` CALL26 status `ok`, **NRO 147,102,828 B** (net9 final: 145,237,472 B, +1.28 %),
  CALL26 headroom **61,247,512 B ≈ 58.4 MiB** of 128 MiB (net9: 62,396,600 B ≈ 59.5 MiB).
- **BCL patch still applies unchanged** to the .NET 10 Release `System.Private.Xml.dll`
  (`Status: Applied, verified=True`; 0x`bcf9642f4181` → 0x`491b4cf79f0e`, the same patched hash as
  the net9 Release SDK). No BCL patch re-port was needed.
- **Two real net10 deltas at link time:** `System.Net.Security` references 3 new
  `CryptoNative_*` OpenSSL shim symbols (`GetDefaultSignatureAlgorithms`, `SslSetClientSigalgs`,
  `SslSetSigalgs`) → added as weak zero-return stubs to `src/native/stubs/bcl_native_stubs.c`
  (harmless on v9). `System.IO.Compression` now pulls two extra framework DLLs
  (`System.IO.Compression.dll`, `System.IO.Compression.Brotli.dll`) and needs the separate brotli
  archives → Makefile adds `libbrotlienc/dec/common.a` when present and the archive `libz.a`
  stays unnecessary (SDK brotli + devkitPro zlib link fine).
- **No TFM/reference breakage** in the game/SMAPI/mod assemblies: net9-targeted game DLLs trim
  against net10 BCL with 0 ILLink errors (207 warnings vs 216 on net9, same IL2xxx families).
- **Default v9.0.23 flow was untouched at the time of the port:** `--release v9023` and the existing image/scripts resolve
  identical paths; a v9.0.23 hello build (ILLink + dedup AOT + link) and a v9.0.23 full `stage_aot`
  still run unchanged. Since 2026-12-23 the default is .NET 10 (§ top update) and v9.0.23 is the
  opt-in legacy release.
- **Not yet validated on .NET 10:** NeXium boot of the full game NRO (only the net10 hello NRO was
  booted), real Switch hardware, save/load + SMAPI startup + mods + sockets on net10, interpreter
  mode. Hardware validation is in progress on the flipped default.

---

## 1. What exists for .NET 10 (checked 2026-12-22)

| Item | State |
| --- | --- |
| `DreadLord025/dotnet_runtime` branch `libnx-net10` @ `3d5179750` (annotated tag `sdk-release-net10`) | dotnet/runtime **v10.0.16** (`e90aefe1c`) + libnx merge + 7 terrabuilder fixes + coop allocator/LLVM barrier/strftime + sockets/minipal/mono.proj/offsets/`assembly.c` preload fixes + `libnx-net10/` recipe. Local clone: `C:\Users\DreadLord\Downloads\Nintendo\dotnet_runtime-net10` |
| `DreadLord025/mono-nx` release `sdk-release-net10` | asset `mono-nx-sdk-net10-linux-x64-release.tar.gz`, **127,659,627 B**, SHA-256 `b38c0abfaf1c79211c74188ccee32bc3ba4596a8c949c25c44c10c1257f24830`; local copy `%TEMP%\opencode\net10-status\mono-nx-sdk-net10-linux-x64-release.tar.gz`. Tarball has a `sdk/` top-level prefix (551 entries); **does not ship** `src/libraries/System.Private.CoreLib/src/ILLink/ILLink.{Descriptors,LinkAttributes}.Shared.xml` (only the mono `ILLink.Descriptors*.xml`) — see §3 |
| `DreadLord025/dotnet_runtime` / `mono-nx` default | `libnx-v9.0.23` @ `4ccf7cb0d` / release `sdk-release-v9023` (unchanged default). Local clone: `...\Nintendo\dotnet_runtime-v9023` |
| Toolchain image v9.0.23 | `stardewmapi-nx-toolchain:20260219-rel3-sdk-v9023` (a43069148cb9, 5.56 GB) — **legacy opt-in** (`--release v9023`) since 2026-12-23 |
| Toolchain image .NET 10 (new) | `stardewmapi-nx-toolchain:20260219-rel3-sdk-net10` (1cd15ef8a37f, 5.42 GB) — **default** since 2026-12-23; built by `scripts/docker/build_release_sdk_image.sh --release net10` from base `stardewmapi-nx-toolchain:20260219-rel3` + net10 tarball + vendored ILLink XMLs |
| SDK build image (for rebuilding the SDK itself) | `net10-mono-build:local` + container `mono-net10` (prior work; not needed for the port) |

**What powers .NET 10:** Mono **10.0.16.0** compiled from dotnet/runtime **v10.0.16** Release
(`libmonosgen-2.0.a` 50,941,294 B, 285 objects, `.text` 2,378,884 B — same native size as v9.0.23
Release), Release BCL **171 framework DLLs** 16,640,512 B + CoreLib 4,983,296 B (net9 Release SDK:
168 DLLs 14.89 MB + 5.57 MB), ILLink **10.0.0.0** (`Mono.Linker/Release/net10.0/illink.dll`, runs on
the base image's .NET 11.0.101 runtime), bundled LLVM **19.1.0** `mono-aot-cross` + `opt` + `llc` +
`libc++.so.1` in `bin/mono/linux.x64.Release/cross/linux-x64/libnx-arm64/`, separate
`libbrotlienc/dec/common.a` + `libz.a` in `bin/native/net10.0-libnx-Release-arm64/`, ICU 77.1 from
rel-3. The SDK-level hello validation (NRO 56.3 MB booted in NeXium printing `Runtime: 10.0.16`,
BCL patch applied, LLVM compile) is in `mono-dotnet10-port.md` §5.

**Gaps that remained before this work:** repo scripts/`Makefile` hardcoded `net9.0` paths and the
net9 `ILLink.LinkAttributes.xml`; no net10 toolchain image build path; no net10 game AOT/link run;
no net10-specific native stubs.

---

## 2. What now works on .NET 10

| Check | Result | Evidence |
| --- | --- | --- |
| net10 image build | OK, layout verification passes | `build_release_sdk_image.sh --release net10` → `Built stardewmapi-nx-toolchain:20260219-rel3-sdk-net10 (sha256:1cd15ef8a37f…)`; `Release SDK layout OK: /opt/mono-nx-sdk (net10.0)` |
| SDK auto-detection | `Release` + `net10.0` selected from SDK contents | `stage_aot.sh --dry-run`: ILLink `Mono.Linker/Release/net10.0/illink.dll`, framework `runtime/net10.0-libnx-Release-arm64`, `-x ILLink.Descriptors.xml -x ILLink.Descriptors.Shared.xml -x ILLink.LinkAttributes.Shared.xml` |
| BCL patch (`patch-bcl`) | applied + verified on net10 `System.Private.Xml.dll` | log: `BCL patch applied … (bcf9642f4181… -> 491b4cf79f0e…; backup …)` |
| Full mod ILLink | 84 DLLs, 17,505,792 B, 207 warnings, **0 errors** | `net10-final/build/aot/logs/illink.log` |
| Full mod AOT (`--llvm --aot-dedup --extra-library-trim`) | 85 modules (84 + dedup container), 149,252/150,060 methods, AOT `.text` **61,149,648 B** | `net10-final/build/aot/aot-manifest.json` |
| Full mod link | **OK**, NRO **147,102,828 B** (sha256 `fbf5f9d1…f8987`), CALL26 headroom **61,247,512 B (58.4 MiB)**, status `ok` | `net10-final/build/link/link-manifest.json` |
| Hello fixture (net10.0) with repo scripts | OK, NRO **58,987,996 B**, **boots in NeXium 0.1.0**: `DEDUP_HELLO_OK checksum=5410`, `managed Main returned`, `Terminating application` | scratch `net10-port/hello-net10-builddir`, NRO copy booted as `zzz-ours.nro` / `hello-net10-copy.nro` (see NeXium cache note §5) |
| net9 hello regression (v9023 image + new scripts/Makefile/stubs) | OK, 11 trimmed DLLs, 24,401/24,826 methods, NRO 58,278,364 B, headroom 109 MiB | scratch `net10-port/hello-net9` |
| net9 full `stage_aot` regression (v9023, std mod config) | behaves as before: ILLink 96 DLLs, fails at same `SMAPI.Toolkit.dll` / Markdig step (pre-existing) | log `net10-port/net9-std-aot.log` |

### net9 vs net10 — production mod configuration

Both: `--extra-assemblies-dir build/bake/aot-inputs --extra-library-trim --aot-dedup --llvm`,
BCL patch enabled, same inputs (23 roots: 15 game + 8 extras from the final build workdir), same
native inputs (`mgruntime` / `turbo` libvulkan / Vulkan headers from `build-final/inputs`).
net9 numbers are the final build in `Nintendo\build-final\final\work\build`.

| Metric | net9 (v9.0.23 Release) | net10 (v10.0.16 Release) | Δ |
| --- | ---: | ---: | ---: |
| Trimmed DLLs | 82 | 84 (+`System.IO.Compression.dll`, `System.IO.Compression.Brotli.dll`) | +2 |
| ILLink output bytes | 17,446,912 | 17,505,792 | +58,880 (+0.34 %) |
| ILLink warnings / errors | 216 / 0 | 207 / 0 | −9 |
| AOT modules (incl. dedup container) | 83 | 85 | +2 |
| Methods compiled / total | 148,587 / 149,334 | 149,252 / 150,060 | +665 / +726 |
| Dedup pool: added / compiled / `.text` | 56,611 / 49,501 / 13,874,028 B | 55,315 / 49,251 / 13,824,492 B | −49,536 B |
| AOT `.text` (total) | 60,475,056 B | 61,149,648 B | +674,592 (+1.12 %) |
| AOT `.text` (modules, no dedup pool) | 46,601,028 B | 47,325,156 B | +724,128 |
| AOT objects (main + LLVM sidecars) | 83.48 MB (66.89 + 16.58 main) | 84.57 MB (67.99 + 16.58 main) | +1.10 MB |
| LLVM sidecar objects | 195,921,424 B | 198,145,872 B | +2.22 MB |
| AOT stage time (LLVM, 20 cores) | 1,838 s | 1,616 s | −12 % |
| ELF `.text` (linked) | 71,151,056 B | 72,302,096 B | +1,151,040 (+1.62 %) |
| `.mono_aot_method_tables` | 657,600 B @ 71,163,528 | 655,632 B @ 72,314,584 | −1,968 B |
| CALL26 tables end | 71,821,128 B | 72,970,216 B | +1,149,088 |
| **CALL26 headroom** (of 128 MiB) | **62,396,600 B (59.5 MiB)** | **61,247,512 B (58.4 MiB)** | **−1,149,088 (−1.1 MiB)** |
| ROMFS files / bytes | 84 / 49,344,127 | 86 / 49,403,014 | +2 / +58,887 |
| **NRO** | **145,237,472 B** | **147,102,828 B** | **+1,865,356 (+1.28 %)** |
| ELF | 214,852,200 B | 223,386,640 B | +8.53 MB (debug) |

The +1.2–1.6 % `.text`/NRO growth is the net10 Release BCL delta (Brotli split + larger CoreLib
AOT: 20.9 MB `.text` vs 19.9 MB on net9 for the full graph); CALL26 still keeps ~58 MiB headroom,
so the modset still fits comfortably under the 128 MiB CALL26 window and the 256 MiB NRO loader
cap. `RomFS` MVID/SHA-256 validation passed 84/84 on net10.

### Standard "extras rooted" mod config (no `--extra-library-trim`)

`stage_aot.sh --extra-assemblies-dir …/bake/aot-inputs` (default flags, no `--extra-library-trim`,
no LLVM/dedup) runs ILLink (97 DLLs on net10 / 96 on net9) and AOT-compiles 93 modules, then fails
at the same module on **both** SDKs:

```
[stage_aot] mono-aot-cross: SMAPI.Toolkit.dll -> obj/SMAPI.Toolkit.o
[stage_aot] ERROR: mono-aot-cross failed for SMAPI.Toolkit.dll (exit 1 …)
Failed to load method 0x6000187 from '…/trimmed/SMAPI.Toolkit.dll' due to Could not load file or assembly
'Markdig, Version=0.44.0.0, Culture=neutral, PublicKeyToken=null' or one of its dependencies.
```

`Markdig.dll` is not in `build/bake/aot-inputs`; when `SMAPI.Toolkit.dll` is rooted as a plain
extra (129 KB trimmed vs 43 KB with `--extra-library-trim`) the Markdig-calling method survives.
This is **pre-existing on v9.0.23**, not a net10 regression. Use the production
`--extra-library-trim` config (or ship `Markdig.dll` in `aot-inputs`).

---

## 3. Changes on `work/dotnet10-runtime` (all gated / auto-detected; default v9 flow unchanged)

| File | Change |
| --- | --- |
| `scripts/common.sh` | `mono_nx_sdk_config_for` also reports `Release` when `runtime/net10.0-libnx-Release-arm64` + `mono/libnx.arm64.Release` exist; new `mono_nx_sdk_tfm_for` (`net10.0` if the net10 framework dir exists, else `net9.0`); new constants `STARDEWMAPI_NX_TOOLCHAIN_NET10_IMAGE_DEFAULT` (`:20260219-rel3-sdk-net10`), `…_SDK_NET10_URL_DEFAULT`, `…_SDK_NET10_SHA256_DEFAULT`, `…_SDK_NET10_ARCHIVE_DEFAULT`. Default image/SDK constants untouched |
| `scripts/stage_aot.sh` | Uses `mono_nx_sdk_tfm_for`: ILLink `$SDK_TFM/illink.dll`, runtime dir `$SDK_TFM-libnx-<cfg>-arm64`, `find` fallback `runtime/net*-libnx*`. For the net10 layout (no `mono/.../ILLink.LinkAttributes.xml`) passes `-x ILLink.Descriptors.xml -x ILLink.Descriptors.Shared.xml -x ILLink.LinkAttributes.Shared.xml`; uses SDK copies or falls back to `scripts/aot-trim/dotnet10-illink/` when the tarball lacks them; manifest `illink.descriptors` lists the actual names. v9 emits the exact same two `-x` args and descriptor list as before |
| `scripts/docker/Containerfile.release-sdk-net10` (new) | `FROM stardewmapi-nx-toolchain:20260219-rel3`; verifies the net10 tarball SHA-256; `tar -xzf --strip-components=1 -C /opt/mono-nx-sdk`; copies the vendored shared ILLink XMLs into `dotnet_runtime/src/libraries/System.Private.CoreLib/src/ILLink/`; `chmod +x` aot-cross/opt/llc; layout tests (illink net10.0, runtime net10, brotli libs, libmonosgen Release); label/ENV image tag `:20260219-rel3-sdk-net10` |
| `scripts/docker/build_release_sdk_image.sh` | New `--release v9023\|net10` (default `v9023`, identical behaviour). `net10` selects the net10 Containerfile, URL, SHA-256, asset name, image tag and ILLink TFM for verification; always stages a temp build context with the tarball + `scripts/aot-trim/dotnet10-illink/`; verification step parameterised (`ILLINK_TFM`) |
| `scripts/aot-trim/dotnet10-illink/ILLink.Descriptors.Shared.xml`, `ILLink.LinkAttributes.Shared.xml` (new) | Vendored byte-identical copies from dotnet/runtime v10.0.16 (`src/libraries/System.Private.CoreLib/src/ILLink/`), SHA-256 `33d78208…ef2a` / `93b91dc1…1993`; required because the published net10 tarball omits them |
| `src/native/Makefile` | `MONO_NX_TFM` auto-detects `net10.0` vs `net9.0`; `NATIVE_LIB_DIR` uses it; `BROTLI_LIBS` adds `libbrotlienc.a libbrotlidec.a libbrotlicommon.a` only when present in the SDK native dir (v9 SDK has none → link line unchanged) |
| `src/native/stubs/bcl_native_stubs.c` | +3 weak zero-return `CryptoNative_*` stubs for the net10 `System.Net.Security` P/Invokes (`GetDefaultSignatureAlgorithms`, `SslSetClientSigalgs`, `SslSetSigalgs`); weak, so a v9 link never pulls them. Comment updated (86 → +3) |
| `docs/research/dotnet10-status.md` (new), `docs/research/mono-dotnet10-port.md` (update) | This status + results |

Not changed (verified unnecessary): `scripts/stage_link.sh` (already passes the detected
`MONO_NX_CONFIG`; worked as-is with the updated Makefile), `scripts/stage_bake.sh` /
`stage_patch.sh` / `stage_nsp.sh` / `stage_package.sh`, launcher C sources, `aot_config.ini`,
GamePatcher `patch-bcl` code (`.NET 10` applied unchanged), `native/hello` (still net9.0/9.0.102;
only its own build script is affected, see §6).

---

## 4. Exact commands

Environment: Windows host, Git Bash/MSYS2 (`C:\UnityProjects\DevKitPro\msys2\usr\bin\bash.exe`,
`MSYS_NO_PATHCONV=1` required only so Docker does not rewrite `/repo`/`/opt` container paths),
Docker Desktop linux/amd64 engine, 20 cores / 15 GB for the container. Paths:
`REPO=C:/Users/DreadLord/AppData/Local/Temp/opencode/wt-dotnet10-runtime`,
`SCRATCH=C:/Users/DreadLord/AppData/Local/Temp/opencode/net10-final`.

### 4.1 Build the net10 toolchain image

```bash
cd /c/Users/DreadLord/AppData/Local/Temp/opencode/wt-dotnet10-runtime
export TMPDIR=/c/Users/DreadLord/AppData/Local/Temp/opencode/net10-port/tmp   # host temp; optional on Linux/WSL
bash scripts/docker/build_release_sdk_image.sh --release net10 \
  --sdk-zip "C:/Users/DreadLord/AppData/Local/Temp/opencode/net10-status/mono-nx-sdk-net10-linux-x64-release.tar.gz"
# → [build_release_sdk_image] Built stardewmapi-nx-toolchain:20260219-rel3-sdk-net10 (sha256:1cd15ef8a37f…)
# → Release SDK layout OK: /opt/mono-nx-sdk (net10.0)
```

Without `--sdk-zip` the wrapper downloads
`https://github.com/DreadLord025/mono-nx/releases/download/sdk-release-net10/mono-nx-sdk-net10-linux-x64-release.tar.gz`
and checks SHA-256 `b38c0abf…f24830`. (`--release v9023` / no option is unchanged: existing image
short-circuits, `--dry-run` prints the original plan.)

### 4.2 Full mod build (production config) — scratch workdir

Scratch workdir was assembled read-only from the net9 final build (never modified `build-final`):
`build/patch/game/managed` (249 DLLs), `build/patch/native-stubs`, `build/bake/aot-inputs` (8 DLLs),
`build/prepare/prepare.json` + empty `overlay/`, plus `gamepatcher/` (copy of
`StardewMAPI.Nx.GamePatcher.Cli/bin/Release/net11.0`, sha256 `f65a0096…`).

```bash
# AOT (≈ 27 min on 20 cores; llvm + dedup; BCL patch auto-applied to the net10 SDK DLL in-container)
docker run --rm --platform linux/amd64 \
  -v "C:/Users/DreadLord/AppData/Local/Temp/opencode/wt-dotnet10-runtime:/repo:ro" \
  -v "C:/Users/DreadLord/AppData/Local/Temp/opencode/net10-final:/work" \
  --entrypoint /bin/bash stardewmapi-nx-toolchain:20260219-rel3-sdk-net10 \
  /repo/scripts/stage_aot.sh --workdir /work --sdk /opt/mono-nx-sdk \
    --extra-assemblies-dir /work/build/bake/aot-inputs \
    --extra-library-trim --aot-dedup --llvm \
    --gamepatcher-dll /work/gamepatcher/StardewMAPI.Nx.GamePatcher.Cli.dll
# → AOT stage complete; compiled: 149252/150060 methods; .text main 17129312 + llvm 44020336 = 61149648 B
# → CALL26 budget (estimated): headroom 61796446 B (~58 MiB), status ok

# Link (mgruntime/Vulkan inputs exactly as the net9 final build: build-final/inputs mounted at /inputs)
docker run --rm --platform linux/amd64 \
  -v "C:/Users/DreadLord/AppData/Local/Temp/opencode/wt-dotnet10-runtime:/repo:ro" \
  -v "C:/Users/DreadLord/AppData/Local/Temp/opencode/net10-final:/work" \
  -v "C:/Users/DreadLord/Downloads/Nintendo/build-final/inputs:/inputs:ro" \
  -e MGRUNTIME_LIB_DIR=/inputs/mgruntime -e MGRUNTIME_INCLUDE_DIR=/inputs/mgruntime/include \
  -e VULKAN_LIB_DIR=/inputs/turbo/lib -e VULKAN_HEADERS_DIR=/inputs/vulkan-headers \
  --entrypoint /bin/bash stardewmapi-nx-toolchain:20260219-rel3-sdk-net10 \
  /repo/scripts/stage_link.sh --workdir /work --sdk /opt/mono-nx-sdk
# → [stage_link] CALL26 budget: ELF .text 72302096 B, .mono_aot_method_tables 655632 B @ 72314584
#   (tables end 72970216 B), headroom 61247512 B (~58 MiB) of 134217728 B, status ok
# → [stage_link] link stage complete: …/StardewMAPI-nx.nro (147102828 bytes, sha256 fbf5f9d1…f8987)
```

Outputs (scratch, not in git): `%TEMP%\opencode\net10-final\build\{aot,link}\`, NRO
`net10-final\build\link\StardewMAPI-nx.nro` (147,102,828 B, sha256
`fbf5f9d1d74a696ed95ddbb0e92ac09b8648b80140ae4f0ed74e53e2de5f8987`).

### 4.3 Hello fixture (net10.0 `hello.dll` + `DedupLib.dll`) — booted in NeXium

```bash
docker run --rm --platform linux/amd64 \
  -v "…/wt-dotnet10-runtime:/repo:ro" -v "…/net10-port/hello-net10-builddir:/work" \
  -v "…/net10-status/work/out:/in:ro" \
  --entrypoint /bin/bash stardewmapi-nx-toolchain:20260219-rel3-sdk-net10 \
  /repo/scripts/stage_aot.sh --workdir /work --assemblies-dir /in --no-bcl-patch --aot-dedup

docker run --rm --platform linux/amd64 \
  -v "…/wt-dotnet10-runtime:/repo:ro" -v "…/net10-port/hello-net10-builddir:/work" \
  -e DEFAULT_ASSEMBLY=/hello.dll \
  --entrypoint /bin/bash stardewmapi-nx-toolchain:20260219-rel3-sdk-net10 \
  /repo/scripts/stage_link.sh --workdir /work --out-dir /work/build/link
# → NRO 58987996 B (sha256 d20d139f…ffc46), ELF .text 19696640 B, headroom 114405272 B
```

NeXium 0.1.0 (`nexium.exe <nro>`, isolated `NEXIUM_DATA_ROOT`, `NEXIUM_DIAG=lite`,
`NEXIUM_LOG_LEVEL=debug`): managed output
`joined=1=one|2=two stack=InvalidOperationException:boom|   at DedupLib.Gen.ThrowDepth(Int32 d)    at Program.Main()`
/ `DEDUP_HELLO_OK checksum=5410` / `stardewmapi-nx: managed Main returned` / `Terminating application`.
NeXium note: it copies booted NROs into `%APPDATA%\NeXium\NRO\<basename>` and reuses a cached file
with the same basename — an earlier stale `hello-net10.nro` there shadowed the new file; booting
the same NRO under a fresh basename (`zzz-ours.nro`, `hello-net10-copy.nro`) boots the new build.

### 4.4 v9.0.23 regression

```bash
# dry-run with the default image: identical to before (net9.0 illink, 2 XMLs, net9.0 framework)
docker run --rm -v "…/wt-dotnet10-runtime:/repo:ro" -v "…/net10-status/work/out:/in:ro" \
  --entrypoint /bin/bash stardewmapi-nx-toolchain:20260219-rel3-sdk-v9023 \
  /repo/scripts/stage_aot.sh --workdir /work/dry --assemblies-dir /in --no-bcl-patch --dry-run
# net9.0 hello (fixture built with the image's .NET 9.0.102 SDK): stage_aot --aot-dedup + stage_link → rc=0,
# NRO 58278364 B, ELF .text 19208128 B, headroom 114896800 B (109 MiB).
```

---

## 5. Blockers / gaps and remaining checklist (.NET 10)

Nothing blocks the build; remaining work is validation and flipping the default.

1. **Full-game boot on net10 NRO** — NeXium (needs the SD/content layout) and real Switch V2:
   SMAPI startup, save load/save (BCL-patched net10 `System.Private.Xml.dll`), mods (NPC Map
   Locations + 81-module set), `System.Net.Sockets` net10 changes (NetworkTransport), GC stability,
   FPS. The net10 NRO is in scratch `net10-final\build\link\StardewMAPI-nx.nro`.
2. **Flip the default — DONE 2026-12-23:** `STARDEWMAPI_NX_TOOLCHAIN_IMAGE_DEFAULT` (and the SDK URL/SHA/archive defaults + legacy `*_V9023_*` constants) in `scripts/common.sh`, the copies of the pin in `src/StardewMAPI.Nx.Cli/{BuildOrchestrator,DoctorCommand,HelpText}.cs`, `src/StardewMAPI.Nx.Gui.Core/GuiSettings.cs` (+ `MainWindow.xaml`, `Preflight.cs`), `src/StardewMAPI.Nx.Gui/README.md`, `scripts/README.md`, `scripts/docker/build_release_sdk_image.sh` (default `--release net10`), `scripts/stage_aot.sh`/`stage_link.sh`/`stage_nsp.sh`/`build_hacbrewpack.sh`/`fetch_llvm_aot.sh` help texts and the docs were updated; v9.0.23 remains selectable via `--release v9023` / `MONO_NX_TFM=net9.0`.
3. **Publish-side fix (mono-nx):** `gather_sdk.sh` should pack
   `src/libraries/System.Private.CoreLib/src/ILLink/ILLink.{Descriptors,LinkAttributes}.Shared.xml`
   into the net10 SDK archive (currently missing from the published tarball; worked around by the
   vendored copies in `scripts/aot-trim/dotnet10-illink/` and the net10 Containerfile). A zip-named
   asset or `--sdk-format` in `build_release_sdk_image.sh` could also unify zip vs tar.gz.
4. **Standard extras-rooted mod config:** either always pass `--extra-library-trim` for mod
   builds (production already does), or include `Markdig.dll` in `aot-inputs`; fails identically on
   net9, so not a net10 blocker.
5. **`--disable-opt ipconstprop`** is still passed when extras are present (workaround for the
   Debug net9 ILLink 9.0.0 assert). Release net9/net10 ILLink completed with it; dropping it on
   net10 extras trimming is an optional cleanup/IL-diff check (not done).
6. **`native/hello`** (`global.json` 9.0.102, `App.csproj` net9.0, `build.sh` SDK paths) not
   updated here; only needed if hello is moved to the net10 SDK by default (`mono-dotnet10-port.md`
   §6.4 still applies).
7. **Tests/CI:** net10 smoke job (`build_release_sdk_image.sh --release net10 --dry-run` / hello) not
   added yet; the hardcoded `net9.0-libnx-Release` probes and default image in `tests/native/*.sh`
   (`aot_dedup_check.sh`, `harmony_llvm_fallback_check.sh`) now accept net10 when net10 is default.
8. **Runtime deltas to watch on hardware:** 3 new OpenSSL-shim stubs return 0/NULL as the existing
   86 do (single-player does not use TLS at start-up); `System.IO.Compression.Brotli.dll` is now
   trimmed/AOT'd and linked against the SDK brotli archives; net10 `System.Net.Sockets` engine
   changes come from `libnx-net10`.

### README lines that should change later (README not edited here — rewritten separately)

Current `README.md` (a09d4aa) lines to update once .NET 10 becomes the default (or when the
status text is refreshed):

- L33 `- **AOT/build options:** default toolchain is the mono-nx Release SDK v9.0.23 (`sdk-release-v9023`) with bundled LLVM 19.1; …` → mention the .NET 10 LTS SDK option (`sdk-release-net10`, image `…-sdk-net10`, `stage_aot.sh --extra-library-trim --aot-dedup --llvm`; NRO 147.1 MB, CALL26 headroom 58.4 MiB, validated in Docker; hardware boot pending) and keep v9.0.23 as default until validated.
- L41 `- **Foundation:** .NET 10 LTS (`sdk-release-net10` / `libnx-net10`) is hello-validated and awaits the full game/SMAPI build and hardware validation; the Release v9.0.23 SDK is the default toolchain.` → now full game/SMAPI ILLink → AOT → link passes on .NET 10 in Docker (NRO 147.1 MB, 58.4 MiB CALL26 headroom); awaiting NeXium/hardware validation.
- L68 `**Requirements:** … default toolchain image `stardewmapi-nx-toolchain:20260219-rel3-sdk-v9023`, mono-nx Release SDK v9.0.23 + LLVM 19.1 …` → add `bash scripts/docker/build_release_sdk_image.sh --release net10` for the opt-in `:20260219-rel3-sdk-net10` image.
- L99–101 table rows:
  - `| Host / build SDKs | .NET SDK `11.0.101` (host + CLI), .NET `9.0.102` (ILLink inside the toolchain image) |` → note ILLink 10.0.0.0 also runs on the image's .NET 11 runtime.
  - `| Game runtime | .NET 9 BCL, Mono `9.0.23.0` via mono-nx Release SDK `sdk-release-v9023` …` → keep as default, add `.NET 10 BCL, Mono 10.0.16.0 via sdk-release-net10 (opt-in image `:20260219-rel3-sdk-net10`)`.
  - `| .NET 10 LTS SDK (preview) | `sdk-release-net10` … - hello-validated only |` → drop "hello-validated only": full game/SMAPI build passes in Docker, hardware pending.
- L117–118 fork lines: `sdk-release-net10` description "(.NET 10 LTS, hello-validated)" → "(.NET 10 LTS, full game/SMAPI Docker build validated; hardware pending)".
