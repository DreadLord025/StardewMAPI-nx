[English](README.md) | [Русский](README.ru.md) | [Українська](README.uk.md) | **中文**

<div align="center">

# StardewMAPI-nx

**一个离线自制程序构建器：用你自己的桌面版 Stardew Valley 和 SMAPI 模组，生成自包含的 Nintendo Switch 应用——全部提前编译、无需 JIT、基于开放的 Vulkan 栈。**

[![Status](https://img.shields.io/badge/status-early%20preview-F59E0B?style=for-the-badge)](#roadmap)
[![License](https://img.shields.io/badge/license-MIT-22C55E?style=for-the-badge)](LICENSE)
[![Host](https://img.shields.io/badge/host-Windows%20%7C%20Linux%20%7C%20macOS-3B82F6?style=for-the-badge)](#quick-start)
[![Target](https://img.shields.io/badge/target-Switch%20homebrew-E11D48?style=for-the-badge)](#how-it-works)

</div>

StardewMAPI-nx 是一个独立的研究/自制程序项目，仅供个人使用。它从不接触 eShop 官方版本，也不包含任何游戏文件、模组二进制或主机密钥：你需要自备合法拥有的桌面游戏、自己的模组和自己的主机。构建仅支持 SMAPI：游戏与受支持的模组集合一起编译进同一个镜像。

<a id="features"></a>

## 它带来什么

### 无需 JIT 的模组：烘焙与预先编译

Switch 自制程序没有 JIT 和解释器，因此游戏和模组必须提前编译。构建器静态分析每个模组，在构建时应用受支持的 Harmony 补丁和 API 代理，把模组集合与 no-JIT 的 SMAPI 一起烘焙进镜像，并为主机 CPU 编译全部内容。模块用 LLVM 编译以获得最佳原生代码；如果 Mono 的 LLVM 后端无法编译某个模块，该模块会自动改用标准 Mono AOT 后端——它仍然是完全预先编译的，没有 JIT。模组因此以原生速度运行——代价是更改模组集合必须重新构建。

### 图形：通过 Mesa NVK 使用 Vulkan

桌面版游戏通过 MonoGame 渲染，其原生 Vulkan 后端很适合静态的提前编译构建；而自制程序的 SDL2 移植只提供 OpenGL ES，那意味着要更换渲染器。Mesa 的开源 NVK 驱动为主机提供了真正的 Vulkan 实现，并通过系统显示表面呈现，因此游戏保留了桌面渲染路径，且完全基于开源组件，不使用专有图形 API。

### 显示输出：底座、掌机与 Full HD

游戏在固定的逻辑画布上绘制界面，实际输出则根据主机的使用方式调整：底座模式 1080p，掌机模式 720p，游戏内也可选择 Full HD。底座与掌机切换在运行时被检测并跟随调整输出；需要时由系统合成器完成最终缩放。结果是电视上画面清晰，各种窗口模式下界面缩放一致。

### 存档：类型化格式与官方存档导入

原始存档路径基于反射的 XML，在没有 JIT 时很慢。构建器改为为存档模型（包括模组新增的类型）生成类型化序列化器，并以压缩 JSON 保存存档，采用分阶段的并行解码：读取数据、应用更改和写入各自独立，最重的部分并行解码。存档读写明显更快，同时保持可读。旧的 XML 存档仍可加载，加载菜单的摘要仍为 XML。官方 Switch 存档在启动时从主机存档数据或备份文件夹只读导入；从不写入主机，也不支持导回主机。

### 更快的加载与帧时间

标题界面显示期间，资源在后台预取并解压，已解码的数据被缓存复用，最重的加载步骤分摊到主机空闲的核心上。常见内容文件可以在离线阶段重压缩为 LZ4（默认关闭）：代价是内容包大约增大 20%，换来明显更快的解码——XNB 解码约快 18%，首次加载约快 8%，而重新加载和游戏过程仍在误差范围内。帧方面，优化了精灵批处理与渲染运行时的热路径（缓存描述符与缓冲、批量上传、减少每次绘制的分配），并提供可选的 FPS 计数器和帧分析器来测量结果。

### Switch 集成

- **系统键盘：** 游戏内所有文本输入框都打开 Switch 自带的屏幕键盘，而不是桌面风格的面板。
- **手柄图标：** 操作提示显示 Switch 按键图标，标签已按主机物理布局重映射；图标素材本就存在于桌面内容中，还可以用你自己的转储构建可选的本地覆盖层。
- **音频与振动：** XACT 音乐与音效通过 SDL2 上的 FAudio 运行，HD 振动使用主机的 HID 振动。

### GUI 与 CLI

同一条离线流水线有三个前端：跨平台的命令行工具（`stardewmapi-nx`），提供环境检查、静态模组分析、只读构建计划和一键构建；Windows 桌面构建器（WPF）；以及跨平台 Avalonia Builder，以 Linux x64 和 macOS arm64/x64 单文件发布版提供（同一个二进制文件也可运行 CLI 子命令）。两个 GUI 具备相同的选项、预检、自动工具配置和按状态着色的实时日志。

### SD 卡目录布局

所有运行时数据都放在 NRO 旁边的一个文件夹 `/switch/StardewMAPI-nx/` 中：`home/` 下的存档与配置、构建产出的模组与 SMAPI 数据、启动器日志、临时文件以及导入的官方存档。不会散落到卡的其他地方，旧布局的数据不会迁移。

<a id="how-it-works"></a>

## 工作原理（简要）

1. **准备** —— 校验桌面游戏目录与模组，然后把你的输入复制到仓库之外的工作目录。
2. **修补** —— 为主机重写游戏 IL：桩掉桌面服务、将文本输入指向系统键盘、选择 Switch 图标、注册烘焙的内容读取器、选择内容根，并换入兼容的 MonoGame 构建。
3. **烘焙** —— 分析模组、离线应用受支持的 Harmony 补丁、生成 API 代理和烘焙模组目录，并把 no-JIT SMAPI、托管模组内容解码器和模组组装成一个入口程序集。
4. **AOT** —— 裁剪未使用的代码，并为主机 CPU 提前编译游戏、运行时、SMAPI 和模组；热点代码可启用 LLVM 后端和泛型去重以缩小体积。
5. **链接** —— 把原生启动器、Mono 运行时、图形/音频库和编译产物链接成自制程序 NRO。可选的打包阶段会组装含内嵌内容和图标的未签名自制程序 NSP。

所有阶段都在离线环境运行；重量级阶段在容器化工具链中执行，所以主机只需要 CLI 和 Docker。在主机端，一个小的原生启动器负责准备环境、按需导入官方存档，并启动预编译的运行时。

<a id="quick-start"></a>

## 快速开始

**要求：** Windows、Linux 或 macOS 主机（Linux 工具链需要 Docker）、.NET SDK、带子模块的 Git、自有的桌面版 Stardew Valley 1.6.x、你的模组，以及仅在构建 NSP 时才需要的、来自你自己主机的 `prod.keys`。Linux 和 macOS 单文件版本会自动安装所需工具（见 [Linux](#linux) 和 [macOS](#macos)）。

```bash
# One-time: build the toolchain image, then build a modded NSP
# (drop --nsp/--keys for an SD card NRO package)
bash scripts/docker/build_release_sdk_image.sh
dotnet run --project src/StardewMAPI.Nx.Cli -- build \
  --game-dir "/path/to/Stardew Valley" \
  --mods-dir "/path/to/Mods" \
  --workdir "$HOME/.cache/stardewmapi-nx" \
  --out-dir "$HOME/.cache/stardewmapi-nx/out" \
  --nsp --keys "/path/to/prod.keys"
```

- `stardewmapi-nx doctor` 检查主机是否就绪，`--help` 列出所有选项。
- 跨平台 GUI：下载 `stardewmapi-nx-linux-x64` 或 `stardewmapi-nx-macos-arm64`/`-x64`，不带参数运行即可打开 Builder 窗口；同一个二进制文件带上子命令（`doctor`、`build ...`、`provision`）即运行 CLI。
- Windows GUI：构建 `src/StardewMAPI.Nx.Gui/StardewMAPI.Nx.Gui.csproj`（或在任意系统上构建跨平台 GUI：`src/StardewMAPI.Nx.Gui.Avalonia/StardewMAPI.Nx.Gui.Avalonia.csproj`），然后从输出目录运行 `StardewMAPI.nx.Builder.exe`。
- 部署：在已破解（CFW）主机上通过 DBI（MTP）安装 `.nsp`，或把 `sdcard/`（NRO 与 `/switch/StardewMAPI-nx/` 文件夹）复制到 SD 卡，在 hbmenu 中以 full-memory/title-takeover 模式启动 NRO。运行日志写入 `/switch/StardewMAPI-nx/logs/`。

<a id="linux"></a>

### Linux

下载单文件 Linux 发布版可执行文件 `stardewmapi-nx-linux-x64`（不需要单独的 .NET 或负载文件），赋予执行权限后不带参数运行即可打开 Builder GUI：

```bash
chmod +x stardewmapi-nx-linux-x64
./stardewmapi-nx-linux-x64            # 打开 Builder GUI（Avalonia 窗口）
```

GUI 与 Windows Builder 具有相同的字段和按钮：游戏目录、模组目录、输出目录和工作目录、输出类型（单文件 NSP 或 SD 包）、AOT 模式（Fast/Optimized）、快速 JSON 存档、可选的 XNB LZX -> LZ4 转码（默认关闭）、ContentReaders 生成、重新准备、Docker 模式、NSP 元数据（prod.keys、title ID、标题名、256x256 JPEG 图标）、主题（System/Light/Dark）、高级覆盖项（link inputs、Docker 镜像、CLI 路径、仓库根目录）、**Run preflight**、**Build**、**Cancel build**、**Open output folder**、**Open stage logs**、**Copy output path**、阶段进度标签、带 OK/WARN/FAIL/SKIP 与修复提示的 preflight 列表，以及实时日志终端。

同一个二进制文件也是 CLI：传入子命令即可使用解压后的运行时运行内置 CLI：

```bash
./stardewmapi-nx-linux-x64 doctor
./stardewmapi-nx-linux-x64 provision           # 显式配置工具（别名：setup）
./stardewmapi-nx-linux-x64 build \
  --game-dir "/path/to/Stardew Valley" \
  --mods-dir "/path/to/Mods" \
  --workdir "$HOME/.cache/stardewmapi-nx" \
  --out-dir "$HOME/.cache/stardewmapi-nx/out" \
  --nsp --keys "/path/to/prod.keys"
./stardewmapi-nx-linux-x64 --help
```

- 该二进制文件内置完整构建流水线和普通 CLI 二进制文件，首次使用时解压到 `~/.local/share/StardewMAPI-nx/runtime/<hash>/`（若设置了 `$XDG_DATA_HOME` 则为 `$XDG_DATA_HOME/StardewMAPI-nx/`）；之后的运行会复用已解压的副本。`--help`、`version` 和隐藏的 `--extract-runtime <dir>` 由二进制文件自身处理，不会解压负载。
- GUI 中的 **Run preflight** 和 **Build**（以及 CLI 中的 `doctor`/`build`/`provision`）会检查主机，并自动将缺失的工具下载/配置到 `~/.local/share/StardewMAPI-nx/tools/`：便携版 .NET SDK 11.0.101、Python 3、rootless 容器运行时（已有的 Docker/Podman，或在两者都缺失时安装便携版 Podman）以及 `stardewmapi-nx-toolchain:20260219-rel3-sdk-net10` 镜像（通过 `scripts/docker/build_release_sdk_image.sh` 构建）。日志会明确说明缺少什么（`provision: missing: ...`）、将自动下载并配置、安装位置（用户目录下的便携目录，删除即可撤销）、来源 URL 与校验和，以及下载/校验/安装进度；随后 preflight 列表会用新安装的工具刷新。按 **Build** 会在构建前执行相同的配置步骤。`STARDEWMAPI_NX_NO_PROVISION=1`（或 CLI 的 `--no-provision`）可禁用自动配置；若 CLI 配置未能完成，`doctor` 仍会输出检查表，`build` 则以配置的退出码停止。
- 以下内容仍需你自行提供：自己的 Stardew Valley 游戏目录、模组、用于构建 NSP 的 `prod.keys`，以及能在 `aot`/`link`/`nsp` 阶段实际运行容器的容器运行时（或使用 `--no-docker` 搭配原生工具链）。如果便携式 rootless 运行时无法在本机启动，日志会给出明确的手动安装说明，而不会等待交互输入。

<a id="macos"></a>

### macOS

macOS 单文件版本无需预先安装 .NET SDK、Python 或 Docker。下载 `stardewmapi-nx-macos-arm64`（Apple Silicon）或 `stardewmapi-nx-macos-x64`（Intel），不带参数运行即可打开 Builder GUI：

```bash
chmod +x stardewmapi-nx-macos-arm64
xattr -d com.apple.quarantine stardewmapi-nx-macos-arm64   # 仅当 Gatekeeper 拦截 ad-hoc 签名的二进制时
./stardewmapi-nx-macos-arm64                               # 打开 Builder GUI
```

GUI 与 Windows Builder、Linux GUI 具有相同的字段和按钮：目录（游戏、模组、输出、工作）、输出类型（单文件 NSP 或 SD 包）、AOT 模式（Fast/Optimized）、快速 JSON 存档、可选的 XNB LZX -> LZ4 转码（默认关闭）、ContentReaders 生成、重新准备、Docker 模式、NSP 元数据（prod.keys、title ID、标题名、256x256 JPEG 图标）、主题（System/Light/Dark）、高级覆盖项、**Run preflight**、**Build**、**Cancel build**、**Open output folder**、**Open stage logs**、**Copy output path**、阶段标签、带 OK/WARN/FAIL/SKIP 与修复提示的 preflight 行，以及实时日志终端。传入子命令时，同一个二进制文件运行 CLI：

```bash
./stardewmapi-nx-macos-arm64 doctor
./stardewmapi-nx-macos-arm64 provision
./stardewmapi-nx-macos-arm64 build \
  --game-dir "$HOME/Library/Application Support/Steam/steamapps/common/Stardew Valley" \
  --mods-dir "$HOME/Library/Application Support/Steam/steamapps/common/Stardew Valley/Mods" \
  --workdir "$HOME/.cache/stardewmapi-nx" \
  --out-dir "$HOME/.cache/stardewmapi-nx/out" \
  --nsp --keys "/path/to/prod.keys"
```

- 首次启动 GUI 或运行 CLI 命令时，二进制会把内嵌运行时（构建流水线 + 内置 CLI）解压到 `~/Library/Application Support/StardewMAPI-nx/runtime/<hash>/`；`--help`、`version` 和 `--extract-runtime <dir>` 不会解压负载。
- GUI 中的 **Run preflight** 和 **Build**（以及 CLI 中的 `doctor`/`build`/`provision`）会把缺失的便携工具下载并配置到 `~/Library/Application Support/StardewMAPI-nx/tools/` 或 `~/Library/Application Support/StardewMAPI-nx/downloads/`（删除该目录即可撤销）：固定版本的 .NET 11 SDK、Python 3（仅当缺少 `python3` 时）、在 Docker 守护进程不可用且存在 Homebrew 时安装的 Colima + Docker CLI，以及 `stardewmapi-nx-toolchain:20260219-rel3-sdk-net10` 镜像。日志会明确说明缺少什么、将自动下载并配置、安装位置及校验和；随后刷新 preflight 列表。按 **Build** 会在构建前执行相同的配置步骤。
- 需要管理员权限或图形界面的步骤（例如没有 Homebrew：Docker Desktop `.dmg`）会打印确切的命令/URL，并继续执行其余检查。可随时运行 `./stardewmapi-nx-macos-arm64 provision`（`setup`）手动执行；`STARDEWMAPI_NX_NO_PROVISION=1` 可禁用自动安装。
- 你只需提供自己的游戏目录、模组以及用于 NSP 的 `prod.keys`。从仓库构建发布包：`bash scripts/build_release_macos.sh`；详情见 [`docs/research/release-macos.md`](docs/research/release-macos.md)。

<a id="roadmap"></a>

## 路线图

- **加载与帧率：** 继续把加载工作分摊到空闲核心，并针对更大的模组集合优化帧热路径。
- **模组规模化：** 数十个代码模组、transpiler 与动态 Harmony 补丁。
- **显示与打磨：** 运行时底座/掌机切换检查、GUI 打磨、最终重建与发布。
- **运行时基础：** 从已验证的 .NET 代际迁移到当前 .NET LTS（两个 fork 都已有预览移植）。

<a id="credits"></a>

## 致谢

**特别感谢所有原作者：**

- **Eric "ConcernedApe" Barone** 与 Stardew Valley 团队 —— 创作了 Stardew Valley。
- **Pathoschild 与 SMAPI 贡献者** —— 带来 SMAPI、其工具包、文档与模组生态。
- **jackson-72811** —— 创建了最初的 Switch-Smapi 项目，本移植由此起步。
- **Sickhead Games** —— MonoGame 主机移植与 BRUTE（官方 Switch 版本使用 BRUTE；本项目不使用其专有工具）。
- **MonoGame 团队** —— 提供 MonoGame 与 DesktopVK/Vulkan 后端。
- **Atmosphere-NX 与 UltraNX（redraz）** —— 提供用于硬件验证的 CFW/自制程序生态。
- **devkitPro、libnx、switch-tools、Mesa / NVK、SDL2 与 FAudio 贡献者** —— 提供开源自制程序工具链。
- **Andreas Pardeike (pardeike) 与 Harmony / MonoMod 贡献者** —— 提供 Harmony 与运行时修补。
- **exelix11 (mono-nx、dotnet_runtime 的 libnx 移植) 与 JohnUzoka (mono-nx / terrabuilder-nx)** —— 证明 .NET 游戏可通过 Mono AOT 在 Switch 自制程序上运行；我们对基础所做的改进以他们工作的分支形式发布（[`DreadLord025/mono-nx`](https://github.com/DreadLord025/mono-nx)、[`DreadLord025/dotnet_runtime`](https://github.com/DreadLord025/dotnet_runtime)），见 [`docs/FORKS.md`](docs/FORKS.md)。
- **pixelomer 与 zxkzxx** —— 独立的 mono-nx LLVM AOT 与发布构建工作，以及 Stardew on Switch 的移植。
- **StardewModders、NeXium 模拟器开发者、rlaphoenix (hacBrewPack) 与 SciresM (hactool)** —— 提供引用程序集、开发循环所用的开源 Switch 模拟器，以及 NSP 打包与校验工具。
- Stardew Valley 与 Switch 自制程序社区的所有模组作者、测试者与贡献者。

位于 [`external/Switch-Smapi`](external/Switch-Smapi) 的 **Switch-Smapi 分支** 作为插件嵌入（SMAPI no-JIT 兼容层、`0Harmony` 外观、模组语义），而不是 Atmosphere 引导模块。

<a id="docs"></a>

## 文档

- [架构](docs/ARCHITECTURE.md) —— 组件、流水线、运行时栈、约束。
- [分支与上游项目](docs/FORKS.md) —— 已发布的基础分支、改动内容、上游链接。
- [第三方声明](THIRD_PARTY_NOTICES.md) —— 许可证与上游链接。
- [构建脚本 README](scripts/README.md) 与 [GUI README](src/StardewMAPI.Nx.Gui/README.md) —— 阶段、选项、清单与退出码；构建器表单、预检与设置。
- [系统设计](docs/superpowers/specs/2026-12-19-stardewmapi-nx-design.md) 与 [bring-up 日志](docs/plans/2026-12-19-initial-plan.md) —— 最初方向与硬件记录。
- [`docs/research/`](docs/research/) 中的研究笔记：
  - **运行时、构建与渲染：** [`monogame-vulkan.md`](docs/research/monogame-vulkan.md) · [`native-launcher.md`](docs/research/native-launcher.md) · [`mono-llvm-aot.md`](docs/research/mono-llvm-aot.md) · [`nsp-packaging.md`](docs/research/nsp-packaging.md)
  - **模组与 SMAPI：** [`smapi-nojit-implementation.md`](docs/research/smapi-nojit-implementation.md) · [`mod-bake-stage.md`](docs/research/mod-bake-stage.md) · [`transpiler-harmony.md`](docs/research/transpiler-harmony.md) · [`analyzer-gates.md`](docs/research/analyzer-gates.md) · [`mod-content-images.md`](docs/research/mod-content-images.md)
  - **存档、加载与性能：** [`save-format-design.md`](docs/research/save-format-design.md) · [`save-load-performance.md`](docs/research/save-load-performance.md) · [`switch-save-compat.md`](docs/research/switch-save-compat.md) · [`asset-load-perf.md`](docs/research/asset-load-perf.md) · [`multicore-parallelism.md`](docs/research/multicore-parallelism.md) · [`fps-hotpaths.md`](docs/research/fps-hotpaths.md)
  - **Switch 特性：** [`docked-display.md`](docs/research/docked-display.md) · [`switch-osk.md`](docs/research/switch-osk.md) · [`switch-glyphs-overlay.md`](docs/research/switch-glyphs-overlay.md) · [`fps-counter.md`](docs/research/fps-counter.md)

<a id="license"></a>

## 许可与法律说明

- **项目许可证：** [MIT](LICENSE)（Copyright © 2026 DreadLord025）。第三方组件保留各自许可证 —— 见 [`THIRD_PARTY_NOTICES.md`](THIRD_PARTY_NOTICES.md) 与 [`docs/FORKS.md`](docs/FORKS.md)。
- **不含专有材料：** 本仓库及其发布不含任何 Stardew Valley 游戏文件或资源、模组二进制、Nintendo SDK、Sickhead BRUTE、主机密钥（`prod.keys`/`title.keys`）、固件或转储。你必须拥有游戏并提供自己的输入与密钥；密钥仅只读使用，从不存入仓库。
- **仅限自制程序：** 未签名的 NSP 需要带签名补丁的 CFW/自制程序主机。本项目用于对你拥有的游戏进行合法的个人使用，而非盗版或再分发游戏内容。Stardew Valley 与 Nintendo Switch 为其各自所有者的商标；本项目与 ConcernedApe、SMAPI、Sickhead Games、Nintendo 或 devkitPro 没有关联，也未获其认可。
