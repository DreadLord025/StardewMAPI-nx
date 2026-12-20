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
> **早期预览——截至 2026-12-21 的开发状态（`main` @ `bf78187`）。** 主机端构建器/CLI 与原版 Mono AOT 运行时均已真实可用，但移植尚未完成。
>
> **目前可用：** `stardewmapi-nx` 主机端 CLI 与 `build` 编排器；统一原版 AOT NRO 可在真实 Switch V2 上启动至标题界面并进入新农场；音频已修复并通过硬件验证；UI/世界缩放已在 4 种显示模式中修复 3 种；存档写入可用，已修复 .NET 9/BCL 反射 `XmlSerializer` 写入器缺陷（GamePatcher 处理遍 + `stage_aot.sh` 中自动执行的 `patch-bcl`）；官方 Switch 存档由启动器以只读方式导入，经 zlib 压缩的主存档文件可解压；未签名自制程序 NSP 打包已有原型；模组烘焙、API 代理与 `0Harmony` 外观已通过主机端测试，82 模块模组 NRO 可在 NeXium 中启动。
>
> **仍在进行 / 已知损坏：** 存档**加载**对所有存档均失败（修复进行中）；全屏 + HD 模式与计划中的 720p 默认渲染仍在推进中；振动无输出（修复进行中）；设备端模组执行、NSP content-root 加载以及 NSP 在硬件上的安装/启动尚待完成；单一入口 GUI 构建器尚未进入 `main`。参见[状态](#status)与[路线图](#roadmap)。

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

---

<a id="status"></a>

## 状态

> **当前阶段：** 阶段 2（运行时启动调试）与阶段 3（离线 SMAPI 烘焙）正在进行；原版运行时已越过首次硬件启动调试，而存档加载、一种显示模式、振动以及端到端模组/NSP 仍待完成。

### 目前可用的部分

| 领域 | 状态 | 说明 |
| --- | --- | --- |
| **主机端构建器与 CLI** | ✅ 可用 | .NET 11 解决方案（`StardewMAPI-nx.sln`）、`stardewmapi-nx` CLI、12 个测试项目（700+ 项测试）。`build` 运行真实的阶段链，带各阶段日志与 `build-manifest.json`，并在 Windows/macOS 上用 Docker 封装 AOT/链接。CI（GitHub Actions）在 Linux 上构建/测试并检查脚本；CI 中不含游戏文件或硬件。 |
| **硬件上的原版 AOT NRO** | ✅ 可用 | 可在真实 **Switch V2（Mariko，HOS 23.6.0，UltraNX 3.1 R4，掌机 1280×720）** 上启动至标题界面并进入新农场：画面、手柄/方向键输入、菜单与脚本 NPC 对话均正常。统一原版 NRO（`StardewMAPI-nx-vanilla-unified.nro`，234,922,704 B，SHA-256 `f9ad8d51…a27b4c6`）为当前基线。 |
| **音频** | ✅ 已修复，通过硬件验证 | 根因在 MonoGame 的 FAudio 后端：`MGA_Buffer_InitializeXact` 从未填充 `FAudioBuffer`，导致所有 XACT wave-bank 音效都混音为静音。`native/mgruntime/patches/monogame-faudio-xact.patch` 补上了填充（并修复 ADPCM 时长、增加 `mg-audio:` 诊断）；`sdl2-audio.patch` 增加 1024 帧设备周期并将 SDL 混音器放到核心 2。首个非零混音已在 NeXium 中验证；标题音乐/音效已在硬件上验证。 |
| **UI/世界缩放与窗口模式** | 🟡 4 种模式中已修复 3 种 | 1920×1080 虚拟显示修复已合并（`sdl2-vulkan.patch`、`monogame-switch.patch`、`monogame-stardew-compat.patch`）：Stardew 以 1920×1080 逻辑像素渲染，因此 UI 与世界呈现预期比例。硬件结果：**窗口化 Full HD、窗口化 HD 与全屏 Full HD** 均正确；**全屏 HD 仍然损坏**。用户决定：默认渲染 **720p**，可选 Full HD——该 720p 默认仍在实现中。 |
| **存档写入** | ✅ 已在流水线中修复 | 首次保存崩溃是真正的 .NET 9 BCL 反射 `XmlSerializer` 缺陷（`ReflectionXmlSerializationWriter.WriteStructMethod` 以 `DeclaredOnly` 查找 `ShouldSerialize*`，而 `Item.ShouldSerializeparentSheetIndex` 是继承的）。已通过 GamePatcher 处理遍 `add-item-should-serialize-overrides`（46 个具体 `Item` 类型）**以及** 对 SDK `System.Private.Xml.dll` 的 `patch-bcl`（写入器标志 62→60，读取器 `ResolveAddMethod`）修复。`stage_aot.sh` 在其默认 `auto` 模式下自动应用 BCL 补丁，并记录到 `aot-manifest.json`（`bclPatch`）。桌面探针：19/19 个物品可序列化并可往返，XML 与动态序列化器完全一致。 |
| **存档加载** | ❌ 损坏；修复进行中 | 统一 NRO 的硬件测试显示**所有存档的加载均失败**；根因仍在调查中（mono-nx 上的存档加载反射/`SaveGame` 路径）。BCL 读取器的 `AmbiguousMatchException` 补丁已在流水线中，但完整存档加载尚未在硬件上验证。 |
| **官方 Switch 存档导入** | ✅ 硬件导入已验证；zlib 补充尚待硬件复测 | 启动器以**只读**方式打开官方游戏的存档数据，将其镜像到 SD，并把 `SaveGameInfo` + 主存档复制到游戏的 saves 文件夹（先导入者优先；主机数据永不写入）。硬件运行已确认只读挂载与导入。官方 Switch 1.6.15.13 以 zlib 压缩主存档文件（`78 9C`），而 `SaveGameInfo` 保持纯 XML；`switch_saves.c` 现可识别 RFC 1950 zlib 并解压（64 MiB 上限，回退原始拷贝，仅提升通过校验的 XML 输出）。已针对真实的官方文件完成主机端测试、链接测试并在 NeXium 中启动；硬件复测尚待进行。回退文件夹：`sdmc:/switch/StardewMAPI-nx/saves-import/`。 |
| **NSP 打包** | 🟡 原型已通过主机端验证 | `scripts/stage_nsp.sh` 使用 hacbrewpack v3.05 构建内嵌 Content 的未签名自制程序 NSP（`elf2nso` → `npdmtool` → `nacptool` → RomFS → `hacbrewpack` → PFS0/hactool 校验）。端到端主机端构建：678,531,800 B NSP，NPDM/IVFC GOOD；计划在带签名补丁的 CFW 主机上通过 DBI 安装（尚未在硬件上安装/启动）。仍待完成：游戏 `nsp-content-root` IL 遍 + `--content-root`、CLI 的 `nsp`/`build --nsp` 接入、RomFS `smapi-internal`/`Mods` 对齐、硬件安装/启动。 |
| **模组烘焙、代理与 Harmony** | 🟡 已通过主机端测试；设备端运行尚待完成 | 无 JIT 的 SMAPI 分支、离线 Patcher（prefix/postfix/finalizer）、GamePatcher 遍（12 个）、`Baking`（`BakedModCatalog.g.cs`、`BakedMods.csproj`、可执行引导）、`Proxies`（`GetApi<T>` 代理）、`ContentReaders`（333/333 XNB reader 字符串；DXT1/3/5 字体图集）以及 AOT 安全的 `0Harmony` 桩外观均可在主机端工作。NPCMapLocations 3.5.2 已端到端烘焙。Extras + ContentReaders 的 AOT 链接产物为 **82 模块 NRO**（268,237,676 B，SHA-256 `147a40da…511e`），可在 NeXium（打补丁堆的二进制）中以 60 Hz、0 错误启动。模组在硬件上实际加载与运行尚未验证；链接预算紧张。 |
| **振动** | ❌ 无输出；修复进行中 | Switch/SDL2 振动未生效（原版 SDL2 Switch 驱动报告不支持振动，且 SMAPI 主机未设置振动钩子）。原生振动桥接正在开发中。 |
| **GUI / 单一入口** | ⏳ 进行中 | 便捷的最终用户 GUI/入口（选择游戏、模组、密钥、选项；运行预检；显示阶段进度；输出单个 NSP/SD 包）是既定需求，正在开发中，但尚未进入 `main`。CLI 是当前入口。 |
| **屏幕键盘（OSK）** | ❌ 未实现 | 游戏内文本输入可用；系统软件键盘尚未接入（优先级较低）。 |

### 已验证基线

- **参考硬件：** Nintendo Switch V2（Mariko），HOS 23.6.0，CFW UltraNX 3.1 R4（基于 Atmosphere），掌机 1280×720；官方 Stardew Valley 1.6.15.13（Global `0100E65002BB8000`，Japan `01009DF004CBC000`）。
- **统一原版 NRO：** 72 个 AOT 模块，235,603/236,399 方法，AOT `.text` 104,222,256 B，已应用 BCL 补丁，NRO 234,922,704 B；在 NeXium 中以 60 Hz、0 错误启动，并已在 Switch V2 硬件上测试。
- **存档/导入证据：** 硬件 `launcher.log` 显示 `mg-audio:` 启动、`switch-saves:` 对官方存档的只读挂载/导入以及 1920×1080 深度目标；同一轮运行中存档加载仍然失败。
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
        P6["stage_nsp<br/>elf2nso · npdmtool · nacptool · RomFS+Content<br/>hacbrewpack → 未签名 NSP"]
        P0 --> P1 --> P2 --> P3 --> P4 --> P5
        P4 --> P6
    end

    G --> P0
    M --> P0
    S -.-> P0
    K -.-> P6
    P5 --> O1["SD 负载<br/>NRO + Content + mods"]
    P6 --> O2["自制程序 NSP<br/>（实验性）"]
```

| 阶段 | 作用 | 主要输出 |
| --- | --- | --- |
| **`stage_prepare.sh`** | 校验游戏目录（`Content/`、`Stardew Valley.dll`、`MonoGame.Framework.dll`），将 Content/程序集/模组/叠加层复制到仓库外的工作目录。 | `prepare.json`、暂存的 `game/`、`mods/`、`overlay/` |
| **`stage_patch.sh`** | 对 `Stardew Valley.dll`（+ 可选 `Newtonsoft.Json.dll`）离线运行 `GamePatcher` IL 遍，可选替换为 MonoGame 3.8.6.1 兼容 DLL 与 `ContentReaders.dll`（`--content-readers`），在存在模组 DLL 时运行模组 Harmony `Patcher`，并生成 P/Invoke 桩（`NativeStubs`）。处理遍包括桌面服务桩（`stub-sdk`、剪贴板、进程终止、键盘、本地多人、深度克隆器、截图）、手柄按键图标切换、LZ4/Newtonsoft 动态代码移除、`register-baked-content-readers` 与 `add-item-should-serialize-overrides`。 | `patch/game/managed/`、`game-patch-report.json`、`native-stubs/pinvoke_stubs.c`、`patch.json` |
| **`stage_bake.sh`** | 主机端（当存在模组时）：规划/应用受支持的模组 Harmony 补丁，生成并编译 `BakedMods.dll`（目录 + API 代理 + 可执行引导），将无 JIT `StardewModdingAPI.dll` + 闭包、`0Harmony` 外观与模组 DLL 暂存到 `aot-inputs/`，并默认修补 `Newtonsoft.Json.dll` 的动态委托。`--minimal-aot-inputs` 保持运行时集合精简。 | `catalog/`、`BakedMods.dll`、`aot-inputs/`、`bake.json`、`smapi-internal/` |
| **`stage_aot.sh`** | 通过 `GamePatcher.Cli patch-bcl` 自动修补 SDK net9.0-libnx `System.Private.Xml.dll`（除非禁用），使用 ILLink 裁剪，提高 mono trampoline 池（例如 `ntrampolines=65536`、`nimt-trampolines=65536`），用 `mono-aot-cross`（`full,static,direct-icalls,direct-pinvoke`）编译每个模块，校验裁剪结果↔RomFS 的 MVID/SHA-256。支持额外模组根与 `--extra-library-trim` 以适应 AOT `.text` 预算。 | AOT 目标文件、`romfs/`（裁剪后的 DLL + `icudt77l.dat`）、`mono_aot_modules.h`、`aot-manifest.json` |
| **`stage_link.sh`** | 构建原生启动器（`src/native`），并静态链接 AOT 目标文件、mono-nx 运行时、ICU、libnx、libmgruntime/SDL2/FAudio、NVK `libvulkan.a`、P/Invoke 桩、BCL-native 桩以及 AOT 方法表链接脚本。 | `StardewMAPI-nx.elf`、`StardewMAPI-nx.nro`、`.map`、`.nacp`、`link-manifest.json` |
| **`stage_package.sh`** | 组装 `sdcard/`（`switch/StardewMAPI-nx.nro`、`stardew/Content`、`mods-builtin.json`、可选 zip；SD 布局见下文）。在烘焙模组模式下暂存 `smapi-internal/`、纯数据模组文件夹（DLL 留在 RomFS 中经 AOT 编译）以及由 `bake.json` 派生的 `mods-builtin.json`。 | `sdcard/`、`package-manifest.json`、可选 `.zip` |
| **`stage_nsp.sh`** | 独立阶段（尚未被 CLI 调用）：构建未签名自制程序 NSP，将 `Content/` 内嵌于 RomFS `/Content`，可选附带 `smapi-internal/` 与模组数据，使用 PFS0 解析器 + `hactool` 校验，写出 `nsp-manifest.json`。密钥以只读方式挂载，且仅记录密钥名称。 | `StardewMAPI-nx-<version>.nsp`、`nsp-manifest.json` |

`stardewmapi-nx build` 编排 `prepare → patch → [bake] → aot → link → package`（`nsp` 阶段仍需单独调用）。主机端阶段通过 bash 运行（Windows 上使用 Git for Windows/MSYS2 bash——跳过 WSL 的 `System32` 桩）；在 Windows/macOS 上 `aot` 与 `link` 默认封装在固定版本的工具链容器中。每个阶段记录日志到 `<workdir>/logs/<stage>.log`；运行会写出 `<output>/build-manifest.json`（阶段状态、耗时、参数、日志、产物 SHA-256）。

### CLI (`stardewmapi-nx`)

| 命令 | 用途 |
| --- | --- |
| `doctor` | 探测 .NET、Docker/WSL、工具链镜像、阶段脚本、子模块、NeXium、测试 NRO、`mtp-tool`、可选游戏路径。 |
| `game inspect` / `inspect` | 校验桌面游戏安装并扫描模组清单。 |
| `mods inspect`, `mods validate` | 扫描模组文件夹，解析依赖/加载顺序，分析模组 DLL。 |
| `analyze` | 静态 Mono.Cecil 分析：Harmony 使用情况、动态代码/`Reflection.Emit`、P/Invoke、不支持的桌面 API、兼容性（绿/黄/红）。 |
| `plugin list` / `plugin probe` | 检查内置 `Switch-Smapi` 嵌入式插件，并将仅限 Atmosphere 的部分标记为停用。 |
| `plan` | 只读构建计划（解析 + 分析 + 插件贡献）。 |
| `build` | 运行真实的离线流水线（选项见下）：`--game-dir`、`--mods-dir`、`--workdir`、`--output`、`--overlay`、`--monogame-dll`、`--content-readers`/`--no-content-readers`、`--smapi-dll`/`--smapi-dir`、`--build-harmony`、`--no-bake`、`--fresh`、`--from-stage`、`--skip`、`--inputs-dir`、`--docker`/`--no-docker`、`--docker-image`、`--zip`、`--dry-run`、`--json`。 |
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

- **启动器（`src/native/`）**：libnx NRO 入口。创建 SD 目录，设置以 POSIX 为根的 `HOME`/`XDG_*`/`TMPDIR`，初始化 RomFS 与 mono-nx（`aot_config.ini`、ICU、无缓冲的 `sdmc:/stardew/logs/launcher.log`、`shared/heap.c` 中的受限堆拆分），注册 AOT 模块（CoreLib 优先），可选地镜像 `romfs:/Content/ContentHashes.json` 并为 NSP 构建设置 `STARDEWMAPI_NX_CONTENT_ROOT`，运行只读存档导入，在 `MONO_AOT_MODE_FULL` 下打开配置的入口程序集（`/Stardew Valley.dll`，烘焙模组则为 `/BakedMods.dll`），然后干净退出返回 hbmenu。
- **原生运行时补丁（`native/mgruntime/patches/`）**：

  | 补丁 | 用途 |
  | --- | --- |
  | `sdl2-vulkan.patch` | Switch SDL2 驱动：Vulkan WSI 窗口支持、固定的 1920×1080 虚拟显示、`SetWindowResizable` 钩子、拔出底座时不再重置为 1280×720。 |
  | `sdl2-audio.patch` | 1024 帧音频设备周期，SDL 混音器位于核心 2，带界等待的音频变更。 |
  | `monogame-switch.patch` | MonoGame DesktopVK Native/SDL 的 Switch 适配（`"mgruntime"` dlshim、Switch 手柄映射、以 `SDL_GetDesktopDisplayMode` 作为 `CurrentDisplayMode`）。 |
  | `monogame-buffer-sync.patch` | 为非一致性 CPU→GPU 缓冲区执行 VMA flush，并安全丢弃在途缓冲区（修复 NVK 上的精灵撕裂/闪烁）。 |
  | `monogame-vma-errors.patch` | VMA 错误检查/诊断、staging 清理、减少内存泄漏。 |
  | `monogame-faudio-xact.patch` | 在 `MGA_Buffer_InitializeXact` 中填充 `FAudioBuffer`（XACT 音乐/音效）、修正 ADPCM 时长、`mg-audio:` 诊断。 |

- **MonoGame 托管兼容（`native/monogame-compat/`）**：构建基于 MonoGame 3.8.6.1 的 `MonoGame.Framework.dll`，提供 Stardew 1.6.15 所引用的旧版 3.8.0.1641 API 表面（96 个类型 / 454 个成员），并在 `patches/monogame-stardew-compat.patch` 中包含显示修复。
- **无 JIT SMAPI（`external/Switch-Smapi`，嵌入式插件）**：SMAPI 4.5.2 分支，具有 `SMAPI_NO_JIT` 构建模式、`IPlatformHost`/`IBakedModCatalog`/`EmbeddedEntry.Run`、`HarmonyPlanRegistry` 以及 AOT 安全的 `0Harmony` 桩外观。主机适配器（`src/StardewMAPI.Nx.Host`）实现以 POSIX 为根的 SD 路径，并保留可选的手柄/振动钩子未设置。Atmosphere `exefs/subsdk9`、`main.npdm` 修补、IPS 生成与 SD 日志引导在此处均停用。
- **离线模组流水线**：分析器 → `Patcher`（特性 prefix/postfix/finalizer、`__state`、ref/out 参数、`__instance`/`__result`/`__N`/`___field`；transpiler、动态 `Harmony.Patch` 调用、实例补丁与带 EH 的目标不受支持）→ `Baking` 目录/代理/引导 → `0Harmony` 外观 + `HarmonyPlanRegistry` + 修补版 `Newtonsoft.Json` → AOT。`ContentReaders` 映射全部 333 个 XNB reader 字符串（323 个注册 + 10 个预注册），并解码 DXT1/3/5 字体图集。
- **XNB/内容工具（`StardewMAPI.Nx.Xnb`、`StardewMAPI.Nx.SwitchAssets`）**：XNB v5 解析器（LZX/LZ4）、reader/effect 审计、PC 与 Switch Content 差异比较以及可选叠加层规划。

### SD 卡与存档布局

托管路径以 POSIX 方式根植于 `/stardew/...`；启动器在加载 RomFS 程序集后将当前目录切换到 `sdmc:/stardew`，因此这些路径会解析到 SD 卡上：

```text
sd root (sdmc:)
├── switch/
│   ├── StardewMAPI-nx.nro          # 打包布局（stage_package.sh：sdcard/switch/StardewMAPI-nx.nro）
│   └── StardewMAPI-nx/
│       ├── StardewMAPI-nx.nro      # 硬件测试所用的 NRO 部署路径
│       └── saves-import/           # 官方存档的可选回退文件夹（例如 DBI/JKSV 备份）
└── stardew/
    ├── Content/                    # 游戏 Content（NRO/SD 模式；NSP 模式也会将 ContentHashes.json 镜像到此处）
    ├── Mods/<folder>/              # 模组数据文件（manifest、资源、i18n）；DLL 经 AOT 编译
    ├── smapi-internal/             # 烘焙模组构建设用的 SMAPI 配置/元数据/黑名单/i18n
    ├── logs/launcher.log           # 启动器/运行时日志（硬件配置）
    ├── official-save-data/         # 官方游戏存档数据的只读镜像
    └── home/
        ├── .config/StardewValley/
        │   ├── Saves/              # 游戏存档：<farm>_<id>/{SaveGameInfo, <farm>_<id>}
        │   └── startup_preferences
        └── .local/share/StardewValley/ErrorLogs/
```

**官方 Switch 存档导入。** 在 Mono 启动之前，`src/native/switch_saves.c` 枚举主机上 Stardew 的用户存档数据（`0100E65002BB8000` Global、`01009DF004CBC000` Japan），以只读方式打开，镜像到 `sdmc:/stardew/official-save-data/`，并导入包含 `SaveGameInfo` 的文件夹。官方 Switch 1.6.15.13 的主存档文件经 zlib 压缩（`78 9C`）；导入器识别 RFC 1950 zlib，将其流式解压到上限 64 MiB 的缓冲区，仅提升通过校验的 XML（`SaveGameInfo` + 主存档），任何解压/格式失败时回退为原始拷贝。已有存档会保留（先导入者优先）；主机存档数据永不写入，导出回主机尚未实现。

**NSP content-root 工作。** `stage_nsp.sh` 将 `Content/` 嵌入 Program NCA 的 `romfs:/Content`；启动器检测 `romfs:/Content/ContentHashes.json`，设置 `STARDEWMAPI_NX_CONTENT_ROOT=romfs:/Content` 并将清单镜像到 SD。SMAPI 主机路径以 POSIX 为根，并会探测 RomFS 中的 Content。自包含 NSP 仍需完成：GamePatcher `nsp-content-root` IL 遍与 `stage_patch.sh --content-root romfs:/Content`，使游戏本身从 RomFS（而非 SD）加载 Content；将 `BakingOptions.HostModsPath`/`BakedModEntry.DirectoryPath` 对齐到 `/stardew/Mods`；ROMFS 模组数据镜像；CLI 的 `nsp` 集成；以及真实的 DBI 安装/启动测试。

---

<a id="layout"></a>

## 仓库结构

```text
StardewMAPI-nx/
├── README.md · README.ru.md · README.uk.md · README.zh.md
├── LICENSE · THIRD_PARTY_NOTICES.md · global.json · StardewMAPI-nx.sln
├── src/
│   ├── StardewMAPI.Nx.Cli/              # `stardewmapi-nx` CLI + 真实构建编排器
│   ├── StardewMAPI.Nx.Core/             # 游戏发现/校验、模组图、清单解析
│   ├── StardewMAPI.Nx.Analyzer/ (+ .Cli) # Cecil 静态 AOT 兼容性分析
│   ├── StardewMAPI.Nx.Patcher/ (+ .Cli)  # 离线 Harmony 扫描器/计划/IL 应用器
│   ├── StardewMAPI.Nx.GamePatcher/ (+ .Cli) # 游戏/Newtonsoft IL 遍 + BCL patch-bcl
│   ├── StardewMAPI.Nx.Baking/ (+ .Cli)  # BakedMods 目录、代理集成、引导、主机源码
│   ├── StardewMAPI.Nx.Proxies/ (+ .Cli) # GetApi<T> 扫描器 + 反射代理生成器
│   ├── StardewMAPI.Nx.ContentReaders/ (+ .Cli) # XNB reader 激活 + DXT 解码器（ContentReaders.dll）
│   ├── StardewMAPI.Nx.Xnb/ (+ .Cli)     # XNB v5/LZX/LZ4 解析器、内容/effect 审计
│   ├── StardewMAPI.Nx.NativeStubs/ (+ .Cli) # P/Invoke 扫描器 + C 桩生成器
│   ├── StardewMAPI.Nx.Packaging/        # SD 负载 / NRO 打包辅助
│   ├── StardewMAPI.Nx.SwitchAssets/ (+ .Cli) # PC 与 Switch Content 差异 + 叠加层规划
│   ├── StardewMAPI.Nx.Plugins.Abstractions/ · StardewMAPI.Nx.Plugins.SwitchSmapi/ # 插件主机 + 适配器
│   ├── StardewMAPI.Nx.Host/             # Switch AOT 平台主机（不在 .sln 中；需要真实的 no-JIT SMAPI）
│   └── native/                          # 原生启动器：main.c、switch_saves.c、Makefile、aot_config.ini、shared/、stubs/
├── tests/                               # 12 个 xUnit 测试项目（+ fixtures/StubSmapi，不含游戏文件）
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
| `src/` | .NET 11 主机库与 CLI：`Cli`、`Core`、`Analyzer`、`Patcher`、`GamePatcher`、`Baking`、`Proxies`、`ContentReaders`、`Xnb`、`NativeStubs`、`Packaging`、`SwitchAssets`、`Plugins.*`、`Host`，外加 `src/native/`（Switch 启动器）。 |
| `tests/` | 12 个 xUnit 测试项目，覆盖库/CLI、生成代码与运行时探针，以及 fixtures（不含游戏文件）。 |
| `scripts/` | 规范阶段脚本（`stage_prepare`、`stage_patch`、`stage_bake`、`stage_aot`、`stage_link`、`stage_package`、`stage_nsp`）、`common.sh`、`build_hacbrewpack.sh`、`aot-trim/`、`docker/Containerfile.toolchain`、`nsp/`。 |
| `native/` | 原生/运行时启动调试组件：`mgruntime`（DesktopVK + 修补版 SDL2 + FAudio）、`monogame-compat`、`hello`、`smoke`、`vk-smoke`、`xml-probe`。 |
| `external/` | Git 子模块 `Switch-Smapi`（SMAPI 4.5.2 no-JIT 分支 + `0Harmony` 外观，固定 `c3eaa12`）。 |
| `tools/` | CLI 启动包装脚本（`stardewmapi-nx.sh`/`.ps1`）与 `mtp-tool`（Windows Switch MTP 复制/删除辅助工具）。 |
| `docs/` | `ARCHITECTURE.md`、`research/` 笔记与证据、`plans/` 清单/启动调试日志、`superpowers/specs/` 设计规范。 |

---

<a id="requirements"></a>

## 环境要求

**参考硬件：** Nintendo Switch V2（Mariko），固件 HOS 23.6.0，CFW UltraNX 3.1 R4（基于 Atmosphere 1.12.3），掌机 1280×720；Stardew Valley 1.6.15.13（Global `0100E65002BB8000` / Japan `01009DF004CBC000`）。开发/测试还在 Windows 上使用 **NeXium** 模拟器及用户自己的转储。

| 要求 | 说明 |
| --- | --- |
| **.NET 11 SDK** | 按 `global.json` 使用 `11.0.101`（`rollForward: latestFeature`）。用于 CLI、库、测试与主机端 CLI。.NET 9 SDK（`9.0.102`）仅存在于工具链镜像中，供 mono-nx ILLink 使用。 |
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

> **实验性。** 主机端工具与原版 NRO 路径可用，但最终用户流程仍面向开发者：你需要自行构建主机端 CLI/库、构建工具链镜像、提供本地链接输入，并在 Windows/macOS 上运行 Docker。计划中的 GUI 与 `build --nsp` 接入尚未进入 `main`。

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

### 2. 构建固定版本的工具链镜像

```bash
docker build --platform linux/amd64 \
  -f scripts/docker/Containerfile.toolchain \
  -t stardewmapi-nx-toolchain:20260219-rel3 scripts/docker
```

该镜像没有入口点；阶段以 `/bin/bash /repo/scripts/stage_<name>.sh --workdir /workdir` 方式调用。`hacbrewpack` 在镜像内由固定版本 v3.05 源码构建；如果你使用较旧的镜像，`bash scripts/build_hacbrewpack.sh --workdir "$WORKDIR"` 会将其构建到 `<workdir>/toolchain/hacbrewpack`。

### 3. 使用 CLI 编排器构建原版或带模组的 NRO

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

- 已构建的辅助 CLI 会在 `src/*/Cli/bin/{Release,Debug}/` 下自动发现（请先构建解决方案）。兼容版 MonoGame DLL 默认为 `native/monogame-compat/out/MonoGame.Framework.dll`（缺失时请运行 `native/monogame-compat/build.sh`）；除非传入 `--content-readers` 或 `--no-content-readers`，否则会自动生成 `ContentReaders.dll`。
- 在 Windows/macOS 上，`aot` 与 `link` 在 Docker 中运行（`--docker-image stardewmapi-nx-toolchain:20260219-rel3`）；在 Linux 上，若已安装工具链则在主机上运行（`--docker`/`--no-docker` 可覆盖）。`stage_aot.sh` 会自动应用 BCL `patch-bcl` 修复（脚本内 `--bcl-patch`/`--no-bcl-patch`；`aot-manifest.json` 中的 `bclPatch`）。
- `stage_bake.sh` 需要 no-JIT `StardewModdingAPI.dll`（使用 `-p:SMAPI_NO_JIT=true` 从 `external/Switch-Smapi` 构建；`--build-harmony` 构建 `0Harmony` 外观），给定 `--mods-dir` 时自动启用。
- 输出：NRO 位于 `<workdir>/build/link/StardewMAPI-nx.nro`，SD 负载位于 `<output>/sdcard/`，`build-manifest.json`/`package-manifest.json` 位于 `<output>`，阶段日志位于 `<workdir>/logs/`。
- 逐阶段手动运行、确切选项与环境变量，请参见 [`scripts/README.md`](scripts/README.md) 与 [`docs/research/cli-build-pipeline.md`](docs/research/cli-build-pipeline.md)。`stage_nsp.sh` 目前需单独运行（见下文）。

### 4. 构建未签名自制程序 NSP（实验性）

```bash
# 一次性操作：让 hacbrewpack 在容器工作目录中可用（或重新构建镜像）
bash scripts/build_hacbrewpack.sh --workdir "$WORKDIR"

docker run --rm --platform linux/amd64 \
  -v "$REPO:/repo:ro" -v "$WORKDIR:/workdir" -v "/path/to/keys-dir:/keys:ro" \
  -e STARDEWMAPI_NX_WORKDIR=/workdir \
  stardewmapi-nx-toolchain:20260219-rel3 \
  /bin/bash /repo/scripts/stage_nsp.sh --workdir /workdir --keys /keys/prod.keys \
    --version "$VERSION" --out-dir /workdir/dist
```

该命令生成 `<out-dir>/StardewMAPI-nx-<version>.nsp` + `nsp-manifest.json`（默认 title id `0100535444570000`，默认图标 `scripts/nsp/icon-256.jpg`）。`--no-content` 构建小型结构/调试 NSP；`--keys` 必须指向仓库之外（`--help` 列出所有选项）。**当前限制：** NSP 将 Content 内嵌于 `romfs:/Content`，但在 `nsp-content-root` 补丁接入并重新链接 NRO 之前，游戏仍从 `/stardew/Content` 解析 Content，因此该 NSP 只是打包原型，尚不能独立安装使用。

### 5. 部署与运行

**NRO（当前已验证路径）：**

1. 使用 `tools/mtp-tool` 或读卡器将 SD 负载（`<output>/sdcard/` → SD 根目录）复制过去。打包布局将 NRO 放在 `/switch/StardewMAPI-nx.nro`，数据放在 `/stardew/...` 下；硬件测试构建也曾从 **`/switch/StardewMAPI-nx/StardewMAPI-nx.nro`** 运行。请在 SD 卡上保留 `stardew/Content/`（3,561 个文件，约 561 MB）。
2. 在 Switch 上，从 **hbmenu 的标题接管 / 全内存模式** 启动（在选择 hbmenu 时按住 **R**，或选择标题接管选项）。该 NRO 需要完整的应用程序内存配置；applet 模式不够用。
3. 首次启动耗时适中：Content 从 SD 加载，启动器创建 `/stardew/home`，存档导入运行，游戏进入标题界面。日志：`sdmc:/stardew/logs/launcher.log`；游戏错误：`sdmc:/stardew/home/.local/share/StardewValley/ErrorLogs/`。
4. 完成后从 SD 卡移除测试构建/日志。NeXium 开发循环中，每次启动前请删除过期缓存的 `<homebrew_dir>/<name>.nro`（打补丁的二进制为 `<NEXIUM_DATA_ROOT>/NRO/<name>.nro`，原版 0.1.0 为 `%APPDATA%\NeXium\NRO\<name>.nro`），否则会提供旧的 RomFS 副本。

**NSP（实验性）：**

1. 在 CFW Switch 上打开 **DBI** 并使用其 MTP 响应器：`5: SD Card install` 或 `6: NAND install`，然后将 `.nsp` 拖入 DBI 的 Explorer 窗口（或将其复制到 SD 卡并从 DBI → Browse SD Card 安装）。UltraNX 3.1 R4 自带签名补丁（`sys-patch`）；未签名自制程序 NSP 需要签名补丁才能启动。请勿在非 CFW 主机上安装。
2. 安装后的游戏会作为完整 Application 从主菜单启动。content-root 遍落地后，请在 `launcher.log` 中核对 RomFS Content 行；存档/日志仍保留在 SD 卡的 `/stardew/home/...` 与 `/stardew/logs/` 下。

**CLI 快速示例：**

```bash
# 只读检查
stardewmapi-nx doctor --game "<path-to-Stardew-Valley>"
stardewmapi-nx game inspect --path "<path-to-Stardew-Valley>" --mods "<path-to-Mods>" --json
stardewmapi-nx mods validate --mods "<path-to-Mods>"
stardewmapi-nx analyze --mods "<path-to-Mods>" --assembly "<mod.dll>" --json
stardewmapi-nx plugin probe switch-smapi --switch-smapi-bin "<dir-with-compat-dlls>"
stardewmapi-nx plan --game "<path-to-Stardew-Valley>" --mods "<path-to-Mods>" --renderer vulkan --json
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

1. **存档加载** —— 统一 NRO 上目前所有存档均无法加载（硬件已确认）。查找并修复剩余的反射 `XmlSerializer`/`SaveGame` 加载路径故障，然后在硬件上验证 新建游戏 → 保存 → 退出 → 加载 → 再次保存 的完整流程，包括完整的 `Farmer`/`GameLocation` 图。另外：zlib 压缩的存档输出与保存速度改进。
2. **显示收尾** —— 修复 **全屏 HD**（当前损坏）使四种模式全部可用；实现已选定的 **720p 默认渲染** 并可选 Full HD；在硬件上验证底座/掌机 VI 缩放与画质。
3. **振动** —— 实现 Switch HID/SDL 振动桥接（以及 SMAPI 主机钩子）；目前无输出。验证 Joy-Con 输入/振动行为。
4. **NSP 端到端** —— GamePatcher `nsp-content-root` 遍 + `stage_patch.sh --content-root romfs:/Content`，启动器/ROMFS 对 `smapi-internal` 与模组数据的处理，将 `BakingOptions.HostModsPath`/`BakedModEntry.DirectoryPath` 对齐到 `/stardew/Mods`，CLI 的 `nsp` 阶段/doctor/`build --nsp`，重新链接一个游戏从 RomFS 读取 Content（无需 SD Content）的 NSP，然后在硬件上完成 DBI 安装 + 主菜单启动。可选 `.nsz`。
5. **设备端模组** —— 82 模块 extras NRO 可在 NeXium 中启动，但模组在硬件上的加载/运行尚未验证（SMAPI 主机路径、`smapi-internal`、SD 上的模组数据、`BakedMods.dll` 入口）。在设备上验证 NPCMapLocations 3.5.2，然后验证一个使用 Harmony 的模组；将 `Patcher` 从特性 prefix/postfix/finalizer 扩展到 transpiler、动态 `Harmony.Patch` 以及实例/EH 目标。链接预算紧张（82 模块 NRO 的 CALL26 余量为 1.31 MiB，低于 NeXium 的 256 MiB 加载器上限 0.19 MiB），因此更多模组将需要裁剪或预算工作。
6. **GUI / 单一入口** —— 一个面向用户的应用，用于选择游戏、模组、`prod.keys`、title id/名称/图标与选项，运行预检/doctor，显示阶段进度/日志，并产出带清单的单个 NSP 或 SD 包。
7. **其余运行时加固** —— 存档相关的 `Delegate.CreateDelegate`/`MakeGenericMethod` 调用点、BmFont `XmlSerializer`、来自 `aot-runtime-hazards.md` 的运行时反射细节；**系统屏幕键盘**（游戏内打字可用）；NeXium 视觉验证有限（其中不支持 NVK compute 纹理上传），因此画面/FPS 检查需要真实硬件；底座/VI 缩放检查；发布版本管理/文档以及更广泛的 CI。

**设计上的已知限制：**

- 无 JIT/解释器：依赖 `Reflection.Emit`、动态 Harmony 补丁、不支持的桌面 API 或原生桌面库的模组会被标记/拒绝；更改模组需要重新构建。
- 仅支持 SMAPI/Harmony 模式的一个精选子集；NPCMapLocations 3.5.2（纯 SMAPI，无 Harmony）是首个真实测试对象。
- NRO/NSP 文件包含基于用户自有副本构建的游戏内容，不属于发布产物。
- 官方 Switch 版本使用 sgen XML 序列化器；我们的移植使用反射序列化器路径，因此需要 BCL `System.Private.Xml.dll` 修复才能完整支持存档/读档。

---

<a id="docs"></a>

## 文档

**项目文档**

- [架构](docs/ARCHITECTURE.md) —— 组件、流水线、运行时栈、约束。
- [初始计划与启动调试日志](docs/plans/2026-12-19-initial-plan.md) —— 阶段清单与最新已验证的硬件结果。
- [系统设计](docs/superpowers/specs/2026-12-19-stardewmapi-nx-design.md) —— 目标、非目标、约束。
- [第三方声明](THIRD_PARTY_NOTICES.md) —— 许可证与上游链接。
- [构建脚本 README](scripts/README.md) —— 每个阶段脚本、选项、清单与退出码。
- [原生启动器 README](src/native/README.md) · [mgruntime README](native/mgruntime/README.md) · [monogame-compat README](native/monogame-compat/README.md) · [mtp-tool README](tools/mtp-tool/README.md)

**研究笔记（`docs/research/`）—— 关键文档**

- **运行时启动调试：** [`vanilla-nro-bringup-v5.md`](docs/research/vanilla-nro-bringup-v5.md)（标题界面渲染循环、ContentReaders、DXT 字体） · [`vanilla-nro-bringup-v4.md`](docs/research/vanilla-nro-bringup-v4.md) · [`aot-trampolines.md`](docs/research/aot-trampolines.md) · [`aot-stage-hardening.md`](docs/research/aot-stage-hardening.md) · [`stardew-aot-spike.md`](docs/research/stardew-aot-spike.md)
- **硬件缺陷：** [`hw-defect-audio.md`](docs/research/hw-defect-audio.md) · [`hw-defect-ui-scaling.md`](docs/research/hw-defect-ui-scaling.md) · [`aot-runtime-hazards.md`](docs/research/aot-runtime-hazards.md)
- **存档：** [`xml-save-crash.md`](docs/research/xml-save-crash.md)（写入器 NRE + 读取器 AmbiguousMatch + BCL 补丁 + 自动 `patch-bcl`） · [`switch-save-compat.md`](docs/research/switch-save-compat.md)（官方存档布局、只读导入、zlib 解压补充） · [`xmlserializer-aot.md`](docs/research/xmlserializer-aot.md)
- **模组与 SMAPI：** [`mod-bake-stage.md`](docs/research/mod-bake-stage.md) · [`baked-mod-catalog.md`](docs/research/baked-mod-catalog.md) · [`mods-link-budget.md`](docs/research/mods-link-budget.md) · [`getapi-proxies.md`](docs/research/getapi-proxies.md) · [`harmony-stub-facade.md`](docs/research/harmony-stub-facade.md) · [`smapi-nojit-implementation.md`](docs/research/smapi-nojit-implementation.md) · [`smapi-bootstrap.md`](docs/research/smapi-bootstrap.md) · [`real-mod-test-subject.md`](docs/research/real-mod-test-subject.md)
- **修补与内容：** [`game-patcher-v2.md`](docs/research/game-patcher-v2.md) · [`content-readers.md`](docs/research/content-readers.md) · [`native-stubs.md`](docs/research/native-stubs.md) · [`xnb-effects-audit.md`](docs/research/xnb-effects-audit.md) · [`switch-assets-input.md`](docs/research/switch-assets-input.md)
- **渲染与平台：** [`monogame-mgruntime-build.md`](docs/research/monogame-mgruntime-build.md) · [`monogame-managed-compat.md`](docs/research/monogame-managed-compat.md) · [`monogame-smoke-ladder.md`](docs/research/monogame-smoke-ladder.md) · [`monogame-vulkan.md`](docs/research/monogame-vulkan.md) · [`vk-smoke-nro.md`](docs/research/vk-smoke-nro.md) · [`hello-aot-nro.md`](docs/research/hello-aot-nro.md) · [`native-launcher.md`](docs/research/native-launcher.md) · [`mono-nx.md`](docs/research/mono-nx.md) · [`nexium.md`](docs/research/nexium.md) · [`nexium-memory.md`](docs/research/nexium-memory.md)
- **打包与流水线：** [`nsp-packaging.md`](docs/research/nsp-packaging.md) · [`nsp-implementation.md`](docs/research/nsp-implementation.md) · [`cli-build-pipeline.md`](docs/research/cli-build-pipeline.md) · [`toolchain-layout.md`](docs/research/toolchain-layout.md) · [`ci.md`](docs/research/ci.md)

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
- **exelix11 (mono-nx) 与 JohnUzoka (mono-nx / terrabuilder-nx)** —— 证明 .NET 游戏可通过 Mono AOT 在 Switch 自制程序上运行。
- **StardewModders (mod-reference-assemblies)** —— 提供可发布的引用程序集。
- **NeXium 模拟器开发者** —— 提供开发循环所用的开源 Switch 模拟器。
- **rlaphoenix (hacBrewPack)** 与 **SciresM (hactool)** —— 提供 NSP 打包与校验工具。
- Stardew Valley 与 Switch 自制程序社区的所有模组作者、测试者与贡献者。

位于 [`external/Switch-Smapi`](external/Switch-Smapi) 的 **Switch-Smapi 分支** 固定于 [`DreadLord025/Switch-Smapi`](https://github.com/DreadLord025/Switch-Smapi)（`c3eaa12`），作为嵌入式插件使用（SMAPI 4.5.2 no-JIT 兼容层、`0Harmony` 外观、模组语义），而非 Atmosphere 引导模块。

**免责声明：** Stardew Valley 为其各自所有者的商标。Nintendo Switch 为 Nintendo 的商标。StardewMAPI-nx **与 ConcernedApe、SMAPI 团队、Sickhead Games、Nintendo 或 devkitPro 没有关联、未获其赞助或认可**。本工具不包含也不支持专有 SDK、泄露软件、游戏文件或绕过许可证检查。你必须自行提供合法获得的游戏副本；禁止分发游戏文件或重新构建的游戏二进制文件。
