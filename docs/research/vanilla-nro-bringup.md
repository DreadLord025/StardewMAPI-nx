# Vanilla Stardew Valley NRO bring-up: prepare → patch → AOT → link → first NeXium boot

**Status (2026-12-20): the full vanilla pipeline ran end-to-end on the desktop Stardew Valley 1.6.15.24356 install and the link succeeded; NeXium 0.1.0 booted the resulting NRO into managed `StardewValley.Program.Main` (`mono_jit_exec`) and then hit the first runtime failure.**

- **prepare** → 243 top-level game DLLs + 3,561 Content files (561,626,710 B) staged.
- **patch v2** → `StardewMAPI.Nx.GamePatcher.Cli` applied **9/9** main passes to `Stardew Valley.dll` (output SHA-256 `98340d0f…a6e`, 5,390,848 B; Newtonsoft.Json companion absent → 1 skipped pass), the mgruntime-built `MonoGame.Framework.dll` (762,368 B, file version 3.8.3.1) replaced the desktop 3.8.0.1641 file, and `stardewmapi-nx-native-stubs` generated **2,963** P/Invoke stubs (11 stub libraries, 176 real-library symbols incl. 172 `mgruntime`).
- **AOT** → 243 DLLs scanned → 14 roots → ILLink 71 DLLs (164 warnings, 0 errors) → 71/71 AOT objects, **231,775 / 232,595** methods compiled (820 skipped), objects 356,291,160 B, AOT `.text` **96,534,144 B (92.06 MiB)**, 71/71 MVID + SHA-256 matched with RomFS, 140.0 s.
- **link** → first attempt failed (R_AARCH64_CALL26 truncation + 105 undefined BCL-native symbols); with a temp linker script (`aot-method-tables.ld` + specs) and a temp `link_stubs.c`, `stage_link.sh` succeeded: **`StardewMAPI-nx.nro`, 225,352,060 B, SHA-256 `6f5313e4cc30d54ec4d3fcfab491ad9210fedd330b90b265268cee837f861e11`**, `HOMEBREW` at 0x8 / `NRO0` at 0x10, `nm -u` = **0** undefined symbols, 71 AOT module symbols, 0 warnings in `build.log`.
- **boot (NeXium 0.1.0)** → launcher logs, ICU, AOT registration, `mono_jit_init`, loads `/Stardew Valley.dll`, enters `mono_jit_exec`; the game's `GameRunner..ctor` has **no AOT code**: `mono-aot-cross` skipped it with `Method not found: void Microsoft.Xna.Framework.Game.add_Exiting(System.EventHandler`1<System.EventArgs>)` because the mgruntime `MonoGame.Framework.dll` (3.8.3.1) lacks 13 APIs that Stardew 1.6.15.24356 references (`Game.Exiting`, `GameWindow.GetDisplayIndex/CenterOnDisplay`, `Texture2D.ActualWidth/ActualHeight/SetImageSize`, `Cue.Volume/Pitch/IsPitchBeingControlledByRPC`, `CueDefinition`, `SoundBank.Exists`, `AudioEngine.GetReverbSettings/GetCategoryIndex`). Result: `System.ExecutionEngineException: Attempting to JIT compile method 'void StardewValley.GameRunner:.ctor ()' while running in aot-only mode.` The game's `Program.handleException` then crashed in `Environment.GetFolderPath(SpecialFolder.LocalApplicationData)` → `System.IO.PersistedFiles.GetHomeDirectory()` → `Debug.Fail` in the Debug mono-nx CoreLib (`Unable to get home directory: System.IO.IOException: error`), hiding the original exception until a throwaway probe (temp only: `Program.WriteLog` → `ldnull; ret`) exposed it.

No game files were modified; all outputs and workarounds live under `C:\Users\DreadLord\AppData\Local\Temp\opencode\vanilla-e2e\`. Repo changes: `scripts/stage_patch.sh` (v2), its section in `scripts/README.md`, and this report. `scripts/stage_link.sh`, `scripts/stage_aot.sh` and `src/native/` were **not** modified.

---

## 1. Inputs (frozen copies under `vanilla-e2e\inputs\`)

Game (read-only): `C:\Program Files (x86)\Steam\steamapps\common\Stardew Valley` — desktop 1.6.15.24356, 243 top-level DLLs (165 of them the .NET 6 runtime), `Content/` 3,561 files / 561,626,710 B. `Stardew Valley.dll` SHA-256 `7f1e5b8e58d2758b78570ba771bbeb03d33522f62188bf6c32edf0cf626deaee` (6,268,416 B, MVID `aa1f513a-94f0-4ef6-a35f-2d5b4a3721bf`); desktop `MonoGame.Framework.dll` 2,183,168 B, ProductVersion `3.8.0.1641+dd3a5f8f…`, SHA-256 `92e5423a…94de`.

Inputs were copied into `vanilla-e2e\inputs\` at the start because another agent was editing `native/mgruntime` (the copied `libmgruntime.a` / `libSDL2.a` hashes below differ slightly from the values recorded in `monogame-mgruntime-build.md`). A snapshot of `scripts/` + `src/native/` was mounted as `/repo` in the container (`vanilla-e2e\repo-snapshot\`) so parallel edits could not change what the run executed.

| Input | Bytes | SHA-256 |
| --- | ---: | --- |
| `mgruntime\libmgruntime.a` | 10,344,758 | `81c091c0c1daad8436e1a762f96c032750fe1dd9d193563e9310cfee84993877` |
| `mgruntime\libSDL2.a` | 9,493,806 | `b2e6f37eb60037dfbdd7705b080e22a80aeadb8d84782cf32bde87db8fc271a2` |
| `mgruntime\libFAudio.a` | 1,771,018 | `5ce9607cc69140e201fea22332c5c2e637a9cb698a08920c3b5822165804e88b` |
| `mgruntime\include\` | 13 headers | `MGRUNTIME_INCLUDE_DIR` (not required by the launcher C, passed anyway) |
| `monogame\MonoGame.Framework.dll` | 762,368 | `0883d1a28ab7272f0847689ddaa9dd2bfe083ba68f666feade2a946739f62b95` (mgruntime Native build, file version 3.8.3.1) |
| `turbo\lib\libvulkan.a` | 123,225,474 | `0490c8780d04253e03c2af5cc14465680f60d9e2fab00ccbba3cbb2a92fc75a8` |
| `turbo\stubs\switch_elf_stubs.c` | 1,156 | `b3f8860a949b5e311720b9591f06d8f051abe06c668cf06dc791e8dd5ca69d5f` |
| `vulkan-headers\include\` | Vulkan-Headers 1.3.296 | extra `-I` only |
| `cli\gamepatcher\StardewMAPI.Nx.GamePatcher.Cli.dll` | 22,528 | `d50922ee…` (repo Release net11.0 build + deps) |
| `cli\native-stubs\stardewmapi-nx-native-stubs.dll` | 22,528 | `c5cd8d78…` (repo Release net11.0 build + deps) |
| `cli\patcher\StardewMAPI.Nx.Patcher.Cli.dll` | 14,848 | `cefa0856…` (repo Release net11.0 build + deps) |

Toolchain: Docker image `stardewmapi-nx-toolchain:20260219-rel3` (`/opt/mono-nx-sdk` rel-3, devkitA64 20260219, .NET 11.0.101 at `/usr/local/bin/dotnet`). Host: Windows, .NET 11.0.101, Git Bash; NeXium 0.1.0 at `C:\Users\DreadLord\Downloads\nexium-windows-x86_64\nexium.exe`. The three CLI DLLs were built on the host from the repo Release outputs and ran unchanged in the container (the `dotnet` driver finds their sibling deps next to the DLL).

Work dir: `C:\Users\DreadLord\AppData\Local\Temp\opencode\vanilla-e2e\work` (`/workdir` in the container). Logs kept next to it: `stage_prepare.log`, `stage_patch.log`, `stage_aot.log`, `stage_link.log` (attempt 1), `stage_link2.log` (attempt 2), `stage_link3.log` (attempt 3), `verify_link.log`, `nexium-boot1.log`, `launcher-boot1.log`, `nexium-exp1.log`, `launcher-exp1.log`.

---

## 2. Stage runs

### 2.1 prepare (host)

```powershell
bash scripts/stage_prepare.sh --game-dir "C:/Program Files (x86)/Steam/steamapps/common/Stardew Valley" `
  --allow-missing-overlay --workdir "C:/Users/DreadLord/AppData/Local/Temp/opencode/vanilla-e2e/work" --version "0.1.0-vanilla-e2e"
```

`[stage_prepare] Copying Content (3561 files, 561626710 bytes)... / Copied 243 managed .dll files and 4 runtime/config files`; no overlay (`--allow-missing-overlay`), no mods staged. `prepare.json` validates as JSON.

### 2.2 patch (host) — `scripts/stage_patch.sh` v2

```powershell
bash scripts/stage_patch.sh --workdir "$root/work" `
  --gamepatcher-dll "$root/inputs/cli/gamepatcher/StardewMAPI.Nx.GamePatcher.Cli.dll" `
  --patcher-dll "$root/inputs/cli/patcher/StardewMAPI.Nx.Patcher.Cli.dll" `
  --nativestubs-dll "$root/inputs/cli/native-stubs/stardewmapi-nx-native-stubs.dll" `
  --monogame-dll "$root/inputs/monogame/MonoGame.Framework.dll" --clean
```

Exit 0. Outputs under `work/build/patch/`: `game/managed/` (243 DLLs), `gamepatcher-output/Stardew Valley.dll`, `game-patch-report.json`, `gamepatcher.log`, `native-stubs/{pinvoke_stubs.c,pinvoke_stubs.h,pinvoke-report.json}`, `native-stubs-policy.json`, `native-stubs.log`, `patch.json`.

- **GamePatcher**: `Assemblies: 2 targeted, 1 present, 1 written` / `Passes overall: 9 applied, 1 skipped, 0 unsupported`; `[Newtonsoft.Json] not found` (the 1.6.15 desktop game ships no `Newtonsoft.Json.dll`; the companion pass is skipped, not an error). `Stardew Valley.dll` output: 5,390,848 B, MVID `aa1f513a-94f0-4ef6-a35f-2d5b4a3721bf`, SHA-256 `98340d0fe587dd1c45f9bd4d0d6378c9293f3b5709a63dec8454616a22335a6e` (`verified=True`), matching `game-patcher-v2.md` §3.3. Modified methods: `LocalMultiplayer.Initialize`/`GameRunner..ctor`/`AddGameInstance`, `GameRunner.SetInstanceDefaults`, `KeyboardInput.Initialize`, `GameRunner.<.ctor>b__11_1`, `Program.get_sdk`, `DesktopClipboard.GetText/SetText`, `Utility.controllerMapSourceRect`, `Game1.takeMapScreenshot` ×2, `Program..cctor` + `LZ4NetCompression.*` + the three `LWJGL.LZ4.lwjgl_*` P/Invokes.
- **MonoGame swap**: desktop `MonoGame.Framework.dll` 2,183,168 B (`92e5423a…`) → mgruntime `MonoGame.Framework.dll` 762,368 B (`0883d1a2…`). `patch.json` records `monogame.mode = "replaced"`, original/installed bytes + SHA-256.
- **Mod patcher**: not invoked (`<prepare>/mods` empty → `mode: "passthrough-no-mods"`); the mod path itself was not exercised in this e2e.
- **Native stubs**: 15 managed assemblies scanned of 243 DLLs (63 not managed, 165 .NET runtime) → 3,139 unique symbols → **2,963 stubbed** from 11 libraries, **176 real-library** symbols = 172 `mgruntime` (the mgruntime `MonoGame.Framework.dll` imports its 172 entry points from library `mgruntime`) + `SDL_GetClipboardText`, `SDL_SetClipboardText`, `eglGetProcAddress`, `gnu_get_libc_version`. Because the tool's default `realLibraries` list does not contain `mgruntime`, the script generated `native-stubs-policy.json` (`realLibraries = [__Internal, nx, SDL2, EGL, GLESv2, vulkan, m, c, mgruntime]`) and passed it as `--policy` so those 172 symbols stay un-stubbed and resolve against `libmgruntime.a` instead of zero stubs shadowing the archive. Without the policy the tool stubs all 172 (`3135 stubbed, 4 real-library`), which would break the link/runtime. `pinvoke_stubs.c` 454,174 B SHA-256 `a892757ae201fdc21a29b39336af7d11d3082d01e6b30ed5e08e692527c61d79`; `pinvoke_stubs.h` 415,796 B `0cb7e85a…`; `pinvoke-report.json` 3,768,416 B; policy `77c5fc07…`.
- `patch.json` (`stardewmapi-nx.patch/2`, 3,760 B, SHA-256 `edd54847b21eb460da77b58ee7f8ee853067f9fa45c5892e5bb6ecaed39a2dd`) validates as JSON with all legacy keys plus the v2 keys. `game-patch-report.json` 27,410 B `e2f1f0f4…`.
- Script checks: `bash -n scripts/stage_patch.sh` clean; `--dry-run` with and without the explicit DLLs exits 0 and prints the planned commands (and warns when `--monogame-dll` is absent); running a copy of `common.sh` + `stage_patch.sh` outside the repo without built CLIs exits **3** with build hints; default repo discovery works; explicit-but-missing DLL exits 1. `stage_link.sh` needed no change — it already forwards every hook env var used below.

### 2.3 AOT (container, `/workdir` = `work`)

```powershell
docker run --rm --platform linux/amd64 `
  -v "$root/repo-snapshot:/repo:ro" -v "$root/work:/workdir" -e STARDEWMAPI_NX_WORKDIR=/workdir `
  stardewmapi-nx-toolchain:20260219-rel3 /bin/bash /repo/scripts/stage_aot.sh --workdir /workdir
```

Input resolved to `<patch>/game/managed` (assemblies-dir mode, auto-filter). Exit 0, 140.0 s. Key lines (full log `stage_aot.log`):

```text
[stage_aot] Input filter: 243 DLL(s) scanned, 14 selected, skipped non-managed=63 runtime=165 default-excluded=1 user-excluded=0
[stage_aot] Selected roots (14): BmFont.dll GalaxyCSharp.dll Lidgren.Network.dll Microsoft.Extensions.DependencyInjection.Abstractions.dll MonoGame.Framework.dll SkiaSharp.dll Stardew Valley.dll StardewValley.GameData.dll Steamworks.NET.dll System.Data.HashFunction.Core.dll System.Data.HashFunction.Interfaces.dll System.Data.HashFunction.xxHash.dll TextCopy.dll xTile.dll
[stage_aot] ILLink produced 71 DLL(s) in 14731 ms (warnings: 164, IL2075=74, IL2026=27, IL2067=13, IL2070=11, IL2057=10, IL2060=8, IL2072=8, IL2080=3, IL2046=2, IL2091=2, IL2055=1, IL2059=1, IL2062=1, IL2077=1, IL2090=1, IL2100=1; errors: 0)
[stage_aot]   System.Private.CoreLib.dll: compiled 35279/35824 (skipped 545), object 51258984 B, .text 14082504 B, 17146 ms
[stage_aot]   MonoGame.Framework.dll: compiled 12203/12281 (skipped 78), object 16045728 B, .text 4106160 B, 4645 ms
[stage_aot]   Stardew Valley.dll: compiled 46241/46288 (skipped 47), object 81557960 B, .text 24943848 B, 22158 ms
[stage_aot]   StardewValley.GameData.dll: compiled 3958/3958 (skipped 0), object 5762552 B, .text 1440872 B, 1520 ms
[stage_aot] RomFS validation: 71/71 SHA-256 matched, 71/71 MVID matched, 0 MVID missing
[stage_aot] compiled: 231775/232595 methods (skipped 820), objects: 356291160 B, .text: 96534144 B, AOT time: 103338 ms, ILLink: 14731 ms
```

Manifest totals: `inputRoots 14`, `trimmedDlls 71`, `modulesOk 71`, `modulesFailed 0`, `objectBytes 356291160`, `textBytes 96534144` (92.06 MiB), `trimmedBytes`/`romfsDllBytes` 15,471,104, `illinkMillis 14731`, `aotMillis 103338`, `stageMillis 140021`. `aot-manifest.json` 169,787 B SHA-256 `be9154caaf1b25bbc5697ee2c0bd4d7dfd0973a87104ec5a232fb804bae4a8ea`; `mono_aot_modules.h` 4,751 B `8261cf11…`.

- `Stardew Valley.dll`: raw = **patched** 5,390,848 B `98340d0f…`; trimmed 5,387,776 B `e843874e…`; 46,241/46,288 compiled, **47 skipped** (baseline unpatched spike: 46,281/46,304, 23 skipped — the 24 extra skips are the MonoGame API mismatches documented in §3.2).
- `MonoGame.Framework.dll`: raw = **mgruntime build** 762,368 B `0883d1a2…`; trimmed 758,784 B `a8397ef0…`; 12,203/12,281 compiled (78 skipped), `.text` 4,106,160 B (vs. the desktop 3.8.0.1641 MonoGame that the spike AOT'd).
- Note: `Newtonsoft.Json.dll` was not added to the managed set (optional companion; the game does not reference it). Adding it to `<patch>/game/managed` would make `stage_aot.sh` select it as a 15th root, so a later SMAPI integration should control it via `AOT_EXCLUDE`/explicit root selection.

### 2.4 link (container) — three attempts

Common mounts/env for every attempt: `-v repo-snapshot:/repo:ro -v work:/workdir -v inputs:/inputs:ro`, `STARDEWMAPI_NX_WORKDIR=/workdir`, `MGRUNTIME_LIB_DIR=/inputs/mgruntime`, `MGRUNTIME_INCLUDE_DIR=/inputs/mgruntime/include`, `VULKAN_LIB_DIR=/inputs/turbo/lib`, `VULKAN_HEADERS_DIR=/inputs/vulkan-headers`, `DEFAULT_ASSEMBLY="/Stardew Valley.dll"`, `LAUNCHER_LOG="sdmc:/stardew/logs/launcher.log"`, and:

```text
EXTRA_SOURCES="/workdir/build/patch/native-stubs/pinvoke_stubs.c /inputs/turbo/stubs/switch_elf_stubs.c /workdir/build/link-extra/link_stubs.c"
```

#### Attempt 1 — plain hooks (failed, exit 2)

`EXTRA_LDFLAGS` unset. The launcher, shared helpers, `pinvoke_stubs.c` and `switch_elf_stubs.c` compiled cleanly (only the `dlshim disabled…` `#pragma message`). Link (`71 AOT object(s)`) failed with two independent error classes:

```text
/workdir/build/aot/obj/BmFont.o:(.data.rel.ro+0x0): relocation truncated to fit: R_AARCH64_CALL26 against `.text'
... (10 identical entries, .data.rel.ro+0x0..0x24; ld stops after 10)
(.text+0xe9b38): undefined reference to `gnu_get_libc_version'
(.text+0xe9e8c): undefined reference to `eglGetProcAddress'
(.text+0xb5858): undefined reference to `NetSecurityNative_ReleaseGssBuffer'
(.text+0xb5938): undefined reference to `NetSecurityNative_EnsureGssInitialized'
... 109 undefined-reference lines, 105 unique symbols
collect2: error: ld returned 1 exit status
```

- **CALL26 range.** libnx `switch.ld` places `.text` at 0x0, `.rodata` (+`.rela.dyn`/`.dynsym`…) next, then the RW RELRO/data segment with **`.data.rel.ro`** — where `mono-aot-cross` puts the method tables (`BL` CALL26 entries to `.text`). The failed map shows why it is out of range: `.text` = 0x664bfb0 (107,266,992 B = 102.30 MiB), `.rodata` = 0x4097ca0 (67,731,616 B), `.data.rel.ro` starts at 0xa827080 ≈ 168.2 MB from `.text` — far beyond ±128 MiB. The AOT objects' `.data.rel.ro` totals 1,002,404 B.
- **Undefined BCL-native symbols** (105 unique): 86 `CryptoNative_*` (`System.Security.Cryptography.*`/`System.Net.Security`, libSystem.Security.Cryptography.Native.OpenSsl shim), 17 `NetSecurityNative_*` (GSS/Kerberos shim), plus `eglGetProcAddress` and `gnu_get_libc_version` which `native-stubs` classifies as real-library (`EGL`, `c`) but no linked archive defines. mono-nx SDK rel-3 ships only `libSystem.IO.Compression.Native.a`, `libSystem.Globalization.Native.a`, `libSystem.Native.a` (no OpenSSL/GSS shims). These BCL P/Invokes are not visible to the game-DLL native-stubs scanner.

#### Attempt 2 — `-Wl,-T,<aot-method-tables.ld>` directly (failed, exit 2)

Moving the method tables into a read-only output section before `.rodata` (the `mono-nx.md` §4.5 / terrabuilder pattern) is the right fix, but with binutils 2.45 an augmenting script (`INSERT BEFORE .rodata`) passed as `-Wl,-T` **after** the `-T switch.ld` injected by `switch.specs` is rejected:

```text
ld: .rodata not found for insert
```

A minimal container experiment confirmed the ordering rule: `gcc -specs=switch.specs … -specs=<wrapper.specs>` where `<wrapper.specs>` is

```text
%rename link mono_nx_original_link

*link:
-T <abs path>/aot-method-tables.ld %(mono_nx_original_link)
```

puts the augmenting `-T` **before** `-T switch.ld` and works; `-T switch.ld … -Wl,-T,augment.ld` (after) fails.

#### Attempt 3 — temp linker script + temp BCL stub file (succeeded, exit 0)

Temp-only files (not in the repo; in `vanilla-e2e\work\build\link-extra\`):

- `aot-method-tables.ld` (675 B, SHA-256 `6cf9983e…`):

  ```ld
  SECTIONS
  {
      .mono_aot_method_tables (READONLY) : ALIGN(8)
      {
          */aot/obj/*.o(.data.rel.ro)
          */aot/obj/*.o(.data.rel.ro.local*)
          */aot/obj/*.o(.data.rel.ro.*)
      } :rodata
  }
  INSERT BEFORE .rodata;
  ```

- `aot-method-tables.specs` (118 B, `45f3f5a3…`): wrapper above with the absolute path `/workdir/build/link-extra/aot-method-tables.ld`.
- `link_stubs.c` (7,200 B, `9cd7d6f7…`): 105 zero-return stubs (`uintptr_t <sym>(void) { return 0; }`) generated from the attempt-1 undefined list: 86 `CryptoNative_*`, 17 `NetSecurityNative_*`, `eglGetProcAddress`, `gnu_get_libc_version`. They only satisfy the static link; TLS/GSS/EGL paths are not exercised at startup.

Final link invocation (same as attempt 1 plus):

```text
EXTRA_SOURCES="… /workdir/build/link-extra/link_stubs.c"
EXTRA_LDFLAGS="-specs=/workdir/build/link-extra/aot-method-tables.specs"
```

```powershell
docker run --rm --platform linux/amd64 `
  -v "$root/repo-snapshot:/repo:ro" -v "$root/work:/workdir" -v "$root/inputs:/inputs:ro" `
  -e STARDEWMAPI_NX_WORKDIR=/workdir -e MGRUNTIME_LIB_DIR=/inputs/mgruntime -e MGRUNTIME_INCLUDE_DIR=/inputs/mgruntime/include `
  -e VULKAN_LIB_DIR=/inputs/turbo/lib -e VULKAN_HEADERS_DIR=/inputs/vulkan-headers `
  -e "EXTRA_SOURCES=/workdir/build/patch/native-stubs/pinvoke_stubs.c /inputs/turbo/stubs/switch_elf_stubs.c /workdir/build/link-extra/link_stubs.c" `
  -e "EXTRA_LDFLAGS=-specs=/workdir/build/link-extra/aot-method-tables.specs" `
  -e "DEFAULT_ASSEMBLY=/Stardew Valley.dll" -e "LAUNCHER_LOG=sdmc:/stardew/logs/launcher.log" `
  stardewmapi-nx-toolchain:20260219-rel3 /bin/bash /repo/scripts/stage_link.sh --workdir /workdir --version 0.1.0-vanilla-e2e
```

Result: `link stage complete: /workdir/build/link/StardewMAPI-nx.nro (225352060 bytes, sha256 6f5313e4cc30d54ec4d3fcfab491ad9210fedd330b90b265268cee837f861e11)`, `build.log` has **0** warning/error lines.

##### Link artifacts

| Artifact | Bytes | SHA-256 |
| --- | ---: | --- |
| `StardewMAPI-nx.nro` | 225,352,060 | `6f5313e4cc30d54ec4d3fcfab491ad9210fedd330b90b265268cee837f861e11` |
| `StardewMAPI-nx.elf` | 360,078,576 | `4a8ee13d48ab3eb1bb36bc637c7e5ecb1ef80cff9a1939b1bdca1c960bf3d1b3` |
| `StardewMAPI-nx.map` | 17,520,604 | `a4951b876c144be9e422b24d853fb0f919395a00d015a3779a5da1ac911a936d` |
| `link-manifest.json` (`stardewmapi-nx.link/1`, valid JSON) | 1,532 | `64555e3d…` |
| RomFS stage (`romfs/`) | 73 files, 47,367,348 B | 71 trimmed DLLs + `icudt77l.dat` (31,895,376 B) + `aot_config.ini` |

- NRO header (host + container checks): `20 00 00 14 f0 00 00 00 48 4f 4d 45 42 52 45 57 4e 52 4f 30 …` → `HOMEBREW` at 0x8, `NRO0` at 0x10, `nroMagicOffset: 16`. `link-manifest.json`: `aotObjects: 71`, `romfsFiles: 73`, `nroMagicOffset: 16`, `version: 0.1.0-vanilla-e2e`.
- ELF: AArch64 PIE (`DYN`), 41 sections, 4 program headers; `aarch64-none-elf-size`: text 177,316,775 / data 634,616 / bss 2,675,000 / dec 180,626,391.
- Section layout (fix confirmed): `.text` 0x0 size 0x664bfb0 (107,266,992 B, RX segment); **`.mono_aot_method_tables` 0x664f4f0 size 0xf4bf4 (1,002,484 B) in the R-only segment right before `.rodata`** (`A`, not `W`); `.rodata` 0x4097ca0 (67,731,616 B); `.data.rel.ro` (non-AOT remainder) 0x7bf28 (507,688 B) in RW. Program headers: `LOAD R E 0x010000..0x664c020`, `LOAD R 0x665d000..0x42ce3ac`, `LOAD RW …`.
- `aarch64-none-elf-nm -u StardewMAPI-nx.elf` → **0** undefined symbols. 71 `mono_aot_module_*_info` symbols (CoreLib first in `mono_aot_modules.h`); 14,558 `T`/445,674 `t`/… symbols; `MGP_Platform_Create` + 41 `MGP_*` + 19 `MG_*` defined (real mgruntime, not stubs); 1,117 `CSharp_GalaxyfApi_*` stubs defined; `CryptoNative_SslCreate`, `eglGetProcAddress`, `gnu_get_libc_version`, `NetSecurityNative_EnsureGssInitialized` defined by `link_stubs.o`; `SDL_GetClipboardText` resolves to real `libSDL2.a`; `uname` resolves from newlib.
- Staged `romfs/aot_config.ini` = template with `default_assembly = /Stardew Valley.dll`, `file_io_redirect = sdmc:/stardew/logs/launcher.log`, `exit_process_on_end = true` (no overlay existed). RomFS has **no `Content/`**.

---

## 3. NeXium 0.1.0 boot

Harness: `vanilla-e2e\boot_nexium.ps1` — fresh isolated `NEXIUM_DATA_ROOT=vanilla-e2e\nexium-data`, `NEXIUM_DIAG=lite`, `NEXIUM_LOG_LEVEL=debug`, starts `nexium.exe <nro>`, polls the emulator log + `sdmc\stardew\logs\launcher.log`, kills its own PID + any leftover `nexium`, deletes `%APPDATA%\NeXium\NRO\StardewMAPI-nx.nro` before and after. No emulator processes, migrated NRO copies or containers were left behind.

### 3.1 First boot of the real pipeline NRO (`6f5313e4…`)

NeXium loaded the NRO (225 MB, ~4 s from GUI start to `Emulation complete: 3917000000 cycles, 1502 SVCs`). `sdmc\stardew\logs\launcher.log` (3,072 B, excerpt from `launcher-boot1.log`):

```text
--- starting log ---
libnx heap: 0x400000000-0x430000000 (768 MB)
mono heap: 0x430000000-0x460000000 (768 MB)
ICU initialized successfully. Default converter: UTF-8
CLDR version: 47.0.0.0
stardewmapi-nx: registering AOT modules
stardewmapi-nx: mono_jit_init
stardewmapi-nx: Loading assembly /Stardew Valley.dll
stardewmapi-nx: mono_jit_exec
DebugAssertBanner
DebugAssertShortMessage
Unable to get home directory: System.IO.IOException: error
   at System.IO.PersistedFiles.TryGetHomeDirectoryFromPasswd(Byte* , Int32 , String& )
   at System.IO.PersistedFiles.GetHomeDirectory()
   at System.Environment.GetFolderPathCoreWithoutValidation(SpecialFolder )
DebugAssertLongMessage
   at System.Diagnostics.DebugProvider.Fail(String , String )
   at System.Diagnostics.Debug.Fail(String )
   at System.Environment.GetFolderPathCoreWithoutValidation(SpecialFolder )
   at System.Environment.GetFolderPathCore(SpecialFolder , SpecialFolderOption )
   at System.Environment.GetFolderPath(SpecialFolder )
   at StardewValley.Program.GetLocalAppDataFolder(String subfolder, Boolean createIfMissing)
   at StardewValley.Program.WriteLog(LogType logType, String message, Boolean append)
   at StardewValley.Program.handleException(Object sender, UnhandledExceptionEventArgs args)

Process terminated. Assertion failed.
Unhandled Exception:
System.Diagnostics.DebugProvider+DebugAssertException: Unable to get home directory: System.IO.IOException: error
   … (same frames repeated)
```

Emulator log `nexium-boot1.log`: `svcExitProcess - terminating process (x0=0x0 lr=0x1065fc56c)` at 01:47:08.278, `Process exited`, `Emulation complete: 3917000000 cycles, 1502 SVCs`. The eight `OutputDebugString` lines show only the launcher markers (the managed output went to the redirected SD log).

**Interpretation.** Something inside `GameRunner..ctor`/`Game.Run()` threw an unhandled exception (`StardewValley.Program.Main` sets `GameTesterMode = 1`, registers `handleException`, then `new GameRunner()` → `Game.Run()`). `handleException` builds `Game1.errorMessage` and calls `Program.WriteLog` → `Program.GetLocalAppDataFolder` → on Unix (`OSVersion.Platform == 4`) `Environment.GetFolderPath(SpecialFolder.LocalApplicationData)` (value 28) → `PersistedFiles.GetHomeDirectory()` → `TryGetHomeDirectoryFromPasswd` (`getpwuid_r`/`/etc/passwd` absent on Switch) fails → `GetFolderPathCoreWithoutValidation` calls `Debug.Fail("Unable to get home directory: …")`. The mono-nx rel-3 BCL/CoreLib is a **Debug** build, so `Debug.Fail` is active: it printed the assert banner and terminated the process through `Environment.FailFast`, masking the original exception.

### 3.2 Probe to expose the original exception (temp only, not in repo)

To get past the crashing handler without touching the repo, a throwaway copy of the patched managed set (`vanilla-e2e\exp1\`, 14 selected DLLs, temp IL patch `ilpatch`: `StardewValley.Program::WriteLog(LogType,string,bool)` → `ldnull; ret`, SHA-256 `73a906cb…`, 5,389,824 B) was re-run through the unmodified `stage_aot.sh` (assemblies-dir mode; 231,774/232,594 methods, `.text` 96,531,408 B) and `stage_link.sh` with the same hooks (NRO 225,342,844 B, SHA-256 `6de1ecf93ee81ffcc76c86ffc2d3ca1872af93473b616d5ef25775033b21d1e9`) and booted with the same harness (`nexium-exp1.log`). With `WriteLog` returning null, `handleException` returns without touching `GetFolderPath` and Mono prints the real failure (emulator log `OutputDebugString` lines, 01:58:57–01:59:00; the SD `launcher.log` stayed 0 B this run):

```text
[01:58:57.690] OutputDebugString: stardewmapi-nx: Loading assembly /Stardew Valley.dll
[01:58:57.712] OutputDebugString: stardewmapi-nx: mono_jit_exec
[01:59:00.624] OutputDebugString: --- Unhandled exception ---
[01:59:00.626] OutputDebugString: System.ExecutionEngineException: Attempting to JIT compile method 'void StardewValley.GameRunner:.ctor ()' while running in aot-only mode. See https://learn.microsoft.com/xamarin/ios/internals/limitations for more information.
[01:59:00.630] OutputDebugString: Failed to show error applet: 00005D59
[01:59:00.630] OutputDebugString: --- Fatal error ---
[01:59:00.630] OutputDebugString: System.ExecutionEngineException: Attempting to JIT compile method 'void StardewValley.GameRunner:.ctor ()' while running in aot-only mode. …
[01:59:00.630] OutputDebugString: Press + to exit
```

Root cause, from the AOT log (`work/build/aot/logs/Stardew_Valley.log`) — `mono-aot-cross` **skipped** the method when compiling the trimmed `Stardew Valley.dll`:

```text
Unable to compile method 'void StardewValley.GameRunner:.ctor ()' due to: 'Method not found: void Microsoft.Xna.Framework.Game.add_Exiting(System.EventHandler`1<System.EventArgs>)'.
```

All 19 `Unable to compile method` lines in that log are MonoGame API mismatches (the trimmed `MonoGame.Framework.dll` is the mgruntime build, file version **3.8.3.1**; Stardew 1.6.15.24356 was compiled against desktop **3.8.0.1641**, ProductVersion `3.8.0.1641+dd3a5f8f…`):

| Stardew method skipped by `mono-aot-cross` | Missing in mgruntime `MonoGame.Framework.dll` (3.8.3.1) |
| --- | --- |
| `GameRunner::.ctor` | `void Game.add_Exiting(EventHandler<EventArgs>)` |
| `Game1::_update(GameTime)`, `Options::setWindowedOption(int)` | `int GameWindow.GetDisplayIndex()` |
| `TitleMenu::update(GameTime)` | `bool GameWindow.CenterOnDisplay(int)` |
| `FrameworkExtensions::GetElementCount/GetActualWidth/GetActualHeight(Texture2D)` | `int Texture2D.get_ActualWidth()` / `get_ActualHeight()` |
| `FrameworkExtensions::SetContentSize(Texture2D,int,int)` | `void Texture2D.SetImageSize(int,int)` |
| `CueWrapper::get_Volume/set_Volume/get_Pitch/set_Pitch/get_IsPitchBeingControlledByRPC` | `single Cue.get_Volume/set_Volume/get_Pitch/set_Pitch`, `bool Cue.get_IsPitchBeingControlledByRPC()` |
| `Game1::InitializeSounds()` | `ReverbSettings AudioEngine.GetReverbSettings()` |
| `AudioEngineWrapper::GetCategoryIndex(string)` | `int AudioEngine.GetCategoryIndex(string)` |
| `SoundBankWrapper::Exists(string)` | `bool SoundBank.Exists(string)` |
| `AudioCueModificationManager::ApplyCueModification(string)`, `DummySoundBank::GetCue(string)`, `AudioEngineWrapper::GetCategory()` | type `Microsoft.Xna.Framework.Audio.CueDefinition` (also 18 `Could not load signature` lines for `ISoundBank/SoundBankWrapper/DummySoundBank:AddCue/GetCueDefinition` and `AudioCategoryWrapper:.ctor`) |

At runtime, `new GameRunner()` in `Program.Main` therefore found no AOT code for `GameRunner..ctor` and threw `ExecutionEngineException` before the constructor body ran. The extra 24 skipped methods vs. the unpatched spike (47 vs. 23) are these same MonoGame member-resolution failures. This also means the GamePatcher-patched `GameRunner..ctor` (LocalMultiplayer nop) was never reached; the patch itself had no runtime effect yet.

---

## 4. What remains for a real boot (next steps, in order)

1. **Make the mgruntime `MonoGame.Framework.dll` API-compatible with Stardew 1.6.15's MonoGame 3.8.0.1641 surface** (owner: mgruntime / managed MonoGame, outside this task's file scope). Either build the mgruntime Native/DesktopVK backend from a MonoGame 3.8.0.1641-compatible source (or the exact upstream commit matching 3.8.0.1641), or add compatibility members to the mgruntime build: `Game.Exiting` event (`add_Exiting`/`remove_Exiting`), `GameWindow.GetDisplayIndex()`/`CenterOnDisplay(int)`, `Texture2D.ActualWidth`/`ActualHeight`/`SetImageSize(int,int)`, `Cue.Volume`/`Pitch`/`IsPitchBeingControlledByRPC`, public `CueDefinition`, `SoundBank.Exists(string)`, `AudioEngine.GetReverbSettings()`/`GetCategoryIndex(string)` (and the virtual-method/signature cases for `ISoundBank`/`AudioCategoryWrapper`). Success criterion: `Stardew_Valley.log` has no `Unable to compile method … Method not found: Microsoft.Xna.Framework…` lines and `GameRunner..ctor` is among the compiled methods; `GameRunner..ctor` can then execute. (Re-run patch → AOT → link with the same hooks.) Note the mgruntime build also keeps Stardew's trimmed method count lower (46,288 vs. 46,304 in the baseline) because ILLink resolves members against the swapped MonoGame.
2. **Home-directory / `Environment.GetFolderPath` failure in the Debug mono-nx CoreLib.** `PersistedFiles.GetHomeDirectory()` fails on Switch (no `/etc/passwd`; `getpwuid_r` unsupported) and `GetFolderPathCoreWithoutValidation` calls `Debug.Fail`, which aborts because rel-3 CoreLib is Debug. Options: (a) provide `HOME`/`XDG_DATA_HOME` in the launcher environment (`setenv` before `mono_jit_init`; mono-nx `getenv`), (b) switch to a Release mono-nx BCL/runtime (Debug `Debug.Fail` calls compiled out), or (c) add a GamePatcher pass that rewrites `Program.GetLocalAppDataFolder`/`GetAppDataFolder` (and any other `Environment.GetFolderPath` callers) to return `sdmc:/stardew/...` or null so `Program.WriteLog` takes its logged-error path. This also blocks the game's own error reporting until fixed.
3. **Content root.** The launcher `chdir("romfs:/")` and `assembly_dir = /`, so the game looks for `Content` under `romfs:/Content`, which is absent from the RomFS (73 files: 71 DLLs + ICU + config). Stage the prepared `Content/` to `sdmc:/stardew/Content` (already the `stage_package.sh` layout) and make the game read it there: either a GamePatcher pass / launcher path redirect (`Program.StartupPath` / content directory), or embed a minimal content subset in RomFS only for early bring-up. Expect the next failures in ContentManager/XNB/effect loading (`.xnb`, `.mgfxo`, stock effect headers — see `xnb-effects-audit.md` when available) and MonoGame `ContentManager` trimming descriptors (ILLink warning set IL2075/IL2026/IL2070…).
4. **Integrate the link workarounds into the repo** (outside this task's allowed files; `src/native` / `stage_link.sh` / native-stubs are owned elsewhere):
   - Add the method-table linker script + specs wrapper to `src/native/` (or have `stage_link.sh` generate them) and pass `-specs=…/aot-method-tables.specs` unconditionally in the Makefile, or add an equivalent `EXTRA_LDFLAGS` default. Files/hashes are in `vanilla-e2e\work\build\link-extra\` (`aot-method-tables.ld` `6cf9983e…`, `aot-method-tables.specs` `45f3f5a3…`). Keep the `*/aot/obj/*.o(.data.rel.ro…)` filename pattern in sync with `stage_aot`'s object naming. Alternative if a specs wrapper is undesirable: reorder the link so `-T augment.ld` is passed before `switch.ld` (or place tables with `--section-start`), but the specs wrapper is the verified route (binutils 2.45 rejects `INSERT` when the augmenting script follows the main script).
   - Decide how to satisfy the 105 BCL-native undefined symbols: extend the NativeStubs generator (or `stage_link.sh`) with a stub source for AOT-undefined symbols (`CryptoNative_*` 86, `NetSecurityNative_*` 17) or ship the missing .NET native shims (`libSystem.Security.Cryptography.Native.OpenSsl.a`, `libSystem.Net.Security.Native.a`) in the mono-nx SDK; `eglGetProcAddress`/`gnu_get_libc_version` need either a policy change (they are classified real-linked `EGL`/`c` but undefined) or the same stub source. `link_stubs.c` (`9cd7d6f7…`) is the temp template; it is zero-return only and must not be mistaken for a TLS/GSS implementation.
   - `scripts/stage_link.sh` itself needed no hook changes (all hooks used are already forwarded).
5. **CALL26 headroom.** With the method tables moved before `.rodata`, `.text` is 102.30 MiB (107,266,992 B) vs. the ±128 MiB range — about 26 MiB of headroom. The AOT `.data.rel.ro` total is 1.00 MiB; adding mods/LLVM AOT or more BCL modules can exceed the range and would need method tables split/distributed or `--gc-sections` shrinkage (the linker already runs `--gc-sections` via `switch.ld`/specs).
6. **Known runtime blockers from the research reports still apply:** dynamic `XmlSerializer` generation for saves (`System.Xml.Serialization`; pre-generation or GamePatcher rewrite), `Netcode.NetRefTypes` generic/reflection creation, `Expression.Compile`/`Reflection.Emit` remnants (patched paths covered by GamePatcher), the zero-return P/Invoke stubs for Galaxy/Steam/SkiaSharp/TextCopy/Win32 (calls that reach them see NULL/0; the patched passes avoid the startup ones; SkiaSharp screenshot path is patched out), the 47 skipped methods in `Stardew Valley.dll` (23 baseline + 24 MonoGame-API skips; the fixes in items 1–2 should remove the MG skips), Debug mono-nx BCL/runtime size overhead (225 MB NRO: ELF text+rodata ~177 MB + 47 MB RomFS), SMAPI/baked mods (not part of this vanilla run), and the optional `Newtonsoft.Json.dll` companion (absent in 1.6.15; adding it to `<patch>/game/managed` makes `stage_aot` select it as a 15th root unless excluded).
7. **Mod patcher path** was not exercised here (no mods staged); only the no-mod passthrough was validated end-to-end.

---

## 5. Repository changes and temp-only artifacts

Repo changes (only these files; no commit/push; no game files in repo):

| File | Change |
| --- | --- |
| `scripts/stage_patch.sh` | Rewritten to v2 (790 lines, LF, `bash -n` clean): runs `StardewMAPI.Nx.GamePatcher.Cli apply --game-dir <prepare>/game/managed --output-dir <patch>/gamepatcher-output --json <patch>/game-patch-report.json`; overlays patched targets onto `patch/game/managed`; optional `--monogame-dll`/`STARDEWMAPI_NX_MONOGAME_DLL` swap; runs `StardewMAPI.Nx.Patcher.Cli apply` only when mod DLLs exist (now on the game-patched managed set) and merges `overlay/managed`; runs `stardewmapi-nx-native-stubs generate --game-dir <patch>/game/managed --output-dir <patch>/native-stubs` with an auto-generated `native-stubs-policy.json` (+`mgruntime`) when the MonoGame swap is active or `--nativestubs-policy`/`STARDEWMAPI_NX_NATIVESTUBS_POLICY`; discovers all three CLI DLLs from repo Release/Debug bins, `<workdir>/toolchain/...`, or `--*-dll`/env; missing required CLI → exit **3** with build hints; writes `patch.json` (`stardewmapi-nx.patch/2`: all old keys plus `gamePatcherDll`, `nativeStubsDll`, `gamePatchedAssemblyCount`, `gamePatcherReport`, `gamePatcherLog`, `gamePatcherOutputs[]`, `monogame`, `stardewValleyDll`, `monogameDll`, `nativeStubs{dir,cSource,cBytes,cSha256,header*,report*,stubCount,stubLibraryCount,policy,policySource,policySha256,log}`); `--dry-run`/`--clean`/`--dotnet` kept. |
| `scripts/README.md` | Status row, prerequisites, quick-start build lines, the `stage_patch.sh` section (commands, outputs, policy/MonoGame notes, exit codes, validated results), new env-var table rows. |
| `docs/research/vanilla-nro-bringup.md` | This report. |

`scripts/stage_link.sh`, `scripts/stage_aot.sh` and `src/native/` are unchanged — all link enablers (`link_stubs.c`, `aot-method-tables.ld/.specs`, `ilpatch`, `exp1`) exist only under `C:\Users\DreadLord\AppData\Local\Temp\opencode\vanilla-e2e\`.

Temp workdir layout (`vanilla-e2e\`): `inputs\` (frozen libs/CLIs/MonoGame/Vulkan headers), `repo-snapshot\` (frozen `scripts/` + `src/native/` mounted at `/repo`), `work\` (prepare/patch/aot/link outputs + `build\link-extra\`), `exp1\` (write-log probe AOT/link/NRO), `nexium-data\` (isolated data root of the last boot; `sdmc\stardew\logs\launcher.log`), logs listed in §1, `boot_nexium.ps1`, `ildump\`, `ilpatch\`, `gen_link_stubs.py`, `analyze_link.py`, `analyze_link.py`-parsed link logs. Cleanup verified: no `nexium` processes, `%APPDATA%\NeXium\NRO\StardewMAPI-nx.nro` deleted after each run, `docker ps` empty, game install untouched (read-only source).

Verification commands run: `bash -n scripts/stage_patch.sh` and `bash -n scripts/stage_link.sh` (both exit 0); JSON parse of `prepare.json`, `patch.json`, `game-patch-report.json`, `aot-manifest.json`, `link-manifest.json` (all OK); `stage_patch.sh --dry-run` with/without explicit DLLs (exit 0) and the missing-CLI copy test (exit 3); `stage_patch.sh` real run (exit 0); `stage_aot.sh` real run (exit 0); `stage_link.sh` attempts 1/2 failed as documented and attempt 3 exit 0; NeXium boots boot1 and exp1 as documented (harness killed its own emulator).
