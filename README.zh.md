[English](README.md) | [Русский](README.ru.md) | [Українська](README.uk.md) | **中文**

<div align="center">

# StardewMAPI-nx

**一个离线 AOT 模组烘焙器与运行时移植：把你自有的桌面版 Stardew Valley 1.6.15.x 和 SMAPI 模组构造成 Nintendo Switch 自制程序构建（NRO，并附带一条实验性的 NSP 打包路径）。**

[![Status](https://img.shields.io/badge/status-early%20preview-F59E0B?style=for-the-badge)](#status)
[![License](https://img.shields.io/badge/license-MIT-22C55E?style=for-the-badge)](LICENSE)
[![Host](https://img.shields.io/badge/host-Windows%20%7C%20Linux-3B82F6?style=for-the-badge)](#requirements)
[![Target](https://img.shields.io/badge/target-Switch%20homebrew-E11D48?style=for-the-badge)](#architecture)
[![.NET](https://img.shields.io/badge/.NET-11-7C3AED?style=for-the-badge)](#requirements)
[![Toolchain](https://img.shields.io/badge/toolchain-Docker%20%7C%20WSL2-0EA5E9?style=for-the-badge)](#requirements)

</div>

> [!IMPORTANT]
> **早期预览——截至 2026-12-21 的开发状态（`main` @ `eb12b2f`）。** 主机端构建器/CLI、WPF GUI、分析器门禁与原版 Mono AOT 运行时均已真实可用，但移植尚未完成。
>
> **目前可用：** 带 `build` 编排器、NSP 命令（`nsp`、`build --nsp`，默认 `--content-root romfs:/Content`）、NSP doctor 检查与内置 NSP `--zip` 的 `stardewmapi-nx` 主机端 CLI；一个由经过测试的 Core 库支撑的 Windows WPF 单一入口 GUI（`StardewMAPI.nx.Builder`，状态着色的日志）；可在真实 Switch V2 上启动至标题界面并进入新农场的统一原版 AOT NRO；音频已修复并通过硬件验证；显示 Design C v2（720p 默认物理输出，1920×1080 逻辑布局，全屏 HD 已修复，可选 Full HD）已通过 NeXium 验证；存档写入**与加载**均已在流水线中修复（GamePatcher 处理遍 + `patch-bcl` 的 4 处正确性修改，涵盖写入器 + 读取器 R1/R2/R3，以及 7 处元数据缓存性能修改，约 407k→约 4k 次查找，输出逐字节一致，`eb12b2f`；桌面探针可加载两份真实存档；硬件往返与计时尚待完成），另有一个可选的 zlib 存档写入器处理遍（`compress-saves-zlib` / `--zlib-saves`，默认关闭）和一个可选的 `save-timing` 诊断处理遍；官方 Switch 存档由启动器以只读方式导入，经 zlib 压缩的主存档文件可解压（游戏自身的 `SaveGame.TryReadSaveFile` 也会经 `Ionic.Zlib` 自动识别 zlib）；振动已在 SDL2/HID 中修复（`sdl2-rumble.patch` + `monogame-rumble.patch`，NeXium 底座 + 掌机 PASS）；托管 PNG 解码器 `StardewMAPI.Nx.ModContent` + GamePatcher 处理遍 `use-managed-mod-content-images` + `stage_bake` 接入；模组端到端烘焙、链接并通过 NeXium 启动（NPCMapLocations 3.5.2，`Loaded 1 mods`，60 Hz，0 错误）；Harmony 计划契约 M0 修复；分析器兼容性门禁与确定性的 Markdown/text/JSON 报告；内嵌 Content 的未签名自制程序 NSP 打包（RomFS `TitleContainer` devoptab 修复已落地）；所有 SD 运行时数据位于 `/switch/StardewMAPI-nx/` 下。
>
> **仍在进行 / 已知损坏：** 存档加载/保存以及保存/加载计时的真实硬件验证、显示 v2（720p/Full HD + 底座缩放）、振动手感以及游戏内模组 UI/PNG 解码尚待完成；zlib 存档写入器为可选且尚未经硬件验证；SD 路径迁移 + 兼容性/性能修复后的最终 NSP 与模组 NRO/NSP 重新构建，以及 NSP 在硬件上的安装/启动尚待完成；模组目前仅在 NeXium 上运行；transpiler/动态 Harmony 已设计（M0 计划契约修复已落地）但未实现；WPF GUI 仅通过无头编译验证，并在 CLI 支持之前禁用 Full 模组 AOT 选项；OSK 与发布打磨仍待完成。参见[状态](#status)与[路线图](#roadmap)。

---

## 目录

- [概述](#overview)
- [状态](#status)
- [架构](#architecture)
- [仓库结构](#layout)
- [环境要求](#requirements)
- [构建与运行](#building)
- [法律与所有权](#legal)
- [路线图与已知限制](#roadmap)
- [文档](#docs)
- [许可证](#license)
- [致谢与免责声明](#credits)

---

<a id="overview"></a>

## 概述

**StardewMAPI-nx** 接收一份用户自有的桌面版 **Stardew Valley 1.6.15.x** 安装（Steam、GOG 或等效的本地副本）以及一个 **SMAPI 模组**文件夹，构建出包含游戏与受支持模组的、自包含的 **Nintendo Switch 自制程序**镜像，全部针对 ARM64 Horizon OS 提前编译（Mono AOT + LLVM）。

流水线**在 Windows 或 Linux 主机上离线运行**。本仓库不分发任何游戏文件、模组二进制文件、主机密钥或转储；所有输入都留在用户自己的机器上。

| 它是 | 它不是 |
| --- | --- |
| 为你自有的桌面游戏和 SMAPI 模组提供的离线 AOT 构建器 | 面向 Switch eShop 官方游戏的模组加载器 |
| 基于开放组件（`mono-nx`、MonoGame DesktopVK、Mesa NVK、SDL2、FAudio、libnx）的自制程序构建 | Stardew Valley、模组、主机密钥或游戏转储的分发渠道 |
| 面向 ARM64 Horizon OS 的提前编译流水线（无 JIT、无解释器） | JIT 运行时；更改模组集合始终意味着重新构建 |
| 独立的研究/自制程序项目 | 与 ConcernedApe、SMAPI、Nintendo 或 devkitPro 存在关联或获得其认可 |

**一行概括流水线：** 你的游戏 + 你的模组 → 离线 IL 修补 + Harmony 烘焙 → Mono AOT + LLVM → 链接 Vulkan 的 Switch NRO（或未签名自制程序 NSP）→ SD 卡负载。

**基础分支：** 对 Mono 运行时基础的改进以保留上游历史与署名的分支形式发布：[`DreadLord025/mono-nx`](https://github.com/DreadLord025/mono-nx)（受限堆拆分、无缓冲的带日期日志、INI 修复、`CONFIGURATION=Release` 构建、`patches/runtime/`；`master` = `switch-improvements` @ `18b0df1`）与 [`DreadLord025/dotnet_runtime`](https://github.com/DreadLord025/dotnet_runtime)（`libnx` 相对 `exelix11/dotnet_runtime` 未作改动；`FORK_NOTES.md` 位于 `fork-docs`；.NET 9.0.23/Release 与 .NET 10 LTS 分支尚待验证）。详情与署名：[docs/FORKS.md](docs/FORKS.md)。

---

<a id="status"></a>

## 状态

> **当前阶段：** 阶段 2（运行时启动调试）与阶段 3（离线 SMAPI 烘焙）正在进行；原版运行时已越过首次硬件启动调试；存档加载/写入器的 BCL 修复加上可选的 zlib 存档写入器、振动驱动补丁、托管 PNG 模组内容解码器、模组端到端 AOT/链接/NeXium 启动（NPCMapLocations）、计划契约 M0 修复、NSP content-root + RomFS `TitleContainer` 修复、WPF GUI（状态着色日志）、显示 v2、分析器门禁/报告以及 `/switch/StardewMAPI-nx/` SD 布局迁移均已落地，而真实硬件验证（加载/保存、显示 v2、振动）、游戏内模组 UI、最终 NSP/模组重新构建、NSP 硬件安装与 transpiler/动态 Harmony 实现仍待完成。

### 目前可用的部分

| 领域 | 状态 | 说明 |
| --- | --- | --- |
| **主机端构建器与 CLI** | ✅ 可用 | .NET 11 解决方案（`StardewMAPI-nx.sln`）、`stardewmapi-nx` CLI、14 个测试项目（`c19f680` 之前记录的通过数为 1,285；`Gui.Core` 现为 **180**，GamePatcher 为 **169**）。最新记录的各项目测试计数：CLI **117**、Analyzer **47**、`Gui.Core` **180**、GamePatcher **169**、ModContent **312**、Baking **78**、Patcher **34**。`build` 运行真实的阶段链（可选 `--nsp` 作为第 7 阶段；`--nsp` 默认将补丁阶段设为 `--content-root romfs:/Content`，可用 `--content-root [ROOT]` / `--no-content-root` 覆盖）；`nsp` 运行 NSP 打包；`doctor` 包含 NSP 与 `nsp-content-root` 检查；带各阶段日志与 `build-manifest.json`，并在 Windows/macOS 上用 Docker 封装 `aot`/`link`/`nsp`。`.gitattributes` 为 `*.sh`/`*.patch` 强制 LF（修复 Docker 中的 CRLF 失败）；CI 修复：WPF 使用 `EnableWindowsTargeting`、跨平台 GUI 路径处理（`d87f750`），并在兼容 DLL 缺失时为 ModContent 提供已入库的 `MonoGame.Framework` 引用桩作为回退。GitHub Actions 工作流定义在 `.github/workflows/ci.yml`（解决方案构建/测试 + 脚本检查）；CI 中不含游戏文件或硬件。 |
| **硬件上的原版 AOT NRO** | ✅ 可用；新统一 NRO 尚待硬件验证 | 可在真实 **Switch V2（Mariko，HOS 23.6.0，UltraNX 3.1 R4，掌机 1280×720）** 上启动至标题界面并进入新农场：画面、手柄/方向键输入、菜单与脚本 NPC 对话均正常。当前统一原版 NRO（hw4 AOT + 振动库，72 个模块）：**234,924,240 B**，SHA-256 `947e4463…0bb6bc`；NeXium 启动：60 Hz、1280×720、音频 + `mg-rumble:` 行、0 错误、无 `ErrorLogs/`。较早的存档加载修复 NRO `hw4`：234,920,144 B，SHA-256 `91cfe3df…9b3304`。真实硬件测试（加载/保存、显示 720p/Full HD、振动）尚待完成。 |
| **分析器门禁与报告** | ✅ 已实现；NPCMapLocations 现为 Green/Bakeable | 兼容性门禁（`GateVerdict` Pass/Warn/Fail/Unknown、`ModKind`、`BakeDecision`；门禁 `input`、`mod-entry`、`manifest`、`framework`、`dependencies`、`dynamic-code`、`harmony`、`native`、`unsupported-api`、`api-proxy`、`content`、`assets`、`runtime`）并提供可操作的建议。确定性的 Markdown/text/JSON 用户报告（schema `stardewmapi-nx.analyzer-report/1`；独立的 `stardewmapi-nx-analyzer analyze` 或 `scan`，配合 `--report` 与 `--format`，47 项测试）。`MOD_CONTENT_PNG_UNSUPPORTED` 已退役：PNG 模组内容现发出 Info `MOD_CONTENT_PNG_MANAGED_DECODER`（假定使用托管解码器），错误标注/非 PNG 图像资源发出 Error `MOD_CONTENT_NON_PNG_IMAGE_UNSUPPORTED`，跨平台清单 `EntryDll` 校验新增 `ENTRY_DLL_OUTSIDE_MOD`。NPCMapLocations 3.5.2 现报告 **Pass / Green / Bakeable**（检测结果 0 错误、0 警告，仅 Info）。 |
| **音频** | ✅ 已修复，通过硬件验证 | 根因在 MonoGame 的 FAudio 后端：`MGA_Buffer_InitializeXact` 从未填充 `FAudioBuffer`，导致所有 XACT wave-bank 音效都混音为静音。`native/mgruntime/patches/monogame-faudio-xact.patch` 补上了填充（并修复 ADPCM 时长、增加 `mg-audio:` 诊断）；`sdl2-audio.patch` 增加 1024 帧设备周期并将 SDL 混音器放到核心 2。首个非零混音已在 NeXium 中验证；标题音乐/音效已在硬件上验证。 |
| **UI/世界缩放与窗口模式** | ✅ Design C v2 已合并；已通过 NeXium 验证，硬件视觉检查尚待完成 | Design C（`577949c`）以固定的 **1920×1080 逻辑布局**渲染 Stardew，而物理 Vulkan 输出相互独立：默认输出现为 **1280×720**（缩放视口 0.6667），并且可在全屏选项中选择 **1920×1080（Full HD）**。原生 `MGG_GraphicsDevice_SetOutputResolution` + 兼容层 `SwitchDisplay`/`DisplayModeCollection`（`monogame-switch.patch`、`monogame-stardew-compat.patch`）修复了此前损坏的 **全屏 + HD** 组合，并使窗口化/无边框保持 720p 输出。NeXium 4 组合矩阵（窗口化、无边框、全屏 HD、全屏 Full HD）以 60 Hz、0 错误通过，另有 `mg-smoke2` PASS；需重新构建 `native/mgruntime` + `native/monogame-compat` 并重新链接以使用新库/DLL。硬件视觉测试（全部四种模式、1280↔1920 实时切换、`startup_preferences`）与底座/VI 缩放仍待完成。 |
| **存档写入与加载** | ✅ 已在流水线中修复；硬件往返 + 计时尚待完成 | 存档写入崩溃与存档加载失败都是真正的 .NET 9/10 BCL 反射 `XmlSerializer` 缺陷，而非 AOT 动态委托。已通过 GamePatcher 处理遍 `add-item-should-serialize-overrides`（46 个具体 `Item` 类型）以及对 SDK `System.Private.Xml.dll` 的扩展 `patch-bcl`（4 处修改：写入器 `ShouldSerialize` 查找；读取器 R1 `AddObjectsIntoTargetCollection`；读取器 R2 `ResolveAddMethod(Type)`，用于 `WriteLiteralStructMethod` 中 `Farm.Animals` 这类仅添加属性；读取器 R3 现有集合种子填充/只读属性跳过 + 针对 `GameLocation.objects`/`LibraryMuseum.museumPieces` 的短分支加宽）修复。`patch-bcl` 还增加了 7 处元数据缓存性能修改（反射序列化器的成员/构造函数/添加方法/类型作用域查找，在真实存档上约 407k→约 4k 次查找，输出逐字节一致，`eb12b2f`）；`stage_aot.sh` 在其默认 `auto` 模式下自动应用 `patch-bcl`（记录于 `aot-manifest.json` 的 `bclPatch`）。可选的诊断 `save-timing` 处理遍（`--save-timing`）会将 `save-timing: <label> t=<ms>ms` 打印到 `launcher.log`。桌面仅反射探针：两份真实存档均可端到端加载（新存档 + 官方存档，80/83 个地点）；新存档序列化出的 XML 与动态序列化器完全一致，性能修补后的运行输出逐字节一致。已构建 `hw4` NRO（234,920,144 B，`91cfe3df…`）；真实硬件上的 加载 → 保存 → 重新加载 往返与计时尚待完成。 |
| **官方 Switch 存档导入** | ✅ 硬件导入已验证；zlib 解压器作为安全路径 | 启动器以**只读**方式打开官方游戏的存档数据，将其镜像到 SD，并把 `SaveGameInfo` + 主存档复制到游戏的 saves 文件夹（先导入者优先；主机数据永不写入）。硬件运行已确认只读挂载与导入。官方 Switch 1.6.15.13 以 zlib 压缩主存档文件（`78 9C`）；`switch_saves.c` 识别 RFC 1950 zlib 并解压（64 MiB 上限，回退原始拷贝，仅提升通过校验的 XML 输出）。游戏自身的 `SaveGame.TryReadSaveFile` 也会自动检测首字节 `0x78` 并将流包装为 `Ionic.Zlib.ZlibStream(Decompress)`，因此 hw3 的失败是读取器缺陷而非 zlib 文件；启动器解压器保留为安全路径（hw3 导入的始终是纯 XML）。已针对真实的官方文件完成主机端测试、链接测试并在 NeXium 中启动；使用修复后读取器的硬件复测尚待进行。可选的 zlib 存档*写入器*处理遍（`compress-saves-zlib` / `stage_patch.sh --zlib-saves`，`deb9530`；约 90 KB 的主存档，GamePatcher 169 项测试）写出官方格式，但在硬件验证前默认关闭。回退文件夹：`sdmc:/switch/StardewMAPI-nx/saves-import/`。 |
| **NSP 打包与 CLI** | 🟡 带 content-root + RomFS 流修复的主机端 NSP 已构建并通过静态验证；最终重建与硬件尚待完成 | `scripts/stage_nsp.sh` 使用 hacbrewpack v3.05 构建内嵌 Content 的未签名自制程序 NSP（`elf2nso` → `npdmtool` → `nacptool` → RomFS → `hacbrewpack` → PFS0/hactool 校验）。CLI 接入：`stardewmapi-nx nsp`、`build --nsp`（`package` 之后的第 7 阶段）、`--from-stage nsp`、`doctor` 检查（`nsp-files`、`nsp-toolchain`、`nsp-hacbrewpack`、`nsp-keys`、`nsp-content`、`nsp-output`、`nsp-content-root`）、`--no-content` 冒烟 NSP 以及内置 `--zip`（标准库 `ZipFile`）。content-root 链路：GamePatcher 的 `nsp-content-root` 遍（第 13 个遍；`GameRunner..ctor` 从 `STARDEWMAPI_NX_CONTENT_ROOT` 或 `Content` 选择内容根；`LocalizedContentManager.GetContentRoot()` 返回 `/switch/StardewMAPI-nx/Content`）、`stage_patch.sh --content-root [ROOT]`（默认 `romfs:/Content`）、启动器将 `romfs:/Content/ContentHashes.json`、`romfs:/smapi-internal` 与 `romfs:/Mods` 镜像到 SD（保留用户配置）、Baking 的 `/switch/StardewMAPI-nx/Mods` 路径以及 `nsp-manifest.json` 中的 `contentRoot`。RomFS 流修复（`4f53613`）：MonoGame 兼容层 `TitleContainer.OpenStream`/`OpenStreamNoException` 通过 `MG.OpenRead`/`PlatformOpenStreamDirect` 接受 devoptab/绝对路径（`romfs:/...`、`sdmc:/...`）；新兼容 DLL 768,512 B `daf83eba…`；带官方 Switch 图标（取自用户自有的 NSP）的主机端 NSP 已构建并通过静态验证（`3dce0294…`），模组 NSP 为 `109105a9…`（690,424,024 B）。CLI 测试：117 项；真实的 CLI NSP 运行仍仅通过 dry-run/伪脚本验证。剩余：带上 `/switch/StardewMAPI-nx/` 路径 + 性能修复的最终 NSP 重建、移除 SD Content 后硬件上的 DBI 安装/启动、可选 `.nsz`。 |
| **模组烘焙、代理与 Harmony** | 🟡 已端到端烘焙、链接并通过 NeXium 启动；硬件 + 最终重建尚待完成 | 无 JIT 的 SMAPI 分支、离线 Patcher（prefix/postfix/finalizer）、GamePatcher 遍（16 个；`nsp-content-root` 经 `--content-root` 门控，`use-managed-mod-content-images` 经 `--mod-content-images` 门控，可选的 `compress-saves-zlib` 经 `--zlib-saves` 门控，可选的诊断 `save-timing` 经 `--save-timing` 门控）、`Baking`（`BakedModCatalog.g.cs`、`BakedMods.csproj`、可执行引导、嵌入基于 apply 的计划）、`Proxies`（`GetApi<T>` 代理）、`ContentReaders`（333/333 XNB reader 字符串；DXT1/3/5 字体图集）以及 AOT 安全的 `0Harmony` 桩外观均可在主机端工作。计划契约 M0 已修复（`e25224f`：基于 apply 的计划、UniqueID 所有者、嵌套 `+`、确定性；Patcher 34 / Baking 78 项测试）。托管 PNG 解码器 `StardewMAPI.Nx.ModContent`（312 项测试；71/71 个用例与 Skia 逐字节一致）+ 处理遍 `use-managed-mod-content-images` + `stage_bake` 自动暂存/修补；NPCMapLocations 3.5.2 分析结果为 Green/Bakeable（47 项测试）。模组端到端已落地（`a3998b4`）：ILLink 始终保留参数名（`--keep-metadata parametername`）、保留 SMAPI.Toolkit 元数据根、在暂存 ModContent 辅助 DLL 的模组构建中默认排除 `SkiaSharp.dll`、移除 `stage_bake.sh` 的 BOM；模组 NRO 266,351,552 B `86b942dc…`（81 个模块，280,273/281,070 个方法，`.text` 121,500,256 B，CALL26 余量 2.53 MiB），模组 NSP 690,424,024 B `109105a9…`。NeXium 启动：`Loading assembly /BakedMods.dll`、SMAPI 4.5.2 no-JIT、`Loaded 1 mods`、NPCMapLocations 在标题界面加载、60 Hz、0 错误。游戏内模组 UI/PNG 解码的硬件验证与最终产物重建仍待完成。 |
| **Transpiler / 动态 Harmony** | 📐 设计已交付；M0 计划契约已修复，实现尚待完成 | [`docs/research/transpiler-harmony.md`](docs/research/transpiler-harmony.md) 规定了离线构建期 transpiler 主机（使用真实的 Harmony 2.3.3：隔离 ALC、将 `CodeInstruction`/`ILGenerator` 捕获回 Cecil IL）、链接期外观面、EH 感知注入，以及针对动态 `Harmony.Patch`/`PatchProcessor` 调用的静态站点求值器。M0 计划契约修复已落地（`e25224f`；见 [`plan-contract-fixes.md`](docs/research/plan-contract-fixes.md)）；transpiler/EH 实现里程碑 M1–M5 仍待完成，当前 Patcher 仅处理特性 prefix/postfix/finalizer。 |
| **振动** | ✅ 已修复；已通过 NeXium 验证，硬件手感尚待确认 | 原版 devkitPro SDL2 Switch 摇杆驱动使振动失效（掌机手柄从未获得 HID 句柄、振幅/频率越界、能力报告为 0、仅有 1 个句柄）。`native/mgruntime/patches/sdl2-rumble.patch` 修复掌机/No1 风格候选集，请求 2 个句柄（回退 1 个），将振幅映射到 0..1 并使用固定 160/320 Hz，报告能力并延迟重新初始化；`monogame-rumble.patch` 增加 `mg-rumble:` 诊断；`build.sh` 同时接入两者。重新构建的 `libmgruntime.a` 为 10,411,160 B（`79f6d7e2…`）。NeXium `mg-smoke2` 底座（No1/FullKey）与掌机（Handheld/Handheld）均 PASS，HID IPC cmd 203/0/206 rc=0；真实手柄手感/调校测试尚待完成。 |
| **GUI / 单一入口** | ✅ 已实现（Windows WPF）；已通过无头验证 | `StardewMAPI.nx.Builder`（`src/StardewMAPI.Nx.Gui`，`net11.0-windows`，仅用内置 WPF，无 NuGet；Linux CI 使用 `EnableWindowsTargeting`）+ 可测试的 `src/StardewMAPI.Nx.Gui.Core`（180 项测试；跨平台路径处理已于 `d87f750` 修复；日志左/顶对齐并按状态着色——绿色 ok / 黄色 warn / 红色 error+stack / 白色 info——经由 `LogClassifier`，93 项测试，`c19f680`）。单窗口表单涵盖游戏/模组/`prod.keys`/输出/标题/图标/版本、NSP 与 SD 包、最小 AOT、`--zip`、Docker 模式与高级覆盖项；带修复提示的 15 项预检/doctor；运行 `stardewmapi-nx build`，实时流式显示日志，显示阶段标签（`prepare → patch → bake → aot → link → package → nsp`），支持取消，读取 `build-manifest.json` 并将设置保存到 `%APPDATA%\StardewMAPI-nx\gui-settings.json`。WPF 应用仅通过无头编译验证（未实际操作用户界面）。CLI 声明支持 `--content-root`/`--no-content-root`，因此 GUI 的 content-root 字段/能力检查可用，NSP 构建会继承 `romfs:/Content` 默认值；在 CLI 声明支持完整 AOT 输入之前，**Full** 模组 AOT 保持禁用。密钥内容永不显示、记录、复制或持久化。 |
| **屏幕键盘（OSK）** | ❌ 未实现 | 游戏内文本输入可用；系统软件键盘尚未接入（优先级较低）。 |

### 已验证基线

- **参考硬件：** Nintendo Switch V2（Mariko），HOS 23.6.0，CFW UltraNX 3.1 R4（基于 Atmosphere），掌机 1280×720；官方 Stardew Valley 1.6.15.13（Global `0100E65002BB8000`，Japan `01009DF004CBC000`）。
- **当前统一原版 NRO：** 234,924,240 B，SHA-256 `947e4463af88c44ffd5c7b6584546be0f0681665a8a289072b7528ef830bb6bc`，由 hw4 AOT 集（72 个模块，235,615/236,411 个方法，BCL 补丁 4 处修改）+ 振动 `libmgruntime.a` 构建；NeXium 启动：60 Hz、1280×720、音频 + `mg-rumble:` 行、0 错误、无 `ErrorLogs/`。真实硬件验证（加载/保存、显示 720p/Full HD、振动）尚待完成。
- **存档加载修复 NRO（`hw4`）：** 234,920,144 B，SHA-256 `91cfe3df…9b3304`；桌面仅反射探针端到端加载了新存档（纯 XML）与导入的官方存档；硬件往返尚待完成。
- **模组 NRO / NSP（`a3998b4`）：** NPCMapLocations 3.5.2 模组 NRO 266,351,552 B，SHA-256 `86b942dc…`（81 个模块，280,273/281,070 个方法，`.text` 121,500,256 B，CALL26 余量 2.53 MiB）；模组 NSP 690,424,024 B，SHA-256 `109105a9…`；NeXium 启动：`Loaded 1 mods`，NPCMapLocations 在标题界面加载，60 Hz，0 错误。
- **NSP 兼容 / 主机端 NSP（`4f53613`）：** MonoGame 兼容 DLL 768,512 B `daf83eba…`（TitleContainer devoptab/绝对路径）；带官方 Switch 图标的主机端 NSP `3dce0294…`，已通过静态验证；最终重建 + 硬件启动尚待完成。
- **存档/导入证据：** 较早的硬件 `launcher.log` 显示 `mg-audio:` 启动、`switch-saves:` 对官方存档的只读挂载/导入以及 1920×1080 深度目标；hw3 的加载失败是由反射读取器缺陷（现已在 BCL 补丁中修复）造成，而非 zlib 文件。
- **开发循环：** Windows 上的 NeXium 0.1.0（仅 NRO，无需密钥/固件；每次启动前删除残留的 `<homebrew_dir>/<name>.nro`），以及通过 MTP（`tools/mtp-tool`）在真实硬件上测试。

---

<a id="architecture"></a>

## 架构

StardewMAPI-nx 包含一个**离线主机端构建**（Windows/Linux 上的 `.NET 11`）和一个链接进 NRO/NSP 的**自制程序运行时**。

### 构建流水线

```mermaid
flowchart LR
    subgraph Inputs["用户自有输入"]
        G["桌面游戏<br/>Stardew Valley 1.6.15.x"]
        M["SMAPI 模组"]
        S["可选 Switch 资源叠加层"]
        K["prod.keys<br/>（仅 NSP，永不复制）"]
    end

    subgraph Host["主机端流水线 — stardewmapi-nx CLI / scripts/stage_*.sh"]
        P0["stage_prepare<br/>校验 · 暂存 · prepare.json"]
        P1["stage_patch<br/>GamePatcher IL · 兼容 MonoGame<br/>ContentReaders · 模组 Harmony · P/Invoke 桩"]
        P2["stage_bake<br/>Harmony 计划/应用 · BakedMods + 代理 + 引导<br/>无 JIT SMAPI · 0Harmony · 修补版 Newtonsoft"]
        P3["stage_aot<br/>自动 BCL 补丁 · ILLink 裁剪 · trampoline 池<br/>mono-aot-cross · RomFS"]
        P4["stage_link<br/>src/native 启动器 · Mono 运行时 · mgruntime/SDL2/FAudio<br/>NVK Vulkan · 桩 · ELF → NRO"]
        P5["stage_package<br/>sdcard/ 布局 · smapi-internal · 模组数据 · zip"]
        P6["stage_nsp<br/>经 nsp / build --nsp（在 package 之后）<br/>elf2nso · npdmtool · nacptool · RomFS+Content<br/>hacbrewpack → 未签名 NSP（+ 标准库 zip）"]
        P0 --> P1 --> P2 --> P3 --> P4 --> P5
        P5 --> P6
    end

    G --> P0
    M --> P0
    S -.-> P0
    K -.-> P6
    P5 --> O1["SD 负载<br/>NRO + Content + mods"]
    P6 --> O2["自制程序 NSP<br/>（+ 可选 -nsp.zip）"]
```

| 阶段 | 作用 | 主要输出 |
| --- | --- | --- |
| **`stage_prepare.sh`** | 校验游戏目录（`Content/`、`Stardew Valley.dll`、`MonoGame.Framework.dll`），将 Content/程序集/模组/叠加层复制到仓库外的工作目录。 | `prepare.json`、暂存的 `game/`、`mods/`、`overlay/` |
| **`stage_patch.sh`** | 对 `Stardew Valley.dll`（+ 可选 `Newtonsoft.Json.dll`）离线运行 `GamePatcher` IL 遍，可选替换为 MonoGame 3.8.6.1 兼容 DLL 与 `ContentReaders.dll`（`--content-readers`），在存在模组 DLL 时运行模组 Harmony `Patcher`，并生成 P/Invoke 桩（`NativeStubs`）。处理遍包括桌面服务桩（`stub-sdk`、剪贴板、进程终止、键盘、本地多人、深度克隆器、截图）、手柄按键图标切换、LZ4/Newtonsoft 动态代码移除、`register-baked-content-readers`、`add-item-should-serialize-overrides`、受门控的 `nsp-content-root` 遍（`--content-root [ROOT]`，默认 `romfs:/Content`，记录在 `patch.json` 中）、可选的 `compress-saves-zlib` 遍（`--zlib-saves`，`patch.json` 中的 `zlibSaves`）以及可选的诊断 `save-timing` 遍（`--save-timing`，`patch.json` 中的 `saveTiming`）。 | `patch/game/managed/`、`game-patch-report.json`、`native-stubs/pinvoke_stubs.c`、`patch.json` |
| **`stage_bake.sh`** | 主机端（当存在模组时）：规划/应用受支持的模组 Harmony 补丁，从 apply 报告重新派生烘焙计划（`Patcher apply --plan-out/--full-plan-out`，经 `--mods-dir` 获取清单 UniqueID 所有者，嵌套 `+` 名称，确定性），生成并编译 `BakedMods.dll`（目录 + API 代理 + 可执行引导），将无 JIT `StardewModdingAPI.dll` + 闭包、`StardewMAPI.Nx.ModContent.dll`、`0Harmony` 外观与模组 DLL 暂存到 `aot-inputs/`，用 `use-managed-mod-content-images` 修补 `StardewModdingAPI.dll`（自动检测辅助 DLL 或 `--mod-content-images`），并默认修补 `Newtonsoft.Json.dll` 的动态委托；`bake.json` 中记录 `modContentImagesPatch`/`newtonsoftPatch`。`--minimal-aot-inputs` 保持运行时集合精简。 | `catalog/`、`BakedMods.dll`、`aot-inputs/`、`bake.json`、`smapi-internal/` |
| **`stage_aot.sh`** | 通过 `GamePatcher.Cli patch-bcl` 自动修补 SDK net9.0-libnx `System.Private.Xml.dll`（11 处修改：4 处正确性修改（写入器 + 读取器 R1/R2/R3）加 7 处元数据缓存性能修改；除非禁用），使用 ILLink 裁剪，提高 mono trampoline 池（例如 `ntrampolines=65536`、`nimt-trampolines=65536`），用 `mono-aot-cross`（`full,static,direct-icalls,direct-pinvoke`）编译每个模块，校验裁剪结果↔RomFS 的 MVID/SHA-256。支持额外模组根与 `--extra-library-trim` 以适应 AOT `.text` 预算。 | AOT 目标文件、`romfs/`（裁剪后的 DLL + `icudt77l.dat`）、`mono_aot_modules.h`、`aot-manifest.json` |
| **`stage_link.sh`** | 构建原生启动器（`src/native`），并静态链接 AOT 目标文件、mono-nx 运行时、ICU、libnx、libmgruntime/SDL2/FAudio（含显示 v2 + 振动补丁）、NVK `libvulkan.a`、P/Invoke 桩、BCL-native 桩以及 AOT 方法表链接脚本。 | `StardewMAPI-nx.elf`、`StardewMAPI-nx.nro`、`.map`、`.nacp`、`link-manifest.json` |
| **`stage_package.sh`** | 组装 `sdcard/`（`switch/StardewMAPI-nx.nro`、`switch/StardewMAPI-nx/Content`、`mods-builtin.json`、可选 zip；SD 布局见下文）。在烘焙模组模式下暂存 `smapi-internal/`、纯数据模组文件夹（DLL 留在 RomFS 中经 AOT 编译）以及由 `bake.json` 派生的 `mods-builtin.json`。SD 包 zip（`--zip`）仍需要主机 PATH 上有 `zip`。 | `sdcard/`、`package-manifest.json`、可选 `.zip` |
| **`stage_nsp.sh`** | 由 `stardewmapi-nx nsp` 或 `build --nsp` 调用（总是在 `package` 之后，或经 `--from-stage nsp`，或直接调用）：构建内嵌 `Content/` 于 RomFS `/Content` 的未签名自制程序 NSP，可选附带 `smapi-internal/` 与模组数据，使用 PFS0 解析器 + `hactool` 校验，写出 `nsp-manifest.json`。密钥以只读方式挂载，且仅记录密钥名称。CLI 增加了 Docker 封装、预检、可选的内置 NSP zip 与产物报告。 | `StardewMAPI-nx-<version>.nsp`、`nsp-manifest.json`、可选 `StardewMAPI-nx-<version>-nsp.zip` |

`stardewmapi-nx build` 编排 `prepare → patch → [bake] → aot → link → package`；带 `--nsp` 时会在 `package` 之后追加第 7 阶段的 `nsp`，而 `stardewmapi-nx nsp` 只运行 NSP 阶段（在 Windows/macOS 上默认封装在工具链容器中，且 `prod.keys` 以只读方式挂载）。主机端阶段通过 bash 运行（Windows 上使用 Git for Windows/MSYS2 bash——跳过 WSL 的 `System32` 桩）；在 Windows/macOS 上 `aot`、`link` 与 `nsp` 默认封装在固定版本的工具链容器中。每个阶段记录日志到 `<workdir>/logs/<stage>.log`；运行会写出 `<output>/build-manifest.json`（阶段状态、耗时、参数、日志、产物 SHA-256，以及请求时的 `Nsp` 摘要）。`--zip` 转发给 `stage_package.sh`，并且对 `nsp`/`build --nsp` 还会使用标准库 `ZipFile` 写入器创建 `<output>/StardewMAPI-nx-<version>-nsp.zip`（NSP + `nsp-manifest.json`）——NSP 归档不需要外部 `zip`。

### CLI (`stardewmapi-nx`)

| 命令 | 用途 |
| --- | --- |
| `doctor` | 探测 .NET、Docker/WSL、工具链镜像、阶段脚本、子模块、NeXium、测试 NRO、`mtp-tool`、可选游戏路径；经 `--workdir`、`--keys`、`--content-dir`、`--output` 执行 NSP 检查（`nsp-files`、`nsp-toolchain`、`nsp-hacbrewpack`、`nsp-keys`、`nsp-content`、`nsp-output`、`nsp-content-root`）。 |
| `game inspect` / `inspect` | 校验桌面游戏安装并扫描模组清单。 |
| `mods inspect`, `mods validate` | 扫描模组文件夹，解析依赖/加载顺序，分析模组 DLL。 |
| `analyze` | 带兼容性门禁（`GateVerdict` Pass/Warn/Fail/Unknown、`ModKind`、`BakeDecision`，13 个门禁）的静态 Mono.Cecil 分析，包含 Harmony/动态/原生/API 代理/内容检查与建议。独立的 `stardewmapi-nx-analyzer`（`analyze` 或 `scan`，`--report <path-or->`，`--format markdown/text/json`）写出确定性的用户报告（`stardewmapi-nx.analyzer-report/1`）。 |
| `plugin list` / `plugin probe` | 检查内置 `Switch-Smapi` 嵌入式插件，并将仅限 Atmosphere 的部分标记为停用。 |
| `plan` | 只读构建计划（解析 + 分析 + 插件贡献）。 |
| `build` | 运行真实的离线流水线：`--game-dir`、`--mods-dir`、`--workdir`、`--output`、`--overlay`、`--monogame-dll`、`--content-readers`/`--no-content-readers`、`--smapi-dll`/`--smapi-dir`、`--build-harmony`、`--no-bake`、`--fresh`、`--from-stage <stage>`（prepare、patch、bake、aot、link、package 或 nsp）、`--skip`、`--inputs-dir`、`--docker`/`--no-docker`、`--docker-image`、`--zip`、`--dry-run`、`--json`、`--content-root [ROOT]` / `--no-content-root`。带 `--nsp` 时：`--keys`、`--content-dir`/`--no-content`、`--user-content`、`--link-dir`、`--title-id`、`--title`、`--author`、`--icon`、`--key-generation`、`--hacbrewpack`、`--hactool`、`--no-mod-data`。`--nsp` 默认将补丁阶段的 content-root 设为 `romfs:/Content`。 |
| `nsp` | 仅对现有链接产物 + Content 运行 NSP 阶段（`scripts/stage_nsp.sh`）；相同的 NSP 选项外加 `--content-dir`/`--no-content`、`--zip`、`--dry-run`、`--json`。 |
| `version`, `help` | 版本与用法信息。 |

自动 ContentReaders：当补丁阶段运行且未显式指定 `--content-readers`/`--no-content-readers` 时，CLI 会先运行 `stardewmapi-nx-content-readers generate … --compile`，并将结果传给 `stage_patch.sh`。

### 运行时栈

```mermaid
flowchart TB
    NRO["NRO 入口（libnx）— src/native/main.c<br/>romfsInit · AOT 模块 · mono_jit_exec (MONO_AOT_MODE_FULL)"]
    SAVES["switch_saves.c<br/>官方存档只读导入 + zlib 解压"]
    NRO --> SAVES --> MONO
    MONO["mono-nx Mono 运行时 — 静态 AOT，无 JIT"]
    MONO --> GAME["Stardew Valley.dll（AOT，经 GamePatcher 修补）<br/>+ ContentReaders.dll + 已修补的 BCL System.Private.Xml"]
    MONO --> HOST["无 JIT SMAPI 主机（模组构建）<br/>BakedModBootstrap.Main → SwitchPlatformHost → EmbeddedEntry.Run → SCore.RunEmbedded"]
    HOST --> MODS["烘焙模组（AOT）：BakedMods、模组 DLL、0Harmony 外观、修补版 Newtonsoft"]
    GAME --> MG["MonoGame DesktopVK — libmgruntime.a + 修补版 SDL2 + FAudio"]
    MG --> NVK["Mesa NVK — 静态 libvulkan.a，VK_NN_vi_surface"]
    NVK --> GPU["通过 Horizon OS 访问 Tegra X1 GPU"]
    GAME --> SD["sdmc: 存储 — Content、saves、logs、mods"]
    HOST --> SD
```

- **启动器（`src/native/`）**：libnx NRO 入口。在 `sdmc:/switch/StardewMAPI-nx/` 下创建 SD 运行时目录树，设置 `HOME=/switch/StardewMAPI-nx/home`、其下的 `XDG_*` 以及 `TMPDIR=/switch/StardewMAPI-nx/tmp`，初始化 RomFS 与 mono-nx（`aot_config.ini`、ICU、无缓冲的 `sdmc:/switch/StardewMAPI-nx/logs/launcher.log`、`shared/heap.c` 中的受限堆拆分），注册 AOT 模块（CoreLib 优先），为 NSP 构建可选地将 `romfs:/Content/ContentHashes.json`（设置 `STARDEWMAPI_NX_CONTENT_ROOT=romfs:/Content`）、`romfs:/smapi-internal` 与 `romfs:/Mods` 镜像到 SD，运行只读存档导入，在 `MONO_AOT_MODE_FULL` 下打开配置的入口程序集（`/Stardew Valley.dll`，烘焙模组则为 `/BakedMods.dll`），然后 `chdir("sdmc:/switch/StardewMAPI-nx")`、`mono_jit_exec` 并干净退出返回 hbmenu。
- **原生运行时补丁（`native/mgruntime/patches/`）**：

  | 补丁 | 用途 |
  | --- | --- |
  | `sdl2-vulkan.patch` | Switch SDL2 驱动：Vulkan WSI 窗口支持、固定的 1920×1080 虚拟显示、`SetWindowResizable` 钩子、拔出底座时不再重置为 1280×720。 |
  | `sdl2-audio.patch` | 1024 帧音频设备周期，SDL 混音器位于核心 2，带界等待的音频变更。 |
  | `sdl2-rumble.patch` | Switch SDL2 摇杆 HID 振动：掌机/No1 风格候选、2 个句柄（回退 1 个）、振幅 0..1、160/320 Hz、能力报告、风格切换时延迟重新初始化、`mg-rumble:` 日志。 |
  | `monogame-switch.patch` | MonoGame DesktopVK Native/SDL 的 Switch 适配（`"mgruntime"` dlshim、Switch 手柄映射、以 `SDL_GetDesktopDisplayMode` 作为 `CurrentDisplayMode`、Design C v2 `SetOutputResolution`/视口缩放）。 |
  | `monogame-rumble.patch` | 针对 `MGP_GamePad_GetCaps`/`MGP_GamePad_SetVibration` 的 `mg-rumble:` 诊断。 |
  | `monogame-buffer-sync.patch` | 为非一致性 CPU→GPU 缓冲区执行 VMA flush，并安全丢弃在途缓冲区（修复 NVK 上的精灵撕裂/闪烁）。 |
  | `monogame-vma-errors.patch` | VMA 错误检查/诊断、staging 清理、减少内存泄漏。 |
  | `monogame-faudio-xact.patch` | 在 `MGA_Buffer_InitializeXact` 中填充 `FAudioBuffer`（XACT 音乐/音效）、修正 ADPCM 时长、`mg-audio:` 诊断。 |

- **MonoGame 托管兼容（`native/monogame-compat/`）**：构建基于 MonoGame 3.8.6.1 的 `MonoGame.Framework.dll`，提供 Stardew 1.6.15 所引用的旧版 3.8.0.1641 API 表面（96 个类型 / 454 个成员）、显示 Design C v2，并在 `patches/monogame-stardew-compat.patch` 中包含 NSP RomFS 流修复（`TitleContainer.OpenStream`/`OpenStreamNoException` 通过 `MG.OpenRead`/`PlatformOpenStreamDirect` 接受 `romfs:/...` 与 `sdmc:/...` 这类 devoptab/绝对路径；兼容 DLL 768,512 B `daf83eba…`）。
- **无 JIT SMAPI（`external/Switch-Smapi`，嵌入式插件）**：SMAPI 4.5.2 分支，具有 `SMAPI_NO_JIT` 构建模式、`IPlatformHost`/`IBakedModCatalog`/`EmbeddedEntry.Run`、`HarmonyPlanRegistry` 以及 AOT 安全的 `0Harmony` 桩外观。主机适配器（`src/StardewMAPI.Nx.Host`）实现 `/switch/StardewMAPI-nx/...` 下以 POSIX 为根的 SD 路径，并保留可选的手柄/振动钩子未设置。Atmosphere `exefs/subsdk9`、`main.npdm` 修补、IPS 生成与 SD 日志引导在此处均停用。
- **离线模组流水线**：分析器兼容性门禁 + 报告（每个门禁 fail/warn/pass、烘焙决策）→ `Patcher`（特性 prefix/postfix/finalizer、`__state`、ref/out 参数、`__instance`/`__result`/`__N`/`___field`；transpiler、动态 `Harmony.Patch` 调用、实例补丁与带 EH 的目标不受支持）→ `Baking` 目录/代理/引导 + 基于 apply 的计划 → `0Harmony` 外观 + `HarmonyPlanRegistry` + 修补版 `Newtonsoft.Json` → AOT。`ContentReaders` 映射全部 333 个 XNB reader 字符串（323 个注册 + 10 个预注册），并解码 DXT1/3/5 字体图集。托管 PNG 模组内容：`StardewMAPI.Nx.ModContent.dll`（支持全部 PNG 颜色类型/位深/过滤器/Adam7/tRNS/DEFLATE，预乘 `Color[]` 与 Skia 一致）由 `stage_bake.sh` 暂存并据 `use-managed-mod-content-images` 修补 `StardewModdingAPI.dll`，因此 NPCMapLocations 的 `assets/buildings.png` 不再需要 `libSkiaSharp`；Analyzer 门禁更新使 NPCMapLocations 3.5.2 为 Green/Bakeable（`MOD_CONTENT_PNG_MANAGED_DECODER` Info、非 PNG 错误），设备端模组运行尚待完成。transpiler/动态 Harmony 已有设计（`docs/research/transpiler-harmony.md`）且 M0 计划契约修复已落地；M1–M5 实现尚待完成。
- **XNB/内容工具（`StardewMAPI.Nx.Xnb`、`StardewMAPI.Nx.SwitchAssets`）**：XNB v5 解析器（LZX/LZ4）、reader/effect 审计、PC 与 Switch Content 差异比较以及可选叠加层规划。

### SD 卡与存档布局

所有运行时数据都位于 NRO/NSP 文件旁边的同一个 SD 文件夹 `/switch/StardewMAPI-nx/`（`sdmc:/switch/StardewMAPI-nx/`，POSIX `/switch/StardewMAPI-nx/...`）中。启动器设置 `HOME=/switch/StardewMAPI-nx/home`（`XDG_*` 位于其下）、`TMPDIR=/switch/StardewMAPI-nx/tmp`，并在 `mono_jit_exec` 之前 `chdir("sdmc:/switch/StardewMAPI-nx")`。`sdmc:/stardew/` 下不会读写任何内容；**未实现旧版 `/stardew` 迁移**（用户已移除旧的移植数据）。官方主机存档仍会在每次启动时从 NAND 以只读方式导入到新的 `Saves` 路径。

```text
sd root (sdmc:)
├── switch/
│   ├── StardewMAPI-nx.nro          # 打包的 NRO（sdcard/switch/StardewMAPI-nx.nro），与数据文件夹同级
│   └── StardewMAPI-nx/
│       ├── Content/                # NRO/SD 模式的 SD Content；NSP 模式仅将 Content/ContentHashes.json 镜像到此（Content 留在 romfs:/Content）
│       ├── Mods/<folder>/          # 模组数据文件（manifest、资源、i18n）；DLL 经 AOT 编译；NSP 将 romfs:/Mods 镜像到此
│       ├── smapi-internal/         # SMAPI 配置/元数据/黑名单/i18n；NSP 将 romfs:/smapi-internal 镜像到此
│       ├── logs/launcher.log       # 启动器/运行时日志（以及 SMAPI-latest.txt）
│       ├── tmp/                    # TMPDIR
│       ├── official-save-data/     # 官方游戏存档数据的只读镜像（switch_saves.c）
│       ├── saves-import/           # 官方存档的可选回退文件夹（例如 DBI/JKSV 备份）
│       ├── mods-builtin.json       # 打包的模组清单（stage_package.sh）
│       ├── version.json            # 包元数据（stage_package.sh）
│       └── home/
│           ├── .config/StardewValley/
│           │   ├── Saves/          # 游戏存档：<farm>_<id>/{SaveGameInfo, <farm>_<id>}
│           │   └── startup_preferences
│           ├── .local/share/StardewValley/ErrorLogs/
│           └── .cache/
```

**官方 Switch 存档导入。** 在 Mono 启动之前，`src/native/switch_saves.c` 枚举主机上 Stardew 的用户存档数据（`0100E65002BB8000` Global、`01009DF004CBC000` Japan），以只读方式打开，镜像到 `sdmc:/switch/StardewMAPI-nx/official-save-data/`，并将包含 `SaveGameInfo` 的文件夹导入到 `sdmc:/switch/StardewMAPI-nx/home/.config/StardewValley/Saves/`。官方 Switch 1.6.15.13 的主存档文件经 zlib 压缩（`78 9C`）；导入器识别 RFC 1950 zlib，将其流式解压到上限 64 MiB 的缓冲区，仅提升通过校验的 XML（`SaveGameInfo` + 主存档），任何解压/格式失败时回退为原始拷贝。已有存档会保留（先导入者优先）；主机存档数据永不写入，导出回主机尚未实现。游戏自身的 `SaveGame.TryReadSaveFile` 也会自动检测首字节 `0x78` 并将流包装为 `Ionic.Zlib.ZlibStream(Decompress)`（hw3 的加载失败是反射读取器缺陷，而非 zlib 文件）；启动器解压器仍作为安全路径保留。zlib 存档*写入器*处理遍已作为可选功能合并（`deb9530`：`compress-saves-zlib` / `--zlib-saves`，约 90 KB 的存档代替约 3 MB，在硬件验证前默认关闭）。

**NSP content-root 工作。** content-root 链路已落地（`e1c66f2`，CLI 接入 `c6e1423`）：GamePatcher 的 `nsp-content-root` 遍改写 `GameRunner..ctor`，从 `STARDEWMAPI_NX_CONTENT_ROOT`（否则 `Content`）选择内容根，并使 `LocalizedContentManager.GetContentRoot()` 返回 `/switch/StardewMAPI-nx/Content`；`stage_patch.sh --content-root [ROOT]`（默认 `romfs:/Content`）启用该遍并在 `patch.json` 中记录 `contentRoot`；`stage_nsp.sh` 将 `Content/` 嵌入 `romfs:/Content` 并在 `nsp-manifest.json` 中记录 `contentRoot`。`build --nsp` 默认将补丁阶段设为 `--content-root romfs:/Content`（可用 `--content-root [ROOT]` 覆盖，或用 `--no-content-root` 退出），且 `doctor` 新增 `nsp-content-root` 检查。启动器检测 `romfs:/Content/ContentHashes.json`，设置 `STARDEWMAPI_NX_CONTENT_ROOT=romfs:/Content` 并将 `ContentHashes.json`、`romfs:/smapi-internal` 与 `romfs:/Mods` 镜像到 SD 的 `sdmc:/switch/StardewMAPI-nx/` 下（保留 `config.json` 等现有用户配置；仅存在于 SD 的文件不受影响），Baking 生成 `/switch/StardewMAPI-nx/Mods/<folder>` 路径。MonoGame 兼容层 `TitleContainer.OpenStream`/`OpenStreamNoException` 现通过 `MG.OpenRead`/`PlatformOpenStreamDirect` 允许 devoptab/绝对路径（`romfs:/...`、`sdmc:/...`）（`4f53613`；新兼容 DLL 768,512 B `daf83eba…`），修复了 NSP RomFS Content 加载错误；一个带官方 Switch 图标（取自用户自有 NSP 的 256×256 JPEG）的 NSP 已构建并通过静态验证（`3dce0294…`）。内嵌 Content 的模组 NSP 也同样构建完成（`109105a9…`，690,424,024 B），其模组 NRO 已在 NeXium 中配合 NPCMapLocations 启动。剩余：带上新 `/switch/StardewMAPI-nx/` 路径 + 性能修复的最终 NSP/模组重建，以及在移除 SD Content 的情况下通过 DBI 在硬件上安装/启动。

---

<a id="layout"></a>

## 仓库结构

```text
StardewMAPI-nx/
├── README.md · README.ru.md · README.uk.md · README.zh.md
├── LICENSE · THIRD_PARTY_NOTICES.md · global.json · StardewMAPI-nx.sln
├── .gitattributes                       # 为 *.sh / *.patch 强制 LF（Docker bash/patch）
├── src/
│   ├── StardewMAPI.Nx.Cli/              # `stardewmapi-nx` CLI + 真实构建编排器
│   ├── StardewMAPI.Nx.Core/             # 游戏发现/校验、模组图、清单解析
│   ├── StardewMAPI.Nx.Analyzer/ (+ .Cli) # Cecil 静态分析、兼容性门禁 + 报告
│   ├── StardewMAPI.Nx.Patcher/ (+ .Cli)  # 离线 Harmony 扫描器/计划/IL 应用器
│   ├── StardewMAPI.Nx.GamePatcher/ (+ .Cli) # 游戏/Newtonsoft IL 遍 + BCL patch-bcl
│   ├── StardewMAPI.Nx.Baking/ (+ .Cli)  # BakedMods 目录、代理集成、引导、主机源码
│   ├── StardewMAPI.Nx.Proxies/ (+ .Cli) # GetApi<T> 扫描器 + 反射代理生成器
│   ├── StardewMAPI.Nx.ContentReaders/ (+ .Cli) # XNB reader 激活 + DXT 解码器（ContentReaders.dll）
│   ├── StardewMAPI.Nx.ModContent/       # 托管 PNG 模组内容解码辅助库（net8.0，无 SkiaSharp）
│   ├── StardewMAPI.Nx.Xnb/ (+ .Cli)     # XNB v5/LZX/LZ4 解析器、内容/effect 审计
│   ├── StardewMAPI.Nx.NativeStubs/ (+ .Cli) # P/Invoke 扫描器 + C 桩生成器
│   ├── StardewMAPI.Nx.Packaging/        # SD 负载 / NRO 打包辅助
│   ├── StardewMAPI.Nx.SwitchAssets/ (+ .Cli) # PC 与 Switch Content 差异 + 叠加层规划
│   ├── StardewMAPI.Nx.Gui/              # WPF 单一入口构建器应用（StardewMAPI.nx.Builder，Windows）
│   ├── StardewMAPI.Nx.Gui.Core/         # 可测试的 GUI 逻辑：预检、参数、日志/阶段解析、设置
│   ├── MonoGame.Framework.Reference/    # 供 ModContent 使用的 CI 回退 Color 引用桩
│   ├── StardewMAPI.Nx.Plugins.Abstractions/ · StardewMAPI.Nx.Plugins.SwitchSmapi/ # 插件主机 + 适配器
│   ├── StardewMAPI.Nx.Host/             # Switch AOT 平台主机（不在 .sln 中；需要真实的 no-JIT SMAPI）
│   └── native/                          # 原生启动器：main.c、switch_saves.c、Makefile、aot_config.ini、shared/、stubs/
├── tests/                               # 14 个 xUnit 测试项目（+ fixtures/StubSmapi，不含游戏文件）
├── scripts/                             # stage_{prepare,patch,bake,aot,link,package,nsp}.sh、build_hacbrewpack.sh、
│                                        # common.sh、aot-trim/、docker/Containerfile.toolchain、nsp/
├── native/                              # mgruntime（DesktopVK+SDL2+FAudio）、monogame-compat、smoke、vk-smoke、hello、xml-probe
├── external/Switch-Smapi/               # git 子模块 — SMAPI 4.5.2 no-JIT 分支 + 0Harmony 外观（固定 c3eaa12）
├── tools/                               # stardewmapi-nx.{sh,ps1} 包装脚本、mtp-tool（Windows Switch MTP 辅助工具）
├── docs/
│   ├── ARCHITECTURE.md                  # 架构与组件职责
│   ├── research/                        # 研究笔记与证据（在 README 文档部分列出索引）
│   ├── plans/2026-12-19-initial-plan.md # 实施清单与启动调试日志
│   └── superpowers/specs/               # 设计规范
└── .github/workflows/ci.yml             # Linux 构建/测试、脚本语法与 --help 冒烟测试、子模块检查
```

| 路径 | 内容 |
| --- | --- |
| `src/` | .NET 11 主机库与 CLI：`Cli`、`Core`、`Analyzer`、`Patcher`、`GamePatcher`、`Baking`、`Proxies`、`ContentReaders`、`ModContent`（net8.0 托管 PNG 辅助库）、`Xnb`、`NativeStubs`、`Packaging`、`SwitchAssets`、`Plugins.*`、`Host`、`Gui` / `Gui.Core`（WPF 构建器 + 可测试核心）、`MonoGame.Framework.Reference`（CI 桩），外加 `src/native/`（Switch 启动器）。 |
| `tests/` | 14 个 xUnit 测试项目，覆盖库/CLI、ModContent、GUI Core、生成代码与运行时探针，以及 fixtures（不含游戏文件）。 |
| `scripts/` | 规范阶段脚本（`stage_prepare`、`stage_patch`、`stage_bake`、`stage_aot`、`stage_link`、`stage_package`、`stage_nsp`）、`common.sh`、`build_hacbrewpack.sh`、`aot-trim/`、`docker/Containerfile.toolchain`、`nsp/`。 |
| `native/` | 原生/运行时启动调试组件：`mgruntime`（DesktopVK + 修补版 SDL2 + FAudio）、`monogame-compat`、`hello`、`smoke`、`vk-smoke`、`xml-probe`。 |
| `external/` | Git 子模块 `Switch-Smapi`（SMAPI 4.5.2 no-JIT 分支 + `0Harmony` 外观，固定 `c3eaa12`）。 |
| `tools/` | CLI 启动包装脚本（`stardewmapi-nx.sh`/`.ps1`）与 `mtp-tool`（Windows Switch MTP 复制/删除辅助工具，包含逐文件递归删除的 `delete-dir`）。 |
| `docs/` | `ARCHITECTURE.md`、`research/` 笔记与证据、`plans/` 清单/启动调试日志、`superpowers/specs/` 设计规范。 |

---

<a id="requirements"></a>

## 环境要求

**参考硬件：** Nintendo Switch V2（Mariko），固件 HOS 23.6.0，CFW UltraNX 3.1 R4（基于 Atmosphere 1.12.3），掌机 1280×720；Stardew Valley 1.6.15.13（Global `0100E65002BB8000` / Japan `01009DF004CBC000`）。开发/测试还在 Windows 上使用 **NeXium** 模拟器及用户自己的转储。

| 要求 | 说明 |
| --- | --- |
| **.NET 11 SDK** | 按 `global.json` 使用 `11.0.101`（`rollForward: latestFeature`）。用于 CLI、库、测试与主机端 CLI。.NET 9 SDK（`9.0.102`）仅存在于工具链镜像中，供 mono-nx ILLink 使用。 |
| **Windows GUI（可选）** | WPF 构建器 `StardewMAPI.nx.Builder` 目标为 `net11.0-windows`，需要 Windows + .NET 11 SDK；CLI 与工具链在 Windows 和 Linux 上均可工作。 |
| **Git + 子模块** | 使用 `--recurse-submodules` 克隆，或在 `external/Switch-Smapi` 内运行 `git submodule update --init --recursive`。 |
| **主机端 Bash** | 主机端阶段（`prepare`、`patch`、`bake`、`package`）是 bash 脚本。Windows 上使用 Git for Windows/MSYS2（CLI 会跳过 WSL 的 `System32` 桩），或设置 `STARDEWMAPI_NX_BASH`。`stage_bake.sh` / 烘焙 `mods-builtin.json` 需要 Python 3。 |
| **Docker 工具链** | 支持 `linux/amd64` 容器的 Docker Desktop/Engine。从 `scripts/docker/Containerfile.toolchain` 构建 `stardewmapi-nx-toolchain:20260219-rel3`：devkitA64 20260219 + devkitPro 工具链、.NET SDK 11.0.101 + 9.0.102、SHA-256 固定的 mono-nx SDK `rel-3`、hacbrewpack v3.05。用于 `aot`、`link`、`nsp`（以及可选的 `bake`）。 |
| **你自己的游戏与模组** | 合法获得的桌面版 Stardew Valley `1.6.15.x` 安装（`Stardew Valley.dll`、`MonoGame.Framework.dll`、`Content/`）以及你想烘焙的模组。不执行 DRM/许可证检查。 |
| **链接输入（开发者启动调试）** | `--inputs-dir` 布局：`mgruntime/{libmgruntime.a,libSDL2.a,libFAudio.a,include/}`（由 `native/mgruntime/build.sh` 构建）、`turbo/{lib/libvulkan.a,stubs/switch_elf_stubs.c}`（来自 turbo-switch-vulkan v2.0 的 Mesa NVK Switch WSI）以及 `vulkan-headers/`。这些构建产物仅存本地，不提交到仓库。 |
| **`prod.keys`（仅 NSP）** | 用户提供的 Switch 主机 `prod.keys`（只读挂载），位于仓库之外；仅检查/记录密钥名称。永不提交、复制或打印。 |
| **可选硬件 / 模拟器** | 用于硬件验证的 CFW Switch（hbmenu 标题接管、用于 NSP 安装的 DBI）；Windows 上的 NeXium 0.1.0 用于快速 NRO 开发循环（无需密钥/固件）。`tools/mtp-tool`（Windows）可无人值守地通过 Switch MTP 设备复制/删除文件。 |

---

<a id="building"></a>

## 构建与运行

> **实验性。** 主机端工具、WPF GUI 与原版 NRO 路径可用，但移植仍处于早期预览阶段：你需要自行构建主机端 CLI/库、构建工具链镜像、提供本地链接输入，并在 Windows/macOS 上运行 Docker。存档加载/保存（含可选的 zlib 写入器）、显示 Design C v2、振动手感以及游戏内模组 UI/PNG 解码的硬件验证尚待完成；SD 路径迁移后的最终 NSP/模组重建以及 NSP 硬件安装仍待完成。

### 1. 主机端构建与测试

```bash
git clone --recurse-submodules https://github.com/DreadLord025/StardewMAPI-nx.git
cd StardewMAPI-nx
git submodule update --init --recursive

dotnet build StardewMAPI-nx.sln --configuration Release
dotnet test StardewMAPI-nx.sln --configuration Release --no-build

# 探测你的机器、游戏安装与工具
dotnet run --project src/StardewMAPI.Nx.Cli -- doctor
dotnet run --project src/StardewMAPI.Nx.Cli -- game inspect \
  --path "C:\Program Files (x86)\Steam\steamapps\common\Stardew Valley"
```

`src/StardewMAPI.Nx.Host` 有意置于解决方案之外；仅当存在真实的 no-JIT `StardewModdingAPI.dll` 时才显式构建它：

```bash
dotnet build src/StardewMAPI.Nx.Host/StardewMAPI.Nx.Host.csproj -c Release
```

解决方案现已包含 WPF 应用 `StardewMAPI.Nx.Gui`（仅限 Windows）与 `StardewMAPI.Nx.Gui.Core`（及其 180 项测试）。在非 Windows 主机上，如果 WPF 应用无法还原/构建，请显式构建/测试 GUI Core 项目。

### 2. 构建并运行 WPF GUI（Windows；可选）

`StardewMAPI.nx.Builder` 是一个基于 `src/StardewMAPI.Nx.Gui.Core` 的单窗口 .NET 11 WPF 应用（`src/StardewMAPI.Nx.Gui`，仅用内置 WPF，无 NuGet 包）。请先构建解决方案/CLI，使 CLI DLL 与辅助工具 CLI 存在：

```powershell
dotnet build src\StardewMAPI.Nx.Gui\StardewMAPI.Nx.Gui.csproj -c Release --nologo
dotnet test tests\StardewMAPI.Nx.Gui.Core.Tests -c Release --nologo
.\src\StardewMAPI.Nx.Gui\bin\Release\net11.0-windows\StardewMAPI.nx.Builder.exe
```

功能一览：

- **表单/选项：** 游戏文件夹、可选模组文件夹、`prod.keys` 路径（仅检查所需密钥名称；永不显示、记录、复制或持久化）、输出与工作文件夹、NSP 与 SD 包/NRO、title ID/名称/作者、版本、图标（默认 `scripts/nsp/icon-256.jpg`）、烘焙模组、ContentReaders、`--zip`、`--fresh`、起始阶段（`--from-stage prepare|patch|bake|aot|link|package|nsp`）、最小模组 AOT、Docker Auto/Force/Disable，以及高级 `--inputs-dir`/镜像/CLI DLL/仓库覆盖项。
- **预检（"Doctor"）：** 15 项只读检查，结果分为 OK/WARN/FAIL/SKIP 并给出具体修复提示——仓库根 + 阶段脚本、.NET 11、CLI DLL + 通过 `build --help` 的能力探测、NSP 支持、content-root 支持、Docker + 固定版本工具链镜像、已构建的 patch/bake 工具 CLI、兼容 MonoGame DLL、no-JIT SMAPI DLL、游戏文件夹、模组文件夹、`prod.keys`（仅名称，位于仓库外）、图标 + `npdm.json`、可写输出/工作目录，以及请求时的 PATH 上 `zip`。
- **构建运行器：** 在设置 `STARDEWMAPI_NX_ROOT` 的情况下启动 `dotnet <stardewmapi-nx.dll> build ...`，实时流式输出 stdout/stderr，将 `info: stage '<name>':` / 失败行解析为阶段标签（`prepare → patch → bake → aot → link → package → nsp`），运行时禁用 Build，**Cancel** 会终止进程树，成功后读取 `<output>/build-manifest.json` 并列出产物 / 启用 **Open output folder**。
- **设置：** 保存到 `%APPDATA%\StardewMAPI-nx\gui-settings.json`（仅表单值）。
- **状态/限制：** WPF 应用可编译，且 `Gui.Core` 有 180 项单元测试（无头；93 项 `LogClassifier` 测试）；在此无头环境中尚未验证交互式 UI 的启动/点击流程。CLI 现已声明支持 `--content-root`/`--no-content-root`（GUI 的 content-root 字段与 NSP 默认值均生效），而 **Full** 模组 AOT 选项在 CLI 声明支持完整 AOT 输入之前保持禁用（当前 CLI 使用最小 AOT 输入）。

### 3. 构建固定版本的工具链镜像

```bash
docker build --platform linux/amd64 \
  -f scripts/docker/Containerfile.toolchain \
  -t stardewmapi-nx-toolchain:20260219-rel3 scripts/docker
```

该镜像没有入口点；阶段以 `/bin/bash /repo/scripts/stage_<name>.sh --workdir /workdir` 方式调用。`hacbrewpack` 在镜像内由固定版本 v3.05 源码构建；如果你使用较旧的镜像，`bash scripts/build_hacbrewpack.sh --workdir "$WORKDIR"` 会将其构建到 `<workdir>/toolchain/hacbrewpack`。

### 4. 使用 CLI 编排器构建原版或带模组的 NRO

示例（Windows/WSL/Linux 上的 bash；`$WORKDIR` 位于仓库之外）：

```bash
REPO="$PWD"
WORKDIR="${XDG_CACHE_HOME:-$HOME/.cache}/stardewmapi-nx"
VERSION="0.1.0-dev"

# 先执行只读计划：校验工具/游戏/模组并打印阶段命令
dotnet run --project src/StardewMAPI.Nx.Cli -- build \
  --game-dir "/path/to/Stardew Valley" \
  --mods-dir "/path/to/Mods" \
  --inputs-dir "$WORKDIR/link-inputs" \
  --workdir "$WORKDIR" \
  --output "$WORKDIR/out" \
  --version "$VERSION" \
  --dry-run

# 实际运行：prepare -> patch -> [bake] -> aot -> link -> package
dotnet run --project src/StardewMAPI.Nx.Cli -- build \
  --game-dir "/path/to/Stardew Valley" \
  --mods-dir "/path/to/Mods" \
  --inputs-dir "$WORKDIR/link-inputs" \
  --workdir "$WORKDIR" \
  --output "$WORKDIR/out" \
  --version "$VERSION" \
  --zip
```

要点：

- 已构建的辅助 CLI 会在 `src/*/Cli/bin/{Release,Debug}/` 下自动发现（请先构建解决方案；现已包含 `ModContent` PNG 解码器及其 `MonoGame.Framework` 引用回退）。兼容版 MonoGame DLL 默认为 `native/monogame-compat/out/MonoGame.Framework.dll`（缺失时请运行 `native/monogame-compat/build.sh`）；除非传入 `--content-readers` 或 `--no-content-readers`，否则会自动生成 `ContentReaders.dll`。
- 在 Windows/macOS 上，`aot`、`link` 与 `nsp` 在 Docker 中运行（`--docker-image stardewmapi-nx-toolchain:20260219-rel3`）；在 Linux 上，若已安装工具链则在主机上运行（`--docker`/`--no-docker` 可覆盖）。`stage_aot.sh` 会自动应用 BCL `patch-bcl` 修复（脚本内 `--bcl-patch`/`--no-bcl-patch`；`aot-manifest.json` 中的 `bclPatch`）。
- `stage_bake.sh` 需要 no-JIT `StardewModdingAPI.dll`（使用 `-p:SMAPI_NO_JIT=true` 从 `external/Switch-Smapi` 构建；`--build-harmony` 构建 `0Harmony` 外观），给定 `--mods-dir` 时自动启用。它会自动检测 `StardewMAPI.Nx.ModContent.dll`，将其暂存到 `aot-inputs/` 并用 `use-managed-mod-content-images` 修补 `StardewModdingAPI.dll`（或传入 `--mod-content-images PATH`）；还会嵌入基于 apply 的 Harmony 计划（`--plan-out`/`--full-plan-out`、`--mods-dir` 所有者）。
- 输出：NRO 位于 `<workdir>/build/link/StardewMAPI-nx.nro`，SD 负载位于 `<output>/sdcard/`，`build-manifest.json`/`package-manifest.json` 位于 `<output>`，阶段日志位于 `<workdir>/logs/`。添加 `--nsp --keys <prod.keys>` 可将 `stage_nsp.sh` 作为第 7 阶段在 `package` 之后运行（见下文）。
- 逐阶段手动运行、确切选项与环境变量，请参见 [`scripts/README.md`](scripts/README.md) 与 [`docs/research/cli-build-pipeline.md`](docs/research/cli-build-pipeline.md)（其中 §6 介绍 NSP CLI）。

### 5. 构建未签名自制程序 NSP（实验性）

`stardewmapi-nx nsp` 通过 `scripts/stage_nsp.sh` 打包已链接的输出（`<workdir>/build/link`：`StardewMAPI-nx.elf`、`romfs/`、`StardewMAPI.nx.nacp`）与 `Content/`。`build --nsp` 在 `package` 之后追加同一阶段；`--from-stage nsp` 仅在现有 workdir 上运行 NSP 阶段。

```bash
# 一条命令完成完整构建 + NSP（添加 --zip 同时生成 SD 与 NSP zip）
dotnet run --project src/StardewMAPI.Nx.Cli -- build \
  --game-dir "/path/to/Stardew Valley" \
  --workdir "$WORKDIR" --output "$WORKDIR/out" --version "$VERSION" \
  --nsp --keys "/path/to/prod.keys" --zip

# 仅 NSP，基于现有链接阶段；--dry-run 打印经 Docker 封装的命令
dotnet run --project src/StardewMAPI.Nx.Cli -- nsp \
  --workdir "$WORKDIR" --output "$WORKDIR/out" --keys "/path/to/prod.keys" \
  --version "$VERSION" --zip

# 仅结构的冒烟 NSP（不含游戏 Content；--no-content）
dotnet run --project src/StardewMAPI.Nx.Cli -- nsp \
  --workdir "$WORKDIR" --output "$WORKDIR/out" --keys "/path/to/prod.keys" \
  --no-content --dry-run --json -
```

- **输出：** `<output>/StardewMAPI-nx-<version>.nsp` + `nsp-manifest.json`（默认 title id `0100535444570000`，默认图标 `scripts/nsp/icon-256.jpg`，默认 Content `<workdir>/build/prepare/game/Content`；日志 `<workdir>/logs/nsp.log`）。使用官方 Switch 图标（通过 `--icon` 取自用户自有 NSP 的 256×256 JPEG）构建的主机端 NSP 为 `3dce0294…`；默认图标仍为 `scripts/nsp/icon-256.jpg`。`--zip` 还会使用标准库 `ZipFile` 写入器写出包含 NSP + `nsp-manifest.json` 的 `<output>/StardewMAPI-nx-<version>-nsp.zip`；SD 包 zip（`stage_package.sh --zip`）仍需要主机 PATH 上有 `zip`。
- **密钥：** `--keys`（或 `STARDEWMAPI_NX_PROD_KEYS` / `STARDEWMAPI_NX_KEYS` / `~/.switch/prod.keys`）必须位于仓库之外；该路径以只读方式挂载（Docker 中为 `/keys/prod.keys:ro`），CLI 从不读取其内容，也不会存入清单，仅检查/记录密钥名称。
- **内容根：** `build --nsp` 默认将 `stage_patch.sh` 设置为 `--content-root romfs:/Content`，使游戏从 NSP 的 RomFS 读取 Content；可用 `--content-root [ROOT]` 覆盖（当内嵌 Content 期望 `romfs` 时，自定义根会给出警告），或用 `--no-content-root` 退出（警告 `[NSP_CONTENT_ROOT_DISABLED]`）。`--content-root` 同样可用于普通 NRO 构建；`--content-root` 与 `--no-content-root` 互斥。`build-manifest.json` 记录 `ContentRoot`；`plan --nsp` 记录默认值。
- **Doctor NSP 检查：** `stardewmapi-nx doctor --workdir "$WORKDIR" --keys "/path/to/prod.keys" [--content-dir <dir>] [--output <dir>]` 报告 `nsp-files`、`nsp-toolchain`、`nsp-hacbrewpack`、`nsp-keys`、`nsp-content`、`nsp-output` 与 `nsp-content-root`（读取 `<workdir>/build/patch/patch.json`：当 `contentRoot.mode=romfs` 时为 OK，否则 WARN；只读 OK/WARN/SKIP，永不致命）。
- **Docker：** 在 Windows/macOS 上，`nsp` 默认将 `stage_nsp.sh` 封装在 `stardewmapi-nx-toolchain:20260219-rel3` 中（`--no-docker` 可改用主机）。由 `Containerfile.toolchain` 构建的镜像包含 hacbrewpack v3.05；若使用较旧的镜像，请运行一次 `bash scripts/build_hacbrewpack.sh --workdir "$WORKDIR"`，使 `<workdir>/toolchain/hacbrewpack` 存在。
- **当前限制：** content-root 链路与 RomFS `TitleContainer` 修复均已就位；一个内嵌 Content 且带官方 Switch 图标的主机端 NSP 已构建并通过静态验证（`3dce0294…`），较早的端到端 NSP 为 678,531,800 B，hactool NPDM/IVFC GOOD。仍待完成：带上新 `/switch/StardewMAPI-nx/` 路径 + 性能修复的最终 NSP 重建、一次真实的 CLI 驱动容器内 NSP 构建，以及在移除 SD Content 的情况下在硬件上通过 DBI 安装/启动。CLI 选项已通过 dry-run/伪脚本测试与 doctor 检查验证（117 项 CLI 测试）。直接 `docker run ... stage_nsp.sh` 的用法仍记录在 [`scripts/README.md`](scripts/README.md) 中。

### 6. 部署与运行

**NRO（当前已验证路径）：**

1. 使用 `tools/mtp-tool`（包含逐文件递归删除的 `mtp-tool delete-dir`；DBI 会中止文件夹删除）或读卡器复制 SD 负载（`<output>/sdcard/` → SD 根目录）。打包布局将 NRO 放在 `/switch/StardewMAPI-nx.nro`，所有运行时数据放在 `/switch/StardewMAPI-nx/` 下（`Content/`、`Mods/`、`smapi-internal/`、`logs/`、`tmp/`、`home/`、...）。NRO 构建请在 SD 卡上保留 `/switch/StardewMAPI-nx/Content/`（3,561 个文件，约 561 MB）。
2. 在 Switch 上，从 **hbmenu 的标题接管 / 全内存模式** 启动（在选择 hbmenu 时按住 **R**，或选择标题接管选项）。该 NRO 需要完整的应用程序内存配置；applet 模式不够用。
3. 首次启动耗时适中：Content 从 SD 加载，启动器创建 `/switch/StardewMAPI-nx/home`，存档导入运行，游戏进入标题界面。日志：`sdmc:/switch/StardewMAPI-nx/logs/launcher.log`；游戏错误：`sdmc:/switch/StardewMAPI-nx/home/.local/share/StardewValley/ErrorLogs/`。未实现旧版 `/stardew` 迁移。
4. 完成后从 SD 卡移除测试构建/日志。NeXium 开发循环中，每次启动前请删除过期缓存的 `<homebrew_dir>/<name>.nro`（打补丁的二进制为 `<NEXIUM_DATA_ROOT>/NRO/<name>.nro`，原版 0.1.0 为 `%APPDATA%\NeXium\NRO\<name>.nro`），否则会提供旧的 RomFS 副本。

**NSP（实验性）：**

1. 在 CFW Switch 上打开 **DBI** 并使用其 MTP 响应器：`5: SD Card install` 或 `6: NAND install`，然后将 `.nsp` 拖入 DBI 的 Explorer 窗口（或将其复制到 SD 卡并从 DBI → Browse SD Card 安装）。UltraNX 3.1 R4 自带签名补丁（`sys-patch`）；未签名自制程序 NSP 需要签名补丁才能启动。请勿在非 CFW 主机上安装。
2. 安装后的游戏会作为完整 Application 从主菜单启动。请在 `launcher.log` 中核对 `NSP romfs Content detected` / `STARDEWMAPI_NX_CONTENT_ROOT=romfs:/Content` 行；存档/日志仍保留在 SD 卡的 `/switch/StardewMAPI-nx/home/...` 与 `/switch/StardewMAPI-nx/logs/` 下。

**CLI 快速示例：**

```bash
# 只读检查
stardewmapi-nx doctor --game "<path-to-Stardew-Valley>"
stardewmapi-nx game inspect --path "<path-to-Stardew-Valley>" --mods "<path-to-Mods>" --json
stardewmapi-nx mods validate --mods "<path-to-Mods>"
stardewmapi-nx analyze --mods "<path-to-Mods>" --assembly "<mod.dll>" --json
stardewmapi-nx plugin probe switch-smapi --switch-smapi-bin "<dir-with-compat-dlls>"
stardewmapi-nx plan --game "<path-to-Stardew-Valley>" --mods "<path-to-Mods>" --renderer vulkan --json

# 独立的分析器报告（Markdown/text/JSON：stardewmapi-nx.analyzer-report/1）
dotnet run --project src/StardewMAPI.Nx.Analyzer.Cli -- analyze "<mod.dll>" --report "<out>/mod-report.md" --format markdown
```

---

<a id="legal"></a>

## 法律与所有权

- **本仓库不包含任何专有材料。** StardewMAPI-nx 不包含也不分发 Stardew Valley 游戏文件/资源、模组二进制文件、Nintendo SDK、Sickhead BRUTE、NVN、主机密钥（`prod.keys`/`title.keys`）、固件或游戏/NSP 转储。`.gitignore` 会阻止转储、密钥、NSP、NRO 与构建产物。
- **仅限用户提供的输入。** 你必须自行提供合法获得的桌面版 Stardew Valley 1.6.15.x 副本、你自己的模组、来自你自己转储的任何 Switch 资源叠加层，以及——用于 NSP 打包的——你自己的 `prod.keys`（存放在仓库之外并以只读方式挂载）。本工具不执行任何 DRM 或许可证检查。
- **个人使用。** 构建出的 NRO/NSP 包含你的游戏内容，责任由你自负；请勿再分发。本项目仅用于对你拥有的游戏进行合法的个人使用。
- **NSP 需要自制程序环境。** 未签名 NSP 只能在已启用 CFW/自制程序的主机上启动（测试基线：带签名补丁的 UltraNX 3.1 R4）；`prod.keys` 仅用于构建/校验 NSP 容器，永不复制或打印。
- **许可证。** 原创代码与文档采用 MIT（见 [`LICENSE`](LICENSE)）。第三方组件保留各自许可证：子模块中附带的上游 SMAPI 快照为 LGPL-3.0，`0Harmony`/Harmony 为 MIT，mono-nx 辅助代码为 MIT，inih 为 BSD-3-Clause，hacbrewpack 为 GPL-2.0，其他见 [`THIRD_PARTY_NOTICES.md`](THIRD_PARTY_NOTICES.md)。以上不构成法律意见。
- **不修改官方游戏。** 本项目从桌面游戏构建独立的可执行文件；它不会修改、注入官方 Switch 游戏，也不会向其中加载模组。

---

<a id="roadmap"></a>

## 路线图与已知限制

**进行中 / 下一步：**

1. **硬件验证批次** —— 在 Switch V2 上启动当前统一 NRO（`947e4463…`，hw4 AOT + 振动库）并验证：加载新存档（纯 XML）与导入的官方存档，重新保存并重新加载（`ErrorLogs`/`launcher.log`）；在窗口化/无边框/全屏 HD/全屏 Full HD 下验证显示 Design C v2（720p/1080p 输出、1280↔1920 实时切换、`startup_preferences`）；掌机 Joy-Con 与底座 Pro Controller 的振动手感。存档加载 BCL 修复（4 处正确性修改；桌面探针可加载两份真实存档）、存档/加载性能 BCL 元数据缓存（7 处修改，约 407k→约 4k 次查找，输出逐字节一致，`eb12b2f`；可选的 `save-timing` 诊断处理遍已就绪）与振动 SDL2 HID 修复均已合并；硬件验证（含存档/加载计时）尚待完成。zlib 压缩存档**写入器**处理遍已作为可选功能合并（`deb9530`：`compress-saves-zlib` / `--zlib-saves`，约 90 KB 存档，默认关闭；读取器已自动识别 zlib），尚需硬件验证。
2. **振动手感调校** —— 在硬件上确认执行器手感（NeXium 仅验证 IPC cmd 203/0/206）；必要时调校振幅（0..1）/固定 160/320 Hz 映射；验证拔出/重新插入底座与手柄切换会触发延迟重新初始化。GameCube ERM 马达不在范围内；Stardew 的直接 `GamePad.SetVibration` 路径无需 SMAPI `Rumble` 主机钩子即可工作。
3. **设备端模组端到端** —— 模组端到端链路已落地（`a3998b4`）：托管 PNG 解码器 `StardewMAPI.Nx.ModContent`（312 项测试；71/71 个用例与 Skia 逐字节一致）、`use-managed-mod-content-images` 处理遍、ILLink 参数名元数据 + SMAPI.Toolkit 元数据根、暂存 ModContent 辅助 DLL 时默认排除 `SkiaSharp.dll`、移除 `stage_bake` 的 BOM。NPCMapLocations 3.5.2 模组 NRO（266,351,552 B `86b942dc…`；81 个模块，CALL26 余量 2.53 MiB）已在 NeXium 中启动（`Loaded 1 mods`，NPCMapLocations 在标题界面加载，60 Hz，0 错误），模组 NSP 也已构建（690,424,024 B `109105a9…`）。下一步：硬件启动，验证游戏内模组 UI/PNG 解码（地图叠加层），然后验证一个使用 Harmony 的模组；在 SD 路径迁移后重建最终产物；为 TMX 模组保留针对 TMXTile 序列化类型的 ILLink 保留描述符。
4. **NSP 端到端** —— `nsp`、`build --nsp`、content-root 遍 + CLI 接入、启动器镜像、`nsp-content-root` doctor 检查以及 RomFS `TitleContainer` devoptab 修复（`4f53613`，兼容 DLL 768,512 B `daf83eba…`）均已落地；带官方 Switch 图标的主机端 NSP 已构建并通过静态验证（`3dce0294…`）。剩余：带上新 `/switch/StardewMAPI-nx/` 路径 + 性能修复的最终 NSP 重建、一次真实的 CLI 驱动容器内 NSP 构建，然后在移除 SD Content 的情况下在硬件上完成 DBI 安装 + 主菜单启动。可选 `.nsz`。
5. **Transpiler / 动态 Harmony / EH 目标** —— 设计已交付于 [`docs/research/transpiler-harmony.md`](docs/research/transpiler-harmony.md)；M0 计划契约修复已落地（`e25224f`；见 [`plan-contract-fixes.md`](docs/research/plan-contract-fixes.md)）：在 `Patcher apply` 之后嵌入基于 apply 的计划、`Owner` = 清单 UniqueID（`ModOwnerResolver --mods-dir`）、嵌套类型 `+` 规范化以及确定性排序（Patcher 34 / Baking 78 项测试）。实现里程碑 M1–M5（使用真实 Harmony 2.3.3 的离线 transpiler 主机、EH 感知注入器、外观面、动态站点求值器）仍待完成；当前 Patcher 仅处理特性 prefix/postfix/finalizer。
6. **GUI 打磨** —— WPF 构建器（`StardewMAPI.nx.Builder`）与 Core 已进入 `main`（CI 已用 `EnableWindowsTargeting` 修复）；日志视图左/顶对齐并通过 `LogClassifier` 按状态着色（`c19f680`，93 项分类器测试 / 180 项 `Gui.Core` 测试）。在 Windows 桌面上验证交互式 UI，可选地为 NSP 输出将 `ContentRoot` 预填为 `romfs:/Content` / 添加 `--no-content-root` 开关，并在 CLI 声明支持后启用 **Full** 模组 AOT 选项。
7. **其余运行时加固** —— 委托/反射审计已完成（[`docs/research/aot-delegate-sites.md`](docs/research/aot-delegate-sites.md)）：五个委托注册表（`TokenParser`、`GameStateQuery`、`Event`、`ItemQueryResolver`、`TriggerActionManager`）、`StaticDelegateBuilder` 或 BmFont 均无需游戏 IL/BCL 修复；残余风险为模组路径的 `TMXTile` 裁剪成员（TMX 模组）、潜在的泛型 `GeneratedApiProxyRuntime.InvokeMethod`、特殊 Newtonsoft 泛型、仅限联机/多人模式的 `NetRefTypes` 泛型以及 23 个被跳过的泛型包装器。剩余工作：**系统屏幕键盘**（游戏内打字可用）；NeXium 视觉验证有限（其中不支持 NVK compute 纹理上传），因此画面/FPS 检查需要真实硬件；底座/VI 缩放检查；发布检查点/产物、Containerfile 重建以及待完成修复后的最终文档整理。

**设计上的已知限制：**

- 无 JIT/解释器：依赖 `Reflection.Emit`、动态 Harmony 补丁、不支持的桌面 API 或原生桌面库的模组会被标记/拒绝；更改模组需要重新构建。
- 仅支持 SMAPI/Harmony 模式的一个精选子集：通过 `Patcher` 支持静态特性 prefix/postfix/finalizer（transpiler、动态 `Harmony.Patch` 与实例/EH 目标已设计或被门禁拦截但尚未实现）。NPCMapLocations 3.5.2（纯 SMAPI，无 Harmony）是首个真实测试对象；其 PNG 加载由托管解码器处理，分析为 Green/Bakeable，且模组 NRO 已在 NeXium 中以 `Loaded 1 mods` 启动（游戏内 UI/硬件尚待完成）。托管解码器仅支持 PNG（`.png` 中的非 PNG 数据会以 SMAPI 的无效 PNG 错误被拒绝）。
- 分析器门禁是静态 IL 启发式（不做数据流/反射发现）；通过门禁的模组仍可能在后续烘焙/编译/运行时失败，且分析器 CLI 在 Fail/Warn 时退出码仍为 0——请检查报告/判定。
- WPF GUI 仅限 Windows，目前仅通过无头编译验证（无交互式 UI 自动化）；`--content-root` 已获 CLI 支持（可选；`--nsp` 默认 `romfs:/Content`），而 Full 模组 AOT 输入在 CLI 标志存在之前保持禁用。
- NSP 文件包含基于用户自有副本构建的游戏内容，不属于发布产物；content-root 遍、CLI 接入与 RomFS `TitleContainer` 修复均已存在，且一个内嵌 Content 的 NSP 已构建并通过静态验证，但带上 `/switch/StardewMAPI-nx/` 路径的最终重建与硬件安装/启动测试仍待完成。
- AOT 委托/反射审计发现默认单人路径无需修复；模组路径的残余项（TMX 模组所需的 `TMXTile` 裁剪模型成员、泛型 API 代理调用、特殊 Newtonsoft 泛型）以及多人联机网络代码的泛型仍属已记录的风险。
- 官方 Switch 版本使用 sgen XML 序列化器；我们的移植使用反射序列化器路径，因此需要 BCL `System.Private.Xml.dll` 修复（现为 4 处正确性修改（写入器 + 读取器 R1/R2/R3）加 7 处元数据缓存性能修改）才能完整支持存档/读档。修复后加载器的硬件往返/计时、可选的 zlib 存档写入器以及 `save-timing` 诊断仍待完成。

---

<a id="docs"></a>

## 文档

**项目文档**

- [架构](docs/ARCHITECTURE.md) —— 组件、流水线、运行时栈、约束。
- [初始计划与启动调试日志](docs/plans/2026-12-19-initial-plan.md) —— 阶段清单与最新已验证的硬件结果。
- [系统设计](docs/superpowers/specs/2026-12-19-stardewmapi-nx-design.md) —— 目标、非目标、约束。
- [第三方声明](THIRD_PARTY_NOTICES.md) —— 许可证与上游链接。
- [分支与上游项目](docs/FORKS.md) —— 我们发布的基础分支（`DreadLord025/mono-nx`、`DreadLord025/dotnet_runtime`）、改动内容与原因，以及署名。
- [构建脚本 README](scripts/README.md) —— 每个阶段脚本、选项、清单与退出码。
- [WPF GUI README](src/StardewMAPI.Nx.Gui/README.md) —— `StardewMAPI.nx.Builder` 表单、预检项、构建运行器与设置。
- [原生启动器 README](src/native/README.md) · [mgruntime README](native/mgruntime/README.md) · [monogame-compat README](native/monogame-compat/README.md) · [mtp-tool README](tools/mtp-tool/README.md)

**研究笔记（`docs/research/`）—— 关键文档**

- **运行时启动调试：** [`vanilla-nro-bringup-v5.md`](docs/research/vanilla-nro-bringup-v5.md)（标题界面渲染循环、ContentReaders、DXT 字体） · [`vanilla-nro-bringup-v4.md`](docs/research/vanilla-nro-bringup-v4.md) · [`aot-trampolines.md`](docs/research/aot-trampolines.md) · [`aot-stage-hardening.md`](docs/research/aot-stage-hardening.md) · [`stardew-aot-spike.md`](docs/research/stardew-aot-spike.md)
- **硬件缺陷：** [`hw-defect-audio.md`](docs/research/hw-defect-audio.md) · [`hw-defect-ui-scaling.md`](docs/research/hw-defect-ui-scaling.md)（v1 UI/世界缩放 + v2 Design C 720p 默认/可选 Full HD） · [`hw-defect-rumble.md`](docs/research/hw-defect-rumble.md)（SDL2 Switch HID 振动根因 + 修复；NeXium 底座/掌机 PASS，硬件手感尚待确认） · [`aot-runtime-hazards.md`](docs/research/aot-runtime-hazards.md) · [`aot-delegate-sites.md`](docs/research/aot-delegate-sites.md)（委托/反射审计：默认单人路径无需修复；模组路径 TMX/代理残余项）
- **存档：** [`xml-save-crash.md`](docs/research/xml-save-crash.md)（写入器 NRE + BCL `patch-bcl` + §7 补充） · [`xml-load-crash.md`](docs/research/xml-load-crash.md)（加载失败：读取器 R2/R3 AmbiguousMatch + 集合物化缺陷、4 处修改的 BCL 补丁、桌面探针、hw4 NRO、zlib 读写分析） · [`switch-save-compat.md`](docs/research/switch-save-compat.md)（官方存档布局、只读导入、zlib 解压补充） · [`zlib-saves.md`](docs/research/zlib-saves.md)（`compress-saves-zlib` / `--zlib-saves` 可选写入器、约 90 KB 存档、硬件完成前默认关闭） · [`save-load-performance.md`](docs/research/save-load-performance.md)（BCL 元数据缓存性能补丁 7 处修改、约 407k→约 4k 次查找、可选的 `save-timing` 处理遍；硬件计时尚待完成） · [`xmlserializer-aot.md`](docs/research/xmlserializer-aot.md)
- **分析器、模组与 SMAPI：** [`analyzer-gates.md`](docs/research/analyzer-gates.md)（门禁、烘焙决策、Markdown/text/JSON 报告；NPCMapLocations Green/Bakeable、PNG Info + 非 PNG 图像错误） · [`mod-content-images.md`](docs/research/mod-content-images.md)（托管 PNG 解码器 `StardewMAPI.Nx.ModContent`、Skia 一致性、`use-managed-mod-content-images` 遍 + `stage_bake` 接入） · [`plan-contract-fixes.md`](docs/research/plan-contract-fixes.md)（基于 apply 的 Harmony 计划、清单 UniqueID 所有者、嵌套 `+` 名称） · [`transpiler-harmony.md`](docs/research/transpiler-harmony.md)（离线 transpiler、动态 Harmony、EH 目标的设计；M0 已落地，M1–M5 待完成） · [`mod-bake-stage.md`](docs/research/mod-bake-stage.md) · [`baked-mod-catalog.md`](docs/research/baked-mod-catalog.md) · [`mods-link-budget.md`](docs/research/mods-link-budget.md)（81 模块模组 NRO、ILLink 参数名 / SMAPI.Toolkit 元数据根、SkiaSharp 默认排除、NeXium 启动） · [`getapi-proxies.md`](docs/research/getapi-proxies.md) · [`harmony-stub-facade.md`](docs/research/harmony-stub-facade.md) · [`smapi-nojit-implementation.md`](docs/research/smapi-nojit-implementation.md) · [`smapi-bootstrap.md`](docs/research/smapi-bootstrap.md) · [`real-mod-test-subject.md`](docs/research/real-mod-test-subject.md)
- **修补与内容：** [`game-patcher-v2.md`](docs/research/game-patcher-v2.md) · [`content-readers.md`](docs/research/content-readers.md) · [`native-stubs.md`](docs/research/native-stubs.md) · [`xnb-effects-audit.md`](docs/research/xnb-effects-audit.md) · [`switch-assets-input.md`](docs/research/switch-assets-input.md)
- **渲染与平台：** [`monogame-mgruntime-build.md`](docs/research/monogame-mgruntime-build.md) · [`monogame-managed-compat.md`](docs/research/monogame-managed-compat.md) · [`monogame-smoke-ladder.md`](docs/research/monogame-smoke-ladder.md) · [`monogame-vulkan.md`](docs/research/monogame-vulkan.md) · [`vk-smoke-nro.md`](docs/research/vk-smoke-nro.md) · [`hello-aot-nro.md`](docs/research/hello-aot-nro.md) · [`native-launcher.md`](docs/research/native-launcher.md) · [`mono-nx.md`](docs/research/mono-nx.md) · [`nexium.md`](docs/research/nexium.md) · [`nexium-memory.md`](docs/research/nexium-memory.md)
- **打包与流水线：** [`nsp-packaging.md`](docs/research/nsp-packaging.md) · [`nsp-implementation.md`](docs/research/nsp-implementation.md) · [`nsp-romfs-stream-fix.md`](docs/research/nsp-romfs-stream-fix.md)（TitleContainer devoptab/romfs 路径修复、兼容 DLL `daf83eba…`、带官方图标的主机端 NSP `3dce0294…`） · [`cli-build-pipeline.md`](docs/research/cli-build-pipeline.md)（构建编排器；§6 NSP CLI、`build --nsp`、doctor NSP 检查、`--zip`） · [`toolchain-layout.md`](docs/research/toolchain-layout.md) · [`ci.md`](docs/research/ci.md)（CI 工作流；WPF/ModContent 修复见提交 `7b7e9da`/`7ff5787`）

---

<a id="license"></a>

## 许可证

StardewMAPI-nx 采用 **[MIT 许可证](LICENSE)** 发布（Copyright © 2026 DreadLord025）。

MIT 许可证仅覆盖**本仓库的原创代码和文档**。第三方组件保留各自许可证——特别是子模块中附带的上游 SMAPI 源码采用 LGPL-3.0。分发构建出的二进制文件前请阅读 [`THIRD_PARTY_NOTICES.md`](THIRD_PARTY_NOTICES.md)。以上不构成法律意见。

该许可证**不授予**任何与 Stardew Valley、第三方模组、Nintendo 软件、主机密钥或游戏转储相关的权利。你必须自行提供合法获得的游戏副本。

---

<a id="credits"></a>

## 致谢、鸣谢与免责声明

**特别感谢所有原作者：**

- **Eric "ConcernedApe" Barone** 与 Stardew Valley 团队 —— 创作了 Stardew Valley。
- **Pathoschild 与 SMAPI 贡献者** —— 带来 SMAPI、其工具包、文档与模组生态。
- **jackson-72811** —— 创建了最初的 Switch-Smapi 项目，本移植由此起步。
- **Sickhead Games** —— MonoGame 主机移植与 BRUTE（官方 Switch 版本使用 BRUTE；本项目不使用其专有工具）。
- **MonoGame 团队** —— 提供 MonoGame 与 DesktopVK/Vulkan 后端。
- **Atmosphere-NX 与 UltraNX（redraz）** —— 提供用于硬件验证的 CFW/自制程序生态。
- **devkitPro、libnx、switch-tools、Mesa / NVK、SDL2 与 FAudio 贡献者** —— 提供开源自制程序工具链。
- **Andreas Pardeike (pardeike) 与 Harmony / MonoMod 贡献者** —— 提供 Harmony 与运行时修补。
- **exelix11 (mono-nx、dotnet_runtime 的 libnx 移植) 与 JohnUzoka (mono-nx / terrabuilder-nx)** —— 证明 .NET 游戏可通过 Mono AOT 在 Switch 自制程序上运行；我们发布的基础分支是 [`DreadLord025/mono-nx`](https://github.com/DreadLord025/mono-nx)（[exelix11/mono-nx](https://github.com/exelix11/mono-nx) 的分支，分支 `switch-improvements`/`master` @ `18b0df1`）与 [`DreadLord025/dotnet_runtime`](https://github.com/DreadLord025/dotnet_runtime)（[exelix11/dotnet_runtime](https://github.com/exelix11/dotnet_runtime) 的分支，libnx 分支未改动，`FORK_NOTES.md` 位于 `fork-docs` @ `3c10796a7`）；见 [docs/FORKS.md](docs/FORKS.md)。
- **StardewModders (mod-reference-assemblies)** —— 提供可发布的引用程序集。
- **NeXium 模拟器开发者** —— 提供开发循环所用的开源 Switch 模拟器。
- **rlaphoenix (hacBrewPack)** 与 **SciresM (hactool)** —— 提供 NSP 打包与校验工具。
- Stardew Valley 与 Switch 自制程序社区的所有模组作者、测试者与贡献者。

位于 [`external/Switch-Smapi`](external/Switch-Smapi) 的 **Switch-Smapi 分支** 固定于 [`DreadLord025/Switch-Smapi`](https://github.com/DreadLord025/Switch-Smapi)（`c3eaa12`），作为嵌入式插件使用（SMAPI 4.5.2 no-JIT 兼容层、`0Harmony` 外观、模组语义），而非 Atmosphere 引导模块。

**免责声明：** Stardew Valley 为其各自所有者的商标。Nintendo Switch 为 Nintendo 的商标。StardewMAPI-nx **与 ConcernedApe、SMAPI 团队、Sickhead Games、Nintendo 或 devkitPro 没有关联、未获其赞助或认可**。本工具不包含也不支持专有 SDK、泄露软件、游戏文件或绕过许可证检查。你必须自行提供合法获得的游戏副本；禁止分发游戏文件或重新构建的游戏二进制文件。
