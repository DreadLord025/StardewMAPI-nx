# Third-Party Notices

**Project:** StardewMAPI-nx
**Reviewed:** 2026-12-19 (updated 2026-12-21: Release mono-nx SDK v9.0.23 + bundled LLVM 19 AOT compiler)
**Project license:** [MIT](LICENSE) (Copyright © 2026 DreadLord025)

This file summarizes third-party software that is included in, consumed by, or planned for StardewMAPI-nx. It is a good-faith attribution summary, **not legal advice**, and it does not replace the original license texts. Always verify the license of the exact commit, tag, container image, or binary you use — upstream projects can change their licensing or bundle components under other terms.

> **Status notice (2026-12-19):** the host-side tooling is implemented and consumes a small set of NuGet packages and pinned toolchain artifacts (see below); the `Switch-Smapi` submodule is the only third-party code vendored in this repository. Runtime components (Mono, MonoGame DesktopVK, Mesa NVK, SDL2, FAudio) are **not yet linked into any NRO in this repository**. License summaries were checked against upstream license files on 2026-12-19 where available and are marked **to verify** when a pinned revision or license file could not be confirmed.

---

## 1. Included in this repository

### Switch-Smapi submodule (`external/Switch-Smapi`)

| Item | License | Notes |
| --- | --- | --- |
| [Switch-Smapi](https://github.com/DreadLord025/Switch-Smapi) fork code | **MIT** — Copyright (c) 2024 Switch-SMAPI Contributors | Pinned as a git submodule at `external/Switch-Smapi`. Local text: [`external/Switch-Smapi/LICENSE`](external/Switch-Smapi/LICENSE). StardewMAPI-nx consumes it as an embedded plugin, not as an Atmosphere `exefs/subsdk9` bootstrap. |
| Upstream SMAPI 4.5.2 snapshot (`external/Switch-Smapi/upstream/SMAPI`) | **LGPL-3.0** — GNU Lesser General Public License v3.0 | Vendored by Switch-Smapi under `upstream/SMAPI/`. Local text: [`external/Switch-Smapi/upstream/SMAPI/LICENSE.txt`](external/Switch-Smapi/upstream/SMAPI/LICENSE.txt). Upstream: [Pathoschild/SMAPI](https://github.com/Pathoschild/SMAPI). The fork's own MIT license does not replace the LGPL terms of the vendored snapshot. |
| SMAPI public API shim and toolkit assets (`StardewModdingAPI.dll`, `SMAPI.Toolkit.CoreInterfaces.dll`, etc.) | **MIT for fork additions; LGPL-3.0 for upstream SMAPI material** | Built from the fork's `src/compat/` and upstream snapshot. Some bundled components may carry their own licenses; inspect the exact files and headers before redistributing binaries. |
| Harmony (`0Harmony.dll` bundled in the upstream snapshot) | **MIT** (Harmony project) | Upstream: [pardeike/Harmony](https://github.com/pardeike/Harmony/blob/master/LICENSE). Verify the bundled snapshot and any local patches before redistribution. |
| Newtonsoft.Json | **MIT** | Used by the Switch-Smapi managed engine. Upstream: [JamesNK/Newtonsoft.Json](https://github.com/JamesNK/Newtonsoft.Json/blob/master/LICENSE.md). |
| `native/hello/shared/` (copied from [exelix11/mono-nx](https://github.com/exelix11/mono-nx) `native/shared/`, `master` @ `285b277d`) | **MIT** — Copyright (c) 2025 exelix. Local text: [`native/hello/shared/LICENSE`](native/hello/shared/LICENSE). | Mono launcher helpers used by the Phase 2 Mono AOT hello-world NRO (`core.c/h`, `heap.c`, `io_shims.c`, `io_util.c/h`, `dl_shim.h`, `dl_shim_base.h`). See `native/hello/shared/README.md`. |
| `native/hello/shared/third_party/ini/` ([benhoyt/inih](https://github.com/benhoyt/inih)) | **BSD-3-Clause** — Copyright (C) 2009-2020, Ben Hoyt (SPDX header in `ini.h`/`ini.c`). | INI parser dependency of the copied mono-nx launcher helpers. |
| `src/StardewMAPI.Nx.Xnb/LzxDecoder.cs` (derived from libmspack by Stuart Caie / Ali Scissons, as used by MonoGame) | **LGPL-2.1 or MS-PL** (dual-licensed; original header retained in the file) | LZX decompression for the XNB content scanner/reader. |

No Stardew Valley game files, mod binaries, console keys, or Nintendo assets are included in this repository or its submodule. The repository `.gitignore` blocks dumps, keys, and common console file formats.

---

## 2. Consumed / planned third-party components

The following components are consumed by the build toolchain, host tooling or (future) runtime. They are **not vendored in this repository**; NuGet packages are restored at build time and toolchain binaries run inside a pinned container image.

| Component | Role in StardewMAPI-nx | License status | Upstream / license link |
| --- | --- | --- | --- |
| **hacbrewpack** (rlaphoenix/hacBrewPack v3.05 mirror, commit `745b16ecfc9ce055743067d200572204cb2aac6c`) | Homebrew NSP packer used by `scripts/stage_nsp.sh`; built in `scripts/docker/Containerfile.toolchain` or into `<workdir>/toolchain/hacbrewpack` by `scripts/build_hacbrewpack.sh` from the pinned source tarball (SHA-256 verified); not vendored | **GPL-2.0** (verified `LICENSE`; bundles `LICENSES/hactool.LICENSE` and `LICENSES/switch-tools.LICENSE`, ISC; vendored mbedtls) — build tooling only, license texts copied to `/usr/share/doc/hacbrewpack` in the image | https://github.com/rlaphoenix/hacBrewPack |
| **Release mono-nx SDK** (`mono-nx-sdk-linux-x64-release.zip`, **default SDK** in `stardewmapi-nx-toolchain:20260219-rel3-sdk-v9023`) | Mono runtime for libnx (Release `libmonosgen-2.0.a`, `-O3`/`NDEBUG`), Release managed BCL/framework, Release ILLink, LLVM 19-enabled `mono-aot-cross` + `opt` + `llc` + `libc++.so.1` + `libc++abi.so.1`, ICU 77.1 static libs/data; built from source and installed at `/opt/mono-nx-sdk` by `scripts/docker/Containerfile.release-sdk` (`scripts/docker/build_release_sdk_image.sh`); zip SHA-256 `e195962ae57bb8e2f69b272b33805430e3a9b691d1f56948681d1ef60553ca26` (119,094,436 B); **not vendored** in the repository | **dotnet/runtime (Mono) fork: MIT** (upstream `dotnet/runtime` `v9.0.23` `9d2830390d` + libnx port + terrabuilder-nx runtime fixes; sources `DreadLord025/mono-nx` `foundation-proto` @ `1592bdd`, `dotnet_runtime` `libnx-v9.0.23` @ `4ccf7cb0d`; build/validation record `docs/research/mono-sdk-release.md`); **bundled LLVM 19.1.0 tools: Apache-2.0 WITH LLVM-exception** (from Microsoft's `runtime.linux-x64.Microsoft.NETCore.Runtime.Mono.LLVM.{Sdk,Tools}` NuGet packages 19.1.0-alpha.1.26505.5, `dotnet/llvm-project` Mono fork; `libc++`/`libc++abi` under Apache-2.0 WITH LLVM-exception / MIT); **ICU: Unicode-3.0** (built by mono-nx `icu/build_icu.sh`) | https://github.com/dotnet/runtime ; https://llvm.org/ ; https://github.com/unicode-org/icu ; https://github.com/DreadLord025/mono-nx |
| **LLVM-enabled Mono AOT compiler component** (legacy fallback, opt-in `stage_aot.sh --llvm` with the rel-3 Debug SDK only) | `mono-aot-cross` (`LLVM: yes(1900)`), `opt`, `llc` (LLVM 19.1.0), `libc++.so.1`, `libc++abi.so.1` fetched at build time by `scripts/fetch_llvm_aot.sh` from the terrabuilder-nx `toolchain-2026-11-01` bundle (287,313,340 B, SHA-256 `952ef74b0e346e635c10bf58dde64ab66235eeb78ce1dc670d06dfc749802a87`, member `toolchain/aot-compiler`) into `<workdir>/toolchain/llvm-aot-compiler`; **not vendored** in the repository; the bundle's `notices/THIRD_PARTY_NOTICES.md` and `notices/licenses/` are installed next to the tools. The default Release SDK no longer needs this component | **LLVM 19.1.0: Apache-2.0 WITH LLVM-exception** (from the `dotnet/llvm-project` Mono fork, `notices/licenses/LLVM-LICENSE.txt`); **dotnet/runtime (Mono) fork: MIT** (`JohnUzoka/dotnet_runtime` `terrabuilder-nx` @ `7f043851…`, `notices/licenses/dotnet-runtime-LICENSE.txt`). The terrabuilder-nx repository itself has no LICENSE; the component is used as an external build tool (not linked into the NRO; only LLVM-compiled AOT code generated by it is linked). Clean-room from-source build recipe: `docs/research/mono-llvm-aot.md` §3B | https://github.com/JohnUzoka/terrabuilder-nx/releases/tag/toolchain-2026-11-01 ; https://llvm.org/ ; https://github.com/dotnet/runtime |
| **hactool** (SciresM) | NCA/PFS0 verification in `scripts/stage_nsp.sh`; the pinned devkitA64 toolchain image provides hactool 1.4.0 at `/opt/devkitpro/tools/bin/hactool` (not vendored; always invoked with `--disablekeywarns`) | ISC-style permissive (verify upstream license file at the pinned devkitPro image/release) | https://github.com/SciresM/hactool |
| **switch-tools** (`elf2nso`, `npdmtool`, `nacptool`, `elf2nro`) | devkitPro toolchain utilities used by `scripts/stage_link.sh` and `scripts/stage_nsp.sh` (provided by the pinned devkitA64 image; not vendored) | ISC (see hacBrewPack's `LICENSES/switch-tools.LICENSE`) | https://github.com/switchbrew/switch-tools |
| **mono-nx** (exelix11 / DreadLord025 fork) | Mono runtime port for Switch homebrew; AOT compilation base. Default Release SDK: `DreadLord025/mono-nx` `foundation-proto` @ `1592bdd` + `dotnet_runtime` `libnx-v9.0.23` @ `4ccf7cb0d` (tag `sdk-release-v9023`). Legacy base image: upstream SDK release `rel-3` (SHA-256 verified in `scripts/common.sh`) | **MIT** (verified) | https://github.com/exelix11/mono-nx · https://github.com/exelix11/mono-nx/blob/master/LICENSE |
| **mono-nx LLVM helpers fork** (pixelomer) | Candidate fork adding LLVM AOT helpers; builds on exelix11/mono-nx (not selected for the baseline) | **MIT** (repository license and README checked) — exact fork/pin **to verify** when selected | https://github.com/pixelomer/mono-nx |
| **Mono / .NET runtime** (`dotnet/runtime`, plus mono-nx forks) | Managed runtime, base class libraries, Mono AOT compiler. Default SDK base: upstream `v9.0.23` (`9d2830390d`, final .NET 9 servicing) merged into the libnx port `libnx-v9.0.23` (`4ccf7cb0d`) | **MIT** for upstream `dotnet/runtime` (fork commits from exelix11/mono-nx and JohnUzoka/dotnet_runtime under the same MIT license) | https://github.com/dotnet/runtime/blob/main/LICENSE.TXT |
| **MonoGame** (DesktopVK backend) | Game framework; DesktopVK provides the Vulkan + SDL2 + FAudio backend. **Used by `native/mgruntime/`**: MonoGame `v3.8.6.1` source (tarball SHA-256 pinned in `build.sh`) → `libmgruntime.a` + managed `MonoGame.Framework.dll`; `dotnet-mgfxc` 3.8.6.1 (Effect Compiler, MS-PL) for Vulkan-profile `.mgfxo` headers | **Microsoft Public License (Ms-PL)** (verified for upstream `LICENSE.txt`); some bundled third-party components use other licenses | https://github.com/MonoGame/MonoGame · https://github.com/MonoGame/MonoGame/blob/develop/LICENSE.txt |
| **Mesa / NVK** | Open-source Vulkan driver stack (`libvulkan.a`, `VK_NN_vi_surface` WSI) for Switch homebrew | **Mesa core: MIT and other permissive licenses**; per-file headers and `docs/license.rst` govern. Exact Switch fork/pin **to verify** | https://www.mesa3d.org/ · https://gitlab.freedesktop.org/mesa/mesa · https://gitlab.freedesktop.org/mesa/mesa/-/blob/main/docs/license.rst |
| **SDL2** | Window, input, and platform layer used by the DesktopVK backend. `native/mgruntime/` builds devkitPro/SDL (`switch-sdl-2.28`, SDL 2.28.5, commit `0738d3c9…`) with the repository's Vulkan WSI patch (`native/mgruntime/patches/sdl2-vulkan.patch`: `SDL_WINDOW_VULKAN`, `SDL_Vulkan_CreateSurface` → `vkCreateViSurfaceNN`, `SDL_SWITCH_VULKAN_ONLY`) into static `libSDL2.a` | **zlib** (verified) | https://github.com/libsdl-org/SDL · https://github.com/devkitPro/SDL · https://github.com/libsdl-org/SDL/blob/SDL2/LICENSE.txt |
| **FAudio** | Audio backend used by MonoGame DesktopVK; built statically for devkitA64 in `native/mgruntime/` (`libFAudio.a`, commit `8a87fdc9…`, SDL2 audio backend) | **zlib** (verified) | https://github.com/FNA-XNA/FAudio · https://github.com/FNA-XNA/FAudio/blob/master/LICENSE |
| **libnx** | Switch homebrew library: launcher, input, filesystem, services (4.12.0 in the pinned image) | **ISC** (verified) | https://github.com/switchbrew/libnx · https://github.com/switchbrew/libnx/blob/master/LICENSE.md |
| **devkitPro / devkitA64 toolchain** | Cross-compilation toolchain (GCC, binutils, newlib, switch-tools, portlibs: SDL2, openal-soft, switch-mesa, freetype, expat, zlib, zstd, libdrm_nouveau) run inside Docker or WSL2; **not distributed by this repository** — verify the pinned image and packages | Multiple open-source licenses | https://devkitpro.org/ |
| **Harmony** | Harmony patch library used by SMAPI / mods (`Lib.Harmony.Ref` 2.3.3 in tests; `Lib.Harmony` 2.3.3 NuGet package in the host-side offline transpiler worker `src/StardewMAPI.Nx.TranspilerHost`, MIT — runs on the builder only and is not redistributed inside the NRO) | **MIT** (verified) | https://github.com/pardeike/Harmony · https://github.com/pardeike/Harmony/blob/master/LICENSE |
| **Vulkan-Headers** (Khronos Group) | Vulkan C headers incl. `vulkan_vi.h` (`VK_NN_vi_surface`), downloaded at pinned `v1.3.296` (SHA-256 verified) into a git-ignored `.cache/` by `native/vk-smoke/build.sh`, and pinned to MonoGame's submodule commit `eaa319da…` for `native/mgruntime/`; not vendored | **Apache-2.0** | https://github.com/KhronosGroup/Vulkan-Headers · https://github.com/KhronosGroup/Vulkan-Headers/blob/main/LICENSE.md |
| **volk** | Vulkan meta-loader (used by MonoGame DesktopVK; bypassed on Switch in favour of direct prototypes because its globals collide with turbo's dispatch object), pinned `3a8068a5…` in `native/mgruntime/build.sh`; not vendored | **MIT** | https://github.com/zeux/volk · https://github.com/zeux/volk/blob/master/LICENSE.md |
| **VulkanMemoryAllocator (VMA)** | Vulkan memory allocator used by MonoGame DesktopVK, pinned `0e89587d…` by `native/mgruntime/build.sh`; not vendored | **MIT** | https://github.com/GPUOpen-LibrariesAndSDKs/VulkanMemoryAllocator · https://github.com/GPUOpen-LibrariesAndSDKs/VulkanMemoryAllocator/blob/master/LICENSE.txt |
| **stb** (`stb_image.h`, `stb_image_write.h`) | Image load/write headers used by MonoGame desktop platforms, pinned `f58f558c…` by `native/mgruntime/build.sh`; not vendored | **MIT / public domain** | https://github.com/nothings/stb · https://github.com/nothings/stb/blob/master/LICENSE |
| **StbImageSharp / StbImageWriteSharp** | Managed image libraries referenced by `MonoGame.Framework.Native.csproj` (build-time packages, pinned `0ec6394b…` / `c14f96af…`); not vendored | **MIT** | https://github.com/StbSharp/StbImageSharp · https://github.com/StbSharp/StbImageWriteSharp |
| **Mono.Cecil** | IL reader/writer for static analysis and offline Harmony IL rewriting (NuGet 0.11.6) | **MIT** (verified) | https://github.com/jbevain/cecil · https://github.com/jbevain/cecil/blob/master/LICENSE.txt |
| **Newtonsoft.Json** | JSON parsing/serialization in Switch-Smapi tooling | **MIT** (verified) | https://github.com/JamesNK/Newtonsoft.Json · https://github.com/JamesNK/Newtonsoft.Json/blob/master/LICENSE.md |
| **.NET SDKs** | Host SDKs used to build the C# CLI/libraries (.NET 11.0.101) and ILLink inside the toolchain image (.NET 9.0.102) | **MIT** for the upstream SDK/runtime; packaged components may carry other licenses — verify before redistribution | https://github.com/dotnet/runtime/blob/main/LICENSE.TXT |
| **xUnit** (`xunit` 2.9.3, `xunit.runner.visualstudio` 3.1.5) | Test framework for Core/Analyzer/Packaging/SwitchAssets tests | **Apache-2.0** | https://github.com/xunit/xunit · https://github.com/xunit/xunit/blob/main/license.txt |
| **NUnit** (`NUnit` 4.4.0, `NUnit3TestAdapter` 6.0.1) | Test framework for Patcher tests | **MIT** | https://github.com/nunit/nunit · https://github.com/nunit/nunit/blob/master/LICENSE.txt |
| **Microsoft.NET.Test.Sdk** (18.13.0 / 17.13.0) | Test host for xUnit/NUnit projects | **MIT** | https://github.com/microsoft/vstest · https://github.com/microsoft/vstest/blob/main/LICENSE.txt |
| **NeXium** | Open-source Nintendo Switch emulator used only as the local test loop for homebrew NROs (not redistributed, not linked) | **MIT** (verified `LICENSE` in the release folder); bundles FFmpeg 9.0.1 under **LGPL-2.1-or-later** as a separate program | https://github.com/nexium-emu/nexium |
| **terrabuilder-nx** | Reference / prior art for a Mono AOT Switch homebrew build pipeline; its 7 `dotnet_runtime` runtime-fix commits (`terrabuilder-nx` @ `7f043851…`, plus `mono-coop-managed-allocator.patch` and `mono-aot-alc-resolve.patch`) are cherry-picked into our MIT-licensed `dotnet_runtime` fork; the rest is **not vendored** — architecture and ideas only, no other files copied | **No root `LICENSE` file** (upstream contains `licenses/` and `THIRD_PARTY_NOTICES.md`; the cherry-picked commits are by John Uzoka in a fork of the MIT-licensed dotnet/runtime and are distributed under that license) | https://github.com/JohnUzoka/terrabuilder-nx |

### Switch-specific NVK/Mesa integration forks (candidates, not selected)

The Mesa/NVK Switch port is not yet pinned into the repository. Candidate public projects reviewed during research include:

| Project | License status |
| --- | --- |
| [PalindromicBreadLoaf/nxvk](https://github.com/PalindromicBreadLoaf/nxvk) | **To verify** at the pinned commit (no SPDX license detected from repository metadata during review; inspect the Mesa fork's `LICENSE` / `licenses/` and file headers). |
| [danfromtico/mesa-switch](https://github.com/danfromtico/mesa-switch) | **To verify** at the pinned commit (no SPDX license detected from repository metadata during review; inspect `LICENSE` / file headers and any bundled components). Provides the `VK_NN_vi_surface` WSI (Mesa 26.3.1) studied in `docs/research/monogame-vulkan.md`. |
| [jhuz0/nvk-switch](https://github.com/jhuz0/nvk-switch) | Packaging scripts: **MIT**; `NOTICE.md` states the bundled archive builds Mesa/NVK under MIT and other permissive licenses; exact upstream revisions and attribution requirements **to verify** before use. |
| [kkozhelin/turbo-switch-vulkan](https://github.com/kkozhelin/turbo-switch-vulkan) | **MIT** (verified `LICENSE`, Copyright (c) 2026 kkozhelin); bundles its own `THIRD_PARTY_NOTICES.md` for the Mesa/NVK build — review it before redistributing `libvulkan.a`. **Used by `native/vk-smoke/` and `native/mgruntime/`**: `build.sh` downloads the pinned `v2.0` release (`turbo-switch-vulkan-v2.0-standard.zip`, SHA-256 verified) into a git-ignored `.cache/` and links `lib/libvulkan.a` (Mesa 26.2.3 NVK); the archive is not committed to this repository. |

If any of these projects is adopted, carry its `NOTICE`/license files into binary distributions and review any additional restrictions (for example, copyleft terms on build tooling or bundled components).

---

## 3. User-supplied content and excluded proprietary software

| Item | Status / responsibility |
| --- | --- |
| **Stardew Valley desktop game** | Proprietary; **not included**. The user must supply their own legally obtained copy of desktop Stardew Valley `1.6.15.x`. Nothing in the MIT license grants rights to the game or its assets. |
| **SMAPI mods** | **Not included.** Mods are supplied by the user and remain under their authors' licenses; users are responsible for complying with each mod's terms. |
| **Optional Switch-specific assets** | **Not included.** Controller glyphs or presentation assets may be overlaid only from the user's own dump, subject to applicable law and terms; do not commit or redistribute them with this project. |
| **Official Switch game title, Sickhead BRUTE, NintendoSDK, console keys** | **Not used and not distributed.** StardewMAPI-nx targets a homebrew NRO built from the desktop game and open components; it does not patch, inject into, or load mods into the official Switch title. |

---

## 4. Before distributing built binaries

If you publish an NRO, SD-card payload, container image, or other binary artifact produced with StardewMAPI-nx:

1. Include the StardewMAPI-nx `LICENSE` and this `THIRD_PARTY_NOTICES.md`.
2. Include the license texts and notices for every third-party component actually linked or bundled (Mono runtime, MonoGame, Mesa/NVK, SDL2, FAudio, libnx, Harmony, Mono.Cecil, and others).
3. For the SMAPI snapshot under **LGPL-3.0**, review and satisfy the applicable notice, license-text, source-availability, and relinking requirements. Consult qualified counsel if you are unsure.
4. For **Ms-PL** (MonoGame), retain the required notices and license text and comply with its terms.
5. For **MIT, zlib, and ISC** components, preserve copyright and permission notices and do not misrepresent the origin of the software.
6. Do **not** bundle Stardew Valley game files, mod files you lack rights to redistribute, console keys, or Switch dumps.
7. Pin and record exact upstream revisions so the notices can be reproduced later.

Where this summary and an upstream license disagree, the upstream license controls.
