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
- **纯 SMAPI 的 NSP：** RomFS 内嵌 `Content`、`Mods` 与 `smapi-internal`，官方 Switch 图标，content-root + `TitleContainer` devoptab 修复；SMAPI 4.5.2 no-JIT、烘焙 API 代理、离线 Harmony 计划、托管 PNG 模组内容解码器。
- **硬件上的模组：** `NPCMapLocations 3.5.2` 可在 Switch 硬件上加载，其地图标记/PNG 解码均正常工作。
- **运行时：** 音频（XACT/FAudio）、显示 Design C（720p 默认输出，可选 Full HD）、振动（SDL2 HID）、`logs/launcher/` 下按次运行带日期的启动器日志。
- **存档：** 读档/存档修复，以及官方 NAND 存档的只读导入与 zlib 解压；存档/读档性能 BCL 元数据缓存（硬件：首次读取约 34 秒 → 重新读取约 27 秒，保存约 6.5 秒；仍在改进）；官方 Switch 存档兼容；可选的 zlib 存档写入器（`--zlib-saves`）。
- **AOT/构建选项：** 可选的 LLVM AOT（`--llvm`）以及 Mono AOT 去重 + `nodebug`（已通过 fixture 验证）；兼容层 `Texture2D.CopyFromTexture` SMAPI 修复；经 SaltyNX `NxFpsSharedBlock` 的 FPS 计数器写入器已合并（硬件检查尚待完成）。
- **基础分支已发布：** `DreadLord025/mono-nx` 与 `DreadLord025/dotnet_runtime`（见[分支与致谢](#forks)）。
- **测试循环：** Windows 上的 NeXium 0.1.0 用于快速 NRO 启动，Switch V2（Mariko，HOS 23.6.0，UltraNX 3.1 R4）用于硬件验证。

### 进行中 / 计划中

- **生成的强类型 JSON 内部存档格式**，以实现更快的存档/读档（官方 XML 导入以及现有 XML/zlib 存档仍可读取）；处于设计/原型阶段。
- **FPS 计数器硬件验证**（HorizonOC Status Monitor）；**整游戏 LLVM + 去重验证**。
- **运行时基础：** Release 版 mono-nx SDK + .NET 9.0.23 维护更新，随后是 .NET 10 LTS 移植（见 `DreadLord025/dotnet_runtime` 的 `FORK_NOTES.md`）。
- **模组：** 更多设备端模组测试、更大的模组集合、transpiler 与动态 Harmony。
- **打磨：** GUI 打磨、系统屏幕键盘（OSK）、底座/VI 缩放、最终 NSP/模组重建、发布。尚未经硬件测试的项目已在上文注明。

---

<a id="how-it-works"></a>

## 工作原理

1. **流水线（`prepare → patch → bake → aot → link → package/nsp`）：** 所有阶段均离线运行；`aot`、`link` 与 `nsp` 使用固定版本的 Docker 工具链镜像。
2. **离线 SMAPI：** 烘焙的无 JIT SMAPI 4.5.2 构建，加上分析器兼容性门禁、离线 Harmony 修补（特性 prefix/postfix/finalizer）、生成的 `GetApi<T>` 代理以及单一的 `BakedMods.dll` 引导；无运行时 JIT 或动态代码。尚不支持 transpiler 与动态 Harmony。
3. **运行时栈：** mono-nx Mono AOT（无解释器）、MonoGame DesktopVK + Mesa NVK（Vulkan）、SDL2 + FAudio 以及原生 libnx 启动器。托管 PNG 模组内容由 `StardewMAPI.Nx.ModContent` 解码，而不再使用 SkiaSharp。
4. **NSP RomFS：** 内嵌 `Content`、`Mods` 与 `smapi-internal`；启动器仅将 `ContentHashes.json`（以及模组数据）镜像到 SD，并设置 `STARDEWMAPI_NX_CONTENT_ROOT=romfs:/Content`。
5. **SD 布局：** 所有运行时数据都位于 `sdmc:/switch/StardewMAPI-nx/` 下——`home/`（存档、配置、`ErrorLogs`）、`logs/launcher/`、`tmp/`、`Content/ContentHashes.json`、`Mods/`、`smapi-internal/`、`official-save-data/`、`saves-import/`——与 `sdmc:/switch/StardewMAPI-nx.nro` 并列。旧的 `sdmc:/stardew/` 数据不做迁移。
6. **存档：** 启动时从 NAND 以只读方式导入官方 Switch 存档（必要时解压 zlib）；游戏自身的存档使用同一个 `home/.config/StardewValley/Saves` 文件夹。
7. **构建均为纯 SMAPI：** 不存在原版构建路径。一个镜像包含烘焙好的模组集合；更改模组意味着重新构建。
8. **输出：** 带 `--nsp` 时为 `<out>/StardewMAPI-nx-<version>.nsp`，否则为 `<out>/sdcard/`（NRO + `/switch/StardewMAPI-nx/` 负载）、`build-manifest.json`，以及 `<workdir>/logs/` 下的各阶段日志。
9. **硬件要求：** 已破解的 Switch（带签名补丁的 CFW，例如 UltraNX/sys-patch）、用于安装的 DBI 或 MTP（`tools/mtp-tool`）、你自己的游戏/模组输入，以及用户提供的 `prod.keys`（永不存入仓库）。
10. **模组预期：** 无运行时代码生成的静态 SMAPI 模组；分析器门禁会标记不支持的 API/模式，而更改模组集合或游戏版本都需要重新构建。

---

<a id="quick-start"></a>

## 快速开始

**要求：** Windows 或 Linux 主机；.NET 11 SDK（`11.0.101`）；Docker（工具链镜像 `stardewmapi-nx-toolchain:20260219-rel3`）；带子模块的 Git（`--recurse-submodules`）；桌面版 Stardew Valley 1.6.15.x；你的模组；仅 NSP 需要的 `prod.keys`。

```bash
# Build the pinned toolchain image (once)
docker build --platform linux/amd64 \
  -f scripts/docker/Containerfile.toolchain \
  -t stardewmapi-nx-toolchain:20260219-rel3 scripts/docker

# Build a modded NSP (or omit --nsp/--keys for the SD NRO package)
dotnet run --project src/StardewMAPI.Nx.Cli -- build \
  --game-dir "/path/to/Stardew Valley" \
  --mods-dir "/path/to/Mods" \
  --workdir "$HOME/.cache/stardewmapi-nx" \
  --out-dir "$HOME/.cache/stardewmapi-nx/out" \
  --nsp --keys "/path/to/prod.keys"
```

- `stardewmapi-nx doctor` 检查主机、工具链镜像、脚本、子模块与 NSP 输入；`build --dry-run` 在不构建的情况下打印阶段计划。
- GUI（Windows）：`dotnet build src\StardewMAPI.Nx.Gui\StardewMAPI.Nx.Gui.csproj -c Release`，然后从 `src\StardewMAPI.Nx.Gui\bin\Release\net11.0-windows\` 运行 `StardewMAPI.nx.Builder.exe`。
- 可选更小/更快的 AOT（脚本级）：运行 `scripts/fetch_llvm_aot.sh --workdir <work>`，然后在 `scripts/stage_aot.sh` 中加入 `--llvm` 和/或 `--aot-dedup`。
- 部署：在 CFW 主机上用 DBI（MTP）安装 `.nsp`，或将 `sdcard/`（`switch/StardewMAPI-nx.nro` + `switch/StardewMAPI-nx/`）复制到 SD 卡，并在全内存/标题接管模式下从 hbmenu 启动 NRO。运行时日志写入 `/switch/StardewMAPI-nx/logs/launcher/` 下。
- 完整选项参考：[`docs/research/cli-build-pipeline.md`](docs/research/cli-build-pipeline.md) 与 [`scripts/README.md`](scripts/README.md)。

---

<a id="versions"></a>

## 版本

| 组件 | 版本 |
| --- | --- |
| 桌面游戏 / Switch 存档格式 | Stardew Valley `1.6.15.24356`（桌面版）/ `1.6.15.13`（官方 Switch 存档：`0100E65002BB8000`，Japan `01009DF004CBC000`） |
| SMAPI | `4.5.2`（Switch-Smapi no-JIT 分支，固定 `c3eaa12`） |
| 主机 / 构建 SDK | .NET SDK `11.0.101`（主机 + CLI）、.NET `9.0.102`（工具链镜像内的 ILLink） |
| 游戏运行时 | .NET 9 BCL、经 mono-nx SDK `rel-3` + `DreadLord025/mono-nx` @ `18b0df1` 的 Mono `9.0.3.0` |
| 可选 LLVM AOT | LLVM `19.1.0`（`mono-aot-cross` LLVM 后端，固定 terrabuilder 包） |
| MonoGame | 兼容程序集 `3.8.3.1`（由源码 `3.8.6.1` 构建，旧版 `3.8.0.1641` API 表面） |
| 图形 / 音频 | SDL2 `2.28.5`（devkitPro 分支，Vulkan WSI 补丁）、FAudio（SDL2 后端，静态）、Mesa NVK `26.2.3`（`turbo-switch-vulkan` v2.0，`VK_NN_vi_surface`） |
| Switch 工具链 | libnx `4.12.0`、devkitA64 GCC `15.2.0`（`devkitpro/devkita64:20260219`）、hactool `1.4.0` |
| NSP 打包 | hacBrewPack `3.05`（hacbrewpack） |
| 测试模组 | `NPCMapLocations 3.5.2` |

---

<a id="credits"></a><a id="forks"></a>

## 分支与致谢

我们对 Mono 运行时基础的改进以保留上游历史与署名的分支形式发布：

- [`DreadLord025/mono-nx`](https://github.com/DreadLord025/mono-nx) —— [exelix11/mono-nx](https://github.com/exelix11/mono-nx) 的分支，分支 `switch-improvements` @ `18b0df1`（也有 `master`）。
- [`DreadLord025/dotnet_runtime`](https://github.com/DreadLord025/dotnet_runtime) —— [exelix11/dotnet_runtime](https://github.com/exelix11/dotnet_runtime) 的分支，`FORK_NOTES.md` 位于 `fork-docs` @ `3c10796a7`（`libnx` 未改动）。

`mono-nx` 分支包含受限堆拆分、无缓冲/带日期的文件日志、`file_io_redirect` 模板、INI 修复、`Debug|Release` 构建以及 `patches/runtime/`；`dotnet_runtime` 记录了运行时修复与 .NET 9.0.23 / .NET 10 LTS 计划。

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
  - **流水线与构建：** [`cli-build-pipeline.md`](docs/research/cli-build-pipeline.md) · [`toolchain-layout.md`](docs/research/toolchain-layout.md) · [`mono-nx.md`](docs/research/mono-nx.md) · [`mono-llvm-aot.md`](docs/research/mono-llvm-aot.md) · [`aot-size-budget.md`](docs/research/aot-size-budget.md) · [`native-launcher.md`](docs/research/native-launcher.md)
  - **模组与 SMAPI：** [`smapi-nojit-implementation.md`](docs/research/smapi-nojit-implementation.md) · [`mod-bake-stage.md`](docs/research/mod-bake-stage.md) · [`baked-mod-catalog.md`](docs/research/baked-mod-catalog.md) · [`mod-content-images.md`](docs/research/mod-content-images.md) · [`mods-link-budget.md`](docs/research/mods-link-budget.md) · [`transpiler-harmony.md`](docs/research/transpiler-harmony.md) · [`analyzer-gates.md`](docs/research/analyzer-gates.md) · [`smapi-aot-propagatetexture.md`](docs/research/smapi-aot-propagatetexture.md)
  - **NSP、存档与硬件：** [`nsp-packaging.md`](docs/research/nsp-packaging.md) · [`nsp-implementation.md`](docs/research/nsp-implementation.md) · [`nsp-romfs-stream-fix.md`](docs/research/nsp-romfs-stream-fix.md) · [`switch-save-compat.md`](docs/research/switch-save-compat.md) · [`xml-save-crash.md`](docs/research/xml-save-crash.md) · [`xml-load-crash.md`](docs/research/xml-load-crash.md) · [`zlib-saves.md`](docs/research/zlib-saves.md) · [`save-load-performance.md`](docs/research/save-load-performance.md) · [`save-format-design.md`](docs/research/save-format-design.md) · [`fps-counter.md`](docs/research/fps-counter.md) · [`hw-defect-audio.md`](docs/research/hw-defect-audio.md) · [`hw-defect-ui-scaling.md`](docs/research/hw-defect-ui-scaling.md) · [`hw-defect-rumble.md`](docs/research/hw-defect-rumble.md)
- [初始计划与启动调试日志](docs/plans/2026-12-19-initial-plan.md) —— 原始清单与硬件日志。

---

<a id="license"></a>

## 许可证与法律

- **项目许可证：** [MIT](LICENSE)（Copyright © 2026 DreadLord025）。第三方组件保留各自许可证——见 [`THIRD_PARTY_NOTICES.md`](THIRD_PARTY_NOTICES.md) 与 [`docs/FORKS.md`](docs/FORKS.md)。
- **不含专有材料：** 本仓库及其发布物不包含 Stardew Valley 游戏文件/资源、模组二进制文件、Nintendo SDK、Sickhead BRUTE、主机密钥（`prod.keys`/`title.keys`）、固件或转储。你必须拥有该游戏并自行提供输入与密钥（密钥以只读方式使用，永不存入仓库）。
- **仅限自制程序：** 未签名 NSP 需要带签名补丁的已启用 CFW/自制程序的主机（测试基线：UltraNX 3.1 R4 / sys-patch）；本项目仅用于对你拥有的游戏进行合法的个人使用，而非盗版或再分发游戏内容。它与 ConcernedApe、SMAPI、Nintendo 或 devkitPro 没有关联，也未获其认可。
