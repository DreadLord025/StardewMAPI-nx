[English](README.md) | [Русский](README.ru.md) | [Українська](README.uk.md) | **中文**

<div align="center">

# StardewMAPI-nx

**一个离线构建器：把你自有的桌面版 Stardew Valley 1.6.15.x 与 SMAPI 模组构造成 Nintendo Switch 自制程序 NSP/NRO —— Mono AOT、MonoGame Vulkan/NVK、mono-nx。**

[![Status](https://img.shields.io/badge/status-early%20preview-F59E0B?style=for-the-badge)](#status)
[![License](https://img.shields.io/badge/license-MIT-22C55E?style=for-the-badge)](LICENSE)
[![Host](https://img.shields.io/badge/host-Windows%20%7C%20Linux-3B82F6?style=for-the-badge)](#quick-start)
[![Target](https://img.shields.io/badge/target-Switch%20homebrew-E11D48?style=for-the-badge)](#how-it-works)
[![.NET](https://img.shields.io/badge/.NET-11-7C3AED?style=for-the-badge)](#quick-start)
[![Toolchain](https://img.shields.io/badge/toolchain-Docker%20%7C%20WSL2-0EA5E9?style=for-the-badge)](#quick-start)

</div>

StardewMAPI-nx 从你自有的桌面版 Stardew Valley 与 SMAPI 模组构建出包含游戏与模组的自包含 Switch 自制程序应用，在保留游戏原生性能（完整 Mono AOT，无 JIT 或解释器）的同时加入 SMAPI 模组支持。这是一个供个人使用的独立研究/自制程序项目：不分发也不提交任何游戏文件、模组二进制文件或主机密钥，且不会向官方 eShop 游戏加载任何内容。

---

<a id="roadmap"></a><a id="status"></a>

## 状态

### 已可用 / 已实现

- **主机端流水线与工具：** `stardewmapi-nx` CLI（`prepare → patch → bake → aot → link → package`，可选 `nsp` 阶段）、带预检与按状态着色实时日志的 WPF GUI（`StardewMAPI.nx.Builder`）。
- **纯 SMAPI 的 NSP：** RomFS 内嵌 `Content`、`Mods` 与 `smapi-internal`，官方 Switch 图标，content-root + `TitleContainer` devoptab 修复；SMAPI 4.5.2 no-JIT、烘焙 API 代理、离线 Harmony 计划、托管 PNG 模组内容解码器；若没有模组修改资源，返回标题界面时跳过资源传播。
- **硬件上的模组：** `NPCMapLocations 3.5.2` 可在 Switch 硬件上加载，其地图标记/PNG 解码均正常工作。
- **运行时：** 音频（XACT/FAudio）、显示 Design C（720p 默认输出，可选 Full HD）、振动（SDL2 HID）、`logs/launcher/` 下按次运行带日期的启动器日志。
- **存档：** 生成的强类型 JSON 内部存档格式（`--json-saves`，`SJ01` + zlib；旧 XML/zlib 存档仍可读取，`SaveGameInfo` 保持 XML）以及官方 NAND 存档只读导入；Switch V2 硬件验证：首次读取 15 秒 / 重新读取 10.5 秒，保存约 0.7 秒（LLVM + 去重构建，Release SDK）；修复宠物/角色缓存显示名与 JSON 读取器；可选旧版 zlib 写入器（`--zlib-saves`）。
- **AOT/构建选项：** 默认工具链为 mono-nx Release SDK v9.0.23（`sdk-release-v9023`，内置 LLVM 19.1）；完整游戏 LLVM AOT（`--llvm`）+ Mono AOT 去重（`--aot-dedup`）的 SMAPI 构建已在 Switch V2 验证（AOT `.text` −41%，NRO 144.7 MB 对比 202.1 MB，CALL26 余量 62.5 MiB；农场植被场景配合 `NPCMapLocations` 稳定 60 FPS，观测范围 38.9–67.9）；兼容层 `Texture2D.CopyFromTexture` 修复；通过 SaltyNX `NxFpsSharedBlock` 的 FPS 计数器已用 HorizonOC Status Monitor 验证。
- **基础分支已发布：** `DreadLord025/mono-nx`（`master`，发布 `sdk-release-v9023` 与 `sdk-release-net10`）与 `DreadLord025/dotnet_runtime`（`libnx`、`libnx-v9.0.23`、`libnx-net10`）；见[分支与致谢](#forks)。
- **测试循环：** Windows 上的 NeXium 0.1.0 用于快速 NRO 启动，Switch V2（Mariko，HOS 23.6.0，UltraNX 3.1 R4）用于硬件验证。
- **Switch 手柄图标：** 桌面版 `LooseSprites/ControllerMaps*.xnb` 已包含 Switch 图标带；GamePatcher `switch-controller-glyphs` 重映射 A/B 标签以及 `TooManyFarmsMenu` 直接绘制的图标，`StardewMAPI.Nx.SwitchAssets.Cli glyphs ...` 生成本地 `--user-content` 覆盖层（绝不提交），同时适用于 SD payload 与 NSP 构建。

### 进行中 / 计划中

- **读档时间与 CPU 优化：** JSON 读取器分配优化与在核心 1–2 上并行解析 `locations`（`STARDEWMAPI_JSON_WORKERS=0..8`）已合入；MonoGame/mgruntime 帧热路径优化（描述符/统一变量/绑定缓存、映射缓冲区批量刷新、共享 quad 索引缓冲、矩阵变更保护）以及可选 `fps-profile` / `MGRUNTIME_PROFILE=1` 计数器已合入（主机/NeXium 验证，硬件 A/B 待测）；`save-timing` 子阶段显示剩余读档主要耗在 `load.newgame.addlocations` 与 `load.locations.characters`；多核/读档阶段与热路径研究仍在继续。
- **基础：** .NET 10 LTS（`sdk-release-net10` / `libnx-net10`）仅完成 hello 验证，仍待完整游戏/SMAPI 构建与硬件验证；Release v9.0.23 SDK 是默认工具链。
- **模组：** 更大的模组集合（40–100 个代码模组）、transpiler 与动态 Harmony。
- **打磨：** GUI 打磨、系统屏幕键盘（OSK）、底座/VI 缩放、最终 NSP/模组重建、发布。

---

<a id="how-it-works"></a>

## 工作原理

1. **流水线（`prepare → patch → bake → aot → link → package/nsp`）：** 所有阶段均离线运行；`aot`、`link` 与 `nsp` 使用固定版本的 Docker 工具链镜像。
2. **离线 SMAPI：** 烘焙的无 JIT SMAPI 4.5.2 构建，加上分析器兼容性门禁、离线 Harmony 修补（特性 prefix/postfix/finalizer）、生成的 `GetApi<T>` 代理以及单一的 `BakedMods.dll` 引导；无运行时 JIT 或动态代码。尚不支持 transpiler 与动态 Harmony。
3. **运行时栈：** mono-nx Mono AOT（无解释器）、MonoGame DesktopVK + Mesa NVK（Vulkan）、SDL2 + FAudio 以及原生 libnx 启动器。托管 PNG 模组内容由 `StardewMAPI.Nx.ModContent` 解码，而不再使用 SkiaSharp。
4. **NSP RomFS：** 内嵌 `Content`、`Mods` 与 `smapi-internal`；启动器仅将 `ContentHashes.json`（以及模组数据）镜像到 SD，并设置 `STARDEWMAPI_NX_CONTENT_ROOT=romfs:/Content`。
5. **SD 布局：** 所有运行时数据都位于 `sdmc:/switch/StardewMAPI-nx/` 下——`home/`（存档、配置、`ErrorLogs`）、`logs/launcher/`、`home/.cache`（`TMPDIR`）、`Content/ContentHashes.json`、`Mods/`、`smapi-internal/`；一次性暂存目录 `tmp/`、`official-save-data/`、`saves-import/` 按需创建，并在启动存档导入后删除（仅当 `saves-import/` 导入失败或含有未识别文件时保留）——与 `sdmc:/switch/StardewMAPI-nx.nro` 并列。旧的 `sdmc:/stardew/` 数据不做迁移。
6. **存档：** 启动时从 NAND 以只读方式导入官方 Switch 存档（必要时解压 zlib）；游戏以生成的强类型 JSON（`SJ01` + zlib，`--json-saves`）写入主存档，并仍能读取旧 XML/zlib 存档；两者都使用 `home/.config/StardewValley/Saves`。
7. **构建均为纯 SMAPI：** 不存在原版构建路径。一个镜像包含烘焙好的模组集合；更改模组意味着重新构建。
8. **输出：** 带 `--nsp` 时为 `<out>/StardewMAPI-nx-<version>.nsp`，否则为 `<out>/sdcard/`（NRO + `/switch/StardewMAPI-nx/` 负载）、`build-manifest.json`，以及 `<workdir>/logs/` 下的各阶段日志。
9. **硬件要求：** 已破解的 Switch（带签名补丁的 CFW，例如 UltraNX/sys-patch）、用于安装的 DBI 或 MTP（`tools/mtp-tool`）、你自己的游戏/模组输入，以及用户提供的 `prod.keys`（永不存入仓库）。
10. **模组预期：** 无运行时代码生成的静态 SMAPI 模组；分析器门禁会标记不支持的 API/模式，而更改模组集合或游戏版本都需要重新构建。

---

<a id="quick-start"></a>

## 快速开始

**要求：** Windows 或 Linux 主机；.NET 11 SDK（`11.0.101`）；Docker（默认工具链镜像 `stardewmapi-nx-toolchain:20260219-rel3-sdk-v9023`，mono-nx Release SDK v9.0.23 + LLVM 19.1）；带子模块的 Git（`--recurse-submodules`）；桌面版 Stardew Valley 1.6.15.x；你的模组；仅 NSP 需要的 `prod.keys`。

```bash
# Build the default toolchain image once (base image is built when missing)
bash scripts/docker/build_release_sdk_image.sh

# Build a modded NSP (or omit --nsp/--keys for the SD NRO package)
dotnet run --project src/StardewMAPI.Nx.Cli -- build \
  --game-dir "/path/to/Stardew Valley" \
  --mods-dir "/path/to/Mods" \
  --workdir "$HOME/.cache/stardewmapi-nx" \
  --out-dir "$HOME/.cache/stardewmapi-nx/out" \
  --json-saves --nsp --keys "/path/to/prod.keys"
```

- `stardewmapi-nx doctor` 检查主机、工具链镜像、脚本、子模块与 NSP 输入；`build --dry-run` 在不构建的情况下打印阶段计划。
- GUI（Windows）：`dotnet build src\StardewMAPI.Nx.Gui\StardewMAPI.Nx.Gui.csproj -c Release`，然后从 `src\StardewMAPI.Nx.Gui\bin\Release\net11.0-windows\` 运行 `StardewMAPI.nx.Builder.exe`。
- `--json-saves` 在修补前从游戏 + 模组生成 `SaveSerialization.dll`（快速 `SJ01` 存档；旧存档仍可读取）。脚本级可在 `scripts/stage_aot.sh` 中加入 `--llvm` 和/或 `--aot-dedup` 以使用已验证的 LLVM + 去重 AOT 构建（LLVM 19.1 内置于 Release SDK；`scripts/fetch_llvm_aot.sh` 仅用于旧版 Debug SDK）。通过 CLI，`--aot-mode optimized` 会把这两个参数传给 `stage_aot.sh`（默认 `--aot-mode fast` 使用标准 Mono AOT）；GUI 中对应 **AOT mode: Fast / Optimized** 选项。
- 部署：在 CFW 主机上用 DBI（MTP）安装 `.nsp`，或将 `sdcard/`（`switch/StardewMAPI-nx.nro` + `switch/StardewMAPI-nx/`）复制到 SD 卡，并在全内存/标题接管模式下从 hbmenu 启动 NRO。运行时日志写入 `/switch/StardewMAPI-nx/logs/launcher/` 下。
- 完整选项参考：[`docs/research/cli-build-pipeline.md`](docs/research/cli-build-pipeline.md) 与 [`scripts/README.md`](scripts/README.md)。

---

<a id="versions"></a>

## 版本

| 组件 | 版本 |
| --- | --- |
| 桌面游戏 / Switch 存档格式 | Stardew Valley `1.6.15.24356`（桌面版）/ `1.6.15.13`（官方 Switch 存档：`0100E65002BB8000`，Japan `01009DF004CBC000`） |
| SMAPI | `4.5.2`（Switch-Smapi no-JIT 分支，固定 `562add0`） |
| 主机 / 构建 SDK | .NET SDK `11.0.101`（主机 + CLI）、.NET `9.0.102`（工具链镜像内的 ILLink） |
| 游戏运行时 | .NET 9 BCL、经 mono-nx Release SDK `sdk-release-v9023` 的 Mono `9.0.23.0`（`DreadLord025/mono-nx` @ `31c37ea`，运行时 `DreadLord025/dotnet_runtime` `libnx-v9.0.23` @ `4ccf7cb0d`） |
| .NET 10 LTS SDK（预览） | `sdk-release-net10`（`mono-nx-sdk-net10-linux-x64-release.tar.gz`），运行时 `libnx-net10` @ `3d5179750` —— 仅通过 hello 验证 |
| LLVM AOT | LLVM `19.1.0`（内置于 `sdk-release-v9023`，`mono-aot-cross` LLVM 后端） |
| MonoGame | 兼容程序集 `3.8.3.1`（由源码 `3.8.6.1` 构建，旧版 `3.8.0.1641` API 表面） |
| 图形 / 音频 | SDL2 `2.28.5`（devkitPro 分支，Vulkan WSI 补丁）、FAudio（SDL2 后端，静态）、Mesa NVK `26.2.3`（`turbo-switch-vulkan` v2.0，`VK_NN_vi_surface`） |
| Switch 工具链 | libnx `4.12.0`、devkitA64 GCC `15.2.0`（`devkitpro/devkita64:20260219`）、hactool `1.4.0` |
| NSP 打包 | hacBrewPack `3.05`（hacbrewpack） |
| 测试模组 | `NPCMapLocations 3.5.2` |

---

<a id="credits"></a><a id="forks"></a>

## 分支与致谢

我们对 Mono 运行时基础的改进以保留上游历史与署名的分支形式发布：

- [`DreadLord025/mono-nx`](https://github.com/DreadLord025/mono-nx) —— [exelix11/mono-nx](https://github.com/exelix11/mono-nx) 的分支，唯一分支 `master` @ `31c37ea`；发布 `sdk-release-v9023`（.NET 9.0.23 Release + LLVM）与 `sdk-release-net10`（.NET 10 LTS，仅 hello 验证）。
- [`DreadLord025/dotnet_runtime`](https://github.com/DreadLord025/dotnet_runtime) —— [exelix11/dotnet_runtime](https://github.com/exelix11/dotnet_runtime) 的分支，默认分支 `libnx` @ `4c1e33df9f`（上游 + `FORK_NOTES.md`）、`libnx-v9.0.23` @ `4ccf7cb0d`、`libnx-net10` @ `3d5179750`。

`mono-nx` 分支包含受限堆拆分、无缓冲/带日期的文件日志、`file_io_redirect` 模板、INI 修复、`Debug|Release` 构建以及 `patches/runtime/`；`dotnet_runtime` 提供 fork README + `FORK_NOTES.md`，并包含经过验证的 .NET 9.0.23 分支与 .NET 10 LTS 移植。

感谢 **exelix11**（mono-nx、dotnet_runtime 的 libnx 移植）、**JohnUzoka**（terrabuilder-nx）、**pixelomer**、**zxkzxx**、**dotnet/Mono**、**MonoGame**、**devkitPro/libnx**、**SDL2/FAudio**、**Mesa/NVK**、**hacBrewPack**，以及所有 Stardew Valley、SMAPI、Harmony 与自制程序贡献者。完整致谢与上游链接：[`docs/FORKS.md`](docs/FORKS.md)；第三方许可证：[`THIRD_PARTY_NOTICES.md`](THIRD_PARTY_NOTICES.md)。

---

<a id="docs"></a>

## 文档

- [架构](docs/ARCHITECTURE.md) —— 组件、流水线、运行时栈、约束。
- [分支与上游项目](docs/FORKS.md) —— 已发布的分支、改动内容、致谢。
- [第三方声明](THIRD_PARTY_NOTICES.md) —— 许可证与上游链接。
- [构建脚本 README](scripts/README.md) —— 每个阶段脚本、选项、清单与退出码。
- [WPF GUI README](src/StardewMAPI.Nx.Gui/README.md) —— 构建器表单、预检项、运行器与设置。
- 研究笔记（`docs/research/`）：
  - **流水线与构建：** [`cli-build-pipeline.md`](docs/research/cli-build-pipeline.md) · [`toolchain-layout.md`](docs/research/toolchain-layout.md) · [`mono-nx.md`](docs/research/mono-nx.md) · [`mono-sdk-release.md`](docs/research/mono-sdk-release.md) · [`mono-dotnet10-port.md`](docs/research/mono-dotnet10-port.md) · [`mono-llvm-aot.md`](docs/research/mono-llvm-aot.md) · [`aot-size-budget.md`](docs/research/aot-size-budget.md) · [`native-launcher.md`](docs/research/native-launcher.md)
  - **模组与 SMAPI：** [`smapi-nojit-implementation.md`](docs/research/smapi-nojit-implementation.md) · [`mod-bake-stage.md`](docs/research/mod-bake-stage.md) · [`baked-mod-catalog.md`](docs/research/baked-mod-catalog.md) · [`mod-content-images.md`](docs/research/mod-content-images.md) · [`mods-link-budget.md`](docs/research/mods-link-budget.md) · [`transpiler-harmony.md`](docs/research/transpiler-harmony.md) · [`analyzer-gates.md`](docs/research/analyzer-gates.md) · [`smapi-aot-propagatetexture.md`](docs/research/smapi-aot-propagatetexture.md) · [`return-to-title-freeze.md`](docs/research/return-to-title-freeze.md)
  - **NSP、存档与硬件：** [`nsp-packaging.md`](docs/research/nsp-packaging.md) · [`nsp-implementation.md`](docs/research/nsp-implementation.md) · [`nsp-romfs-stream-fix.md`](docs/research/nsp-romfs-stream-fix.md) · [`nsp-size-comparison.md`](docs/research/nsp-size-comparison.md) · [`switch-save-compat.md`](docs/research/switch-save-compat.md) · [`xml-save-crash.md`](docs/research/xml-save-crash.md) · [`xml-load-crash.md`](docs/research/xml-load-crash.md) · [`zlib-saves.md`](docs/research/zlib-saves.md) · [`save-load-performance.md`](docs/research/save-load-performance.md) · [`save-format-design.md`](docs/research/save-format-design.md) · [`save-format-implementation.md`](docs/research/save-format-implementation.md) · [`multicore-parallelism.md`](docs/research/multicore-parallelism.md) · [`fps-hotpaths.md`](docs/research/fps-hotpaths.md) В· [`fps-hotpaths-phase2.md`](docs/research/fps-hotpaths-phase2.md) · [`fps-counter.md`](docs/research/fps-counter.md) · [`hw-defect-audio.md`](docs/research/hw-defect-audio.md) · [`hw-defect-ui-scaling.md`](docs/research/hw-defect-ui-scaling.md) · [`hw-defect-rumble.md`](docs/research/hw-defect-rumble.md) · [`switch-glyphs-overlay.md`](docs/research/switch-glyphs-overlay.md) · [`switch-osk.md`](docs/research/switch-osk.md) · [`asset-load-perf.md`](docs/research/asset-load-perf.md) · [`docked-display.md`](docs/research/docked-display.md) · [`harmony-llvm-modscale.md`](docs/research/harmony-llvm-modscale.md)
- [初始计划与启动调试日志](docs/plans/2026-12-19-initial-plan.md) —— 原始清单与硬件日志。

---

<a id="license"></a>

## 许可证与法律

- **项目许可证：** [MIT](LICENSE)（Copyright © 2026 DreadLord025）。第三方组件保留各自许可证——见 [`THIRD_PARTY_NOTICES.md`](THIRD_PARTY_NOTICES.md) 与 [`docs/FORKS.md`](docs/FORKS.md)。
- **不含专有材料：** 本仓库及其发布物不包含 Stardew Valley 游戏文件/资源、模组二进制文件、Nintendo SDK、Sickhead BRUTE、主机密钥（`prod.keys`/`title.keys`）、固件或转储。你必须拥有该游戏并自行提供输入与密钥（密钥以只读方式使用，永不存入仓库）。
- **仅限自制程序：** 未签名 NSP 需要带签名补丁的已启用 CFW/自制程序的主机（测试基线：UltraNX 3.1 R4 / sys-patch）；本项目仅用于对你拥有的游戏进行合法的个人使用，而非盗版或再分发游戏内容。它与 ConcernedApe、SMAPI、Nintendo 或 devkitPro 没有关联，也未获其认可。
