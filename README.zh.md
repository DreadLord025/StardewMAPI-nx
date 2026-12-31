[English](README.md) | [Русский](README.ru.md) | [Українська](README.uk.md) | **中文**

<div align="center">

# StardewMAPI-nx

**离线 Homebrew 构建器：将你自己的桌面版 Stardew Valley 与 SMAPI 模组打包成自包含的 Nintendo Switch 应用——全程序提前编译，无需 JIT。**

[![Status](https://img.shields.io/badge/status-stable-22C55E?style=for-the-badge)](#roadmap)
[![License](https://img.shields.io/badge/license-MIT-22C55E?style=for-the-badge)](LICENSE)
[![Host](https://img.shields.io/badge/host-Windows%20%7C%20Linux%20%7C%20macOS-3B82F6?style=for-the-badge)](#quick-start)
[![Target](https://img.shields.io/badge/target-Switch%20homebrew-E11D48?style=for-the-badge)](#how-it-works)

</div>

StardewMAPI-nx 是一个面向个人使用的独立 Homebrew 项目。它不会修改官方 eShop 版本，也不包含任何游戏文件、模组二进制或主机密钥：你需要提供自己的 Stardew Valley 1.6.x 安装、模组，以及（构建 NSP 时的）`prod.keys`。

> **状态：stable，版本 1.1.2-hotfix。** 已在真实 Switch V2（HOS 23.6.0，Atmosphère/UltraNX）上验证通过，覆盖 SMAPI、Content Patcher、Harmony 模组、SVE、FTM、JSON 存档和系统 FPS 计数器。

<a id="features"></a>

## 主要特性

- **无 JIT 运行模组。** Switch Homebrew 应用没有 JIT 和解释器，因此游戏、运行时、SMAPI 与模组全部提前编译。构建器静态分析每个模组，离线应用受支持的 Harmony 补丁与转译器，生成 API 代理，烘焙模组目录，并嵌入带 `0Harmony` 门面的 no-JIT SMAPI 兼容层。
- **基于 Mesa NVK 的 Vulkan 图形。** 运行时为 MonoGame DesktopVK，链接静态 NVK 驱动（`turbo-switch-vulkan`），并使用打过补丁的 SDL2 与 FAudio 处理音频、输入和 HD 震动。
- **底座与掌机双模式。** 固定逻辑画布：底座输出 1080p，掌机 720p，并可在游戏选项中切换 Full HD。
- **面向主机的存档。** 生成的强类型 JSON 序列化器替代基于反射的 XML 作为主存档格式（旧 XML/zlib 存档仍可读取），首次启动时还可从主机导入现有的 Switch 存档。
- **更快的加载与更稳的帧率。** 见下方要点。
- **Switch 集成：** 所有文本输入框使用真正的系统屏幕键盘，Switch 按键图标，Status Monitor / Horizon OC 中的系统 FPS 计数器（通过 SaltyNX NX-FPS），以及可选的 SD 文件 `managed.env`（无需重新构建即可调整运行时参数）。
- **全平台 GUI 与 CLI。** Windows（WPF Builder）、Linux 与 macOS（Avalonia Builder，同一二进制也可作为 CLI）提供单文件发布版，内置运行时载荷并自动配置缺失的宿主工具。

### 性能与加载优化（1.1.2-hotfix）

- **LLVM AOT + 泛型实例去重**（.NET 10 LTS）：代码更小、更快。
- **NPC 更新 LOD：** 不在玩家当前地点的 NPC、怪物和其他角色以较低频率更新，并同步缩放移动速度。
- **SMAPI 热路径：** 脏跟踪 watchers、增量背包/箱子快照、更轻量的事件触发，以及对相同重复模组错误的节流——过时的模组不再刷屏日志或拖慢帧率。
- **加载：** 后台 XNB 预取与载荷缓存、惰性图块表存在性探测（建图时不加载完整纹理）、通用空闲内容缓存淘汰、可选 LZX→LZ4 转码，以及强类型 JSON 存档。
- **渲染：** 更快的 SpriteBatch 排序/刷新、独立精灵顶点缓冲、采样器/矩阵缓存、xTile 绘制与图块边界缓存。

### GUI 与 CLI

- **Windows：** `StardewMAPI.nx.Builder.exe` —— 单文件 WPF Builder。
- **Linux：** `stardewmapi-nx-linux-x64` —— 单文件 Avalonia Builder；CLI 子命令（`doctor`、`build`、`provision`、`plan`、`--help`、`--version`）使用同一二进制。
- **macOS：** `stardewmapi-nx-macos-arm64` / `stardewmapi-nx-macos-x64` —— 同一 GUI/CLI 二进制，ad-hoc 签名。
- 首次运行时二进制会把运行时载荷解压到用户数据目录；**Run Preflight / Build**（或 `provision`）会自动下载并配置缺失的便携工具（.NET SDK、Python、可用的容器运行时等），并构建工具链镜像 `stardewmapi-nx-toolchain:20260219-rel3-sdk-net10`。
- 性能诊断（`fps-profile` + `save-timing` 日志行）**在 GUI 构建中默认关闭**（“Performance logging” 复选框）；CLI 提供 `--perf-logging` / `--no-perf-logging`。

### SD 卡目录结构

所有运行时数据位于 SD 卡 `/switch/StardewMAPI-nx/`：`home/`（存档与配置）、`Mods/` 与 `smapi-internal/`（首次启动时从 NSP 镜像的模组数据）、`logs/`（启动器与 SMAPI 日志）、`save-backups/`，以及可选的 `managed.env`。NSP 本身作为普通 Homebrew 应用安装（需要签名补丁）。

<a id="how-it-works"></a>

## 工作原理

1. **Prepare** —— 校验桌面游戏目录与模组，把输入复制到仓库外的工作目录。
2. **Patch** —— 为 Switch 重写游戏 IL：桩掉桌面服务、接入系统键盘与按键图标、注册烘焙的内容读取器、调整内容缓存、启用 JSON 存档。
3. **Bake** —— 分析模组，离线应用受支持的 Harmony 补丁/转译器，生成 API 代理与烘焙模组目录，组装 no-JIT SMAPI 与托管内容辅助程序。
4. **AOT** —— 裁剪未使用代码，并将游戏、运行时、SMAPI 与模组提前编译为主机 CPU 代码；热点可使用 LLVM 与泛型去重。
5. **Link** —— 将原生启动器、Mono 运行时、图形/音频库和编译产物链接为 Homebrew NRO。
6. **Package** —— 生成 SD 卡包（NRO + 数据）或内置内容与模组的未签名 Homebrew NSP。

重型阶段在容器化工具链中运行，宿主机只需要 CLI 与 Docker。主机端的小型原生启动器负责准备环境、将内嵌数据镜像到 SD 卡并启动托管游戏。

<a id="quick-start"></a>

## 快速开始：分步指南

### 所有平台的共同前提

- **宿主系统：** Windows 10/11 x64、Linux x64，或 macOS arm64（Apple Silicon）/ x64（Intel）。
- **你自己的桌面版 Stardew Valley 1.6.x：** 安装目录需包含 `Stardew Valley.dll`、`MonoGame.Framework.dll` 和 `Content/`（完整的 Windows 安装还包含 `Stardew Valley.exe`；缺少它时 preflight 只会给出警告）。不会打包或下载任何游戏文件。
- **SMAPI 模组（可选）：** 一个文件夹，其子文件夹是模组，每个模组带 `manifest.json`（也可以直接选择单个模组文件夹）。Mods 文件夹留空则构建无模组版本。支持：**SMAPI、Content Patcher、Harmony 模组、SVE、FTM、JSON 存档和系统 FPS 计数器**。
- **`prod.keys`（仅 NSP 输出需要）：** 你自己的主机密钥，请放在仓库之外。只会记住路径；文件以只读方式访问，内容永远不会显示、写入日志、复制或保存。
- **宿主工具：** `bash`（Windows 上为 Git Bash）、容器运行时（Docker 或 Podman）及工具链镜像 `stardewmapi-nx-toolchain:20260219-rel3-sdk-net10`、Python 3.12 和 .NET SDK 11.0.101。GUI 中的 **Run preflight** 或 CLI 中的 `provision` 会自动下载并配置缺失的便携工具（.NET SDK、Python、尽可能的容器运行时，以及通过 `scripts/docker/build_release_sdk_image.sh` 构建工具链镜像）。在 Windows 上，Git Bash 是 `provision` 唯一无法安装的宿主工具，它会输出如何安装 Git for Windows。
- **发布二进制：** <https://github.com/DreadLord025/StardewMAPI-nx/releases>。
- **首次运行：** 二进制会把内置运行时载荷解压到每用户数据目录，并在之后复用：Windows 为 `%LOCALAPPDATA%\StardewMAPI-nx\runtime\<hash>`，Linux 为 `$XDG_DATA_HOME/StardewMAPI-nx/runtime/<hash>`（仅支持绝对路径的 `XDG_DATA_HOME`）或 `~/.local/share/StardewMAPI-nx/runtime/<hash>`，macOS 为 `~/Library/Application Support/StardewMAPI-nx/runtime/<hash>`。删除该文件夹即可撤销；旧的哈希目录不会自动清理。

### Windows

#### Windows — GUI（推荐）

1. **下载** [发布页](https://github.com/DreadLord025/StardewMAPI-nx/releases) 中的 `StardewMAPI.nx.Builder.exe` 到任意文件夹。
2. **双击启动。** exe 未签名，因此首次启动时 SmartScreen 可能给出警告。不带参数启动会打开 Builder 窗口，并把内置运行时载荷解压到 `%LOCALAPPDATA%\StardewMAPI-nx\runtime\<hash>`。
3. **填写左侧设置面板：**
   - **Folders：** *Stardew Valley game folder* —— 含 `Stardew Valley.exe`、`Stardew Valley.dll`、`MonoGame.Framework.dll` 和 `Content/` 的桌面安装目录；*Mods folder (optional)* —— 子文件夹是带 `manifest.json` 的 SMAPI 模组；选择文件夹会扫描模组并把结果写入构建日志，留空则不构建模组；*Output folder* 和 *Work / cache folder* —— 两者都放在仓库之外（除非勾选 *Fresh prepare*，否则工作文件夹会在多次构建间复用）。
   - **Output：** *Output type* —— `Single-file NSP (install from the home menu)` 或 `SD package (NRO + sdcard/ layout)`；*Version string* —— 默认 `1.00`，会写入清单、文件名和 NACP。
   - **Build profile：** *AOT mode* —— `Fast`（默认，标准 Mono AOT，构建更快）或 `Optimized`（LLVM AOT + 泛型去重：AOT 阶段明显更久，代码更小更快）；*Fast JSON saves*（`--json-saves`）—— **默认开启**（强类型 `SJ01` + zlib JSON 主存档；旧 XML/zlib 存档仍可读取，`SaveGameInfo` 保持 XML）。
   - **Mods**（选择 Mods 文件夹后启用）：*Mod AOT inputs* —— `Full`（默认，全部模组程序集）或 `Minimal`（精简集合）。
   - **Build options：** *Generate ContentReaders.dll automatically*；*Fresh prepare*（从头重跑 prepare，`--fresh`）；*Transcode XNB LZX → LZ4*（默认关闭；Switch 上资源解码更快，NSP 更大）；*Performance logging*（默认关闭；在 launcher 日志中启用 `--fps-profile` 和 `--save-timing`）；*Docker (aot / link / nsp stages)* —— `Auto`、`Force Docker`、`Disable Docker`；*Content root*（可选，例如 `romfs:/Content`；NSP 构建已默认使用它）。
   - **NSP metadata**（仅 NSP 输出）：*prod.keys* —— 只保存路径，内容永远不会显示、写入日志、复制或保存；*Title ID* —— 默认 `0100535444570000`（Homebrew 范围）；*Title name*；*Icon* —— 256×256 JPEG（默认使用内置的 `scripts/nsp/icon-256.jpg`）。作者始终为 `DreadLord025`（没有作者输入框）。
   - **Advanced**（位于 *Show advanced options* 下）：*Link inputs folder*、*Docker image*、*CLI DLL override*、*Repository root override*。
4. **点击 Run preflight。** 缺少工具时会先自动运行 provision，然后检查所有项目并以 OK / WARN / FAIL / SKIP 行和 `Fix:` 提示列出；按提示修复 FAIL 行后重跑。在 Windows 上：
   - .NET SDK 11.0.101 和 Python 3.12.16 会便携安装到 `%LOCALAPPDATA%\StardewMAPI-nx\tools`。
   - 如果没有 Docker，会把 Docker Desktop 安装程序下载到 `%LOCALAPPDATA%\StardewMAPI-nx\downloads` 并以 `install --quiet --accept-license` 运行 —— 这一步需要管理员权限。安装完成后启动 Docker Desktop（有时需要注销或重启）。没有管理员权限时，日志会输出安装程序路径和手动步骤。
   - Docker 可用但镜像缺失时，会通过 `bash scripts/docker/build_release_sdk_image.sh` 构建 `stardewmapi-nx-toolchain:20260219-rel3-sdk-net10`（需要 `PATH` 中有 Git Bash 的 `bash`）。
5. **点击 Build。** 右侧显示阶段标签（`prepare → patch → [bake] → aot → link → package [→ nsp]`；设置 Mods 文件夹后会出现 `bake`）并实时输出日志。可使用 **Cancel build**、**Open output folder**、**Open stage logs**、**Copy output path**。
6. **获取结果：** NSP 构建输出 `<output>\StardewMAPI-nx-<version>.nsp` 和 `nsp-manifest.json`；SD 构建输出 `<output>\sdcard\`；两者都会生成 `<output>\build-manifest.json`（并保留 `build-plan.json`）。各阶段日志在 `<workdir>\logs\<stage>.log`。
7. **在 Switch 上安装** —— 见 [在 Switch 上安装](#install-switch)。

#### Windows — CLI

`StardewMAPI.nx.Builder.exe` 是 GUI；CLI 二进制 `stardewmapi-nx.exe` 位于其内置运行时载荷中。解压一次后即可在 PowerShell 中调用：

```powershell
# 解压运行时载荷；运行时位于 <dir>\<hash12>\
.\StardewMAPI.nx.Builder.exe --extract-runtime "$env:LOCALAPPDATA\StardewMAPI-nx\runtime-manual"

# 找到内置 CLI：<dir>\<hash12>\bin\stardewmapi-nx.exe
$cli = Get-ChildItem "$env:LOCALAPPDATA\StardewMAPI-nx\runtime-manual" -Directory |
  ForEach-Object { Join-Path $_.FullName "bin\stardewmapi-nx.exe" } |
  Select-Object -First 1
& $cli --version
```

然后用 `& $cli ...` 运行 CLI。`provision` 可直接使用；如果希望 `doctor`/`build` 也像 GUI 一样自动补装工具，请设置 `STARDEWMAPI_NX_PROVISION=1`：

```powershell
$env:STARDEWMAPI_NX_PROVISION = "1"   # 可选：doctor/build 前自动补装
& $cli provision --dry-run            # 只显示缺少什么 / 将安装什么，不做任何更改
& $cli provision                      # 下载并配置缺失工具 + 构建工具链镜像

& $cli doctor --game "C:\Program Files (x86)\Steam\steamapps\common\Stardew Valley" --mods "C:\Mods"
& $cli game inspect --path "C:\Program Files (x86)\Steam\steamapps\common\Stardew Valley" --mods "C:\Mods"
& $cli mods validate --mods "C:\Mods" --json -

# 构建带模组的 NSP（去掉 --nsp --keys 即为 SD 卡包）
& $cli build `
  --game-dir "C:\Program Files (x86)\Steam\steamapps\common\Stardew Valley" `
  --mods-dir "C:\Mods" `
  --workdir "$env:USERPROFILE\.cache\stardewmapi-nx" `
  --out-dir "$env:USERPROFILE\.cache\stardewmapi-nx\out" `
  --json-saves --nsp --keys "$env:USERPROFILE\.switch\prod.keys" --aot-mode optimized
```

从源码运行时，改用 PowerShell 包装脚本或 `dotnet run`：

```powershell
.\tools\stardewmapi-nx.ps1 build --game-dir "..." --mods-dir "..." --workdir "..." --out-dir "..." --json-saves --dry-run
dotnet run --project src\StardewMAPI.Nx.Cli -- build --game-dir "..." --mods-dir "..." --workdir "..." --out-dir "..."
```

从源码运行需要 .NET 11 SDK 及宿主工具（`bash`、Python、Docker + 工具链镜像）；自动补装对发布二进制默认开启，对源码检出可通过 `STARDEWMAPI_NX_PROVISION=1` 开启。

### Linux

#### Linux — GUI

1. **下载** [发布页](https://github.com/DreadLord025/StardewMAPI-nx/releases) 中的 `stardewmapi-nx-linux-x64`。
2. **赋予执行权限并启动：**
   ```bash
   chmod +x stardewmapi-nx-linux-x64
   ./stardewmapi-nx-linux-x64
   ```
   不带参数启动会打开 Builder 窗口（Avalonia），并把内置运行时载荷解压到 `$XDG_DATA_HOME/StardewMAPI-nx/runtime/<hash>`（仅支持绝对路径的 `XDG_DATA_HOME`）或 `~/.local/share/StardewMAPI-nx/runtime/<hash>`。
3. **填写左侧设置面板：**
   - **Folders：** *Stardew Valley game folder* —— 含 `Stardew Valley.dll`、`MonoGame.Framework.dll` 和 `Content/` 的桌面安装目录；*Mods folder (optional)* —— 子文件夹是带 `manifest.json` 的 SMAPI 模组；选择文件夹会扫描模组并把结果写入构建日志，留空则不构建模组；*Output folder* 和 *Work / cache folder* —— 两者都放在仓库之外（除非勾选 *Fresh prepare*，否则工作文件夹会在多次构建间复用）。
   - **Output：** *Output type* —— `Single-file NSP (install from the home menu)` 或 `SD package (NRO + sdcard/ layout)`；*Version string* —— 默认 `1.00`，会写入清单、文件名和 NACP。
   - **Build profile：** *AOT mode* —— `Fast`（默认，标准 Mono AOT，构建更快）或 `Optimized`（LLVM AOT + 泛型去重：AOT 阶段明显更久，代码更小更快）；*Fast JSON saves*（`--json-saves`）—— **默认开启**（强类型 `SJ01` + zlib JSON 主存档；旧 XML/zlib 存档仍可读取，`SaveGameInfo` 保持 XML）。
   - **Mods**（选择 Mods 文件夹后启用）：*Mod AOT inputs* —— `Full`（默认，全部模组程序集）或 `Minimal`（精简集合）。
   - **Build options：** *Generate ContentReaders.dll automatically*；*Fresh prepare*（从头重跑 prepare，`--fresh`）；*Transcode XNB LZX → LZ4*（默认关闭；Switch 上资源解码更快，NSP 更大）；*Performance logging*（默认关闭；在 launcher 日志中启用 `--fps-profile` 和 `--save-timing`）；*Docker (aot / link / nsp stages)* —— `Auto`、`Force Docker`、`Disable Docker`；*Content root*（可选，例如 `romfs:/Content`；NSP 构建已默认使用它）。
   - **NSP metadata**（仅 NSP 输出）：*prod.keys* —— 只保存路径，内容永远不会显示、写入日志、复制或保存；*Title ID* —— 默认 `0100535444570000`（Homebrew 范围）；*Title name*；*Icon* —— 256×256 JPEG（默认使用内置的 `scripts/nsp/icon-256.jpg`）。作者始终为 `DreadLord025`（没有作者输入框）。
   - **Advanced**（位于 *Show advanced options* 下）：*Link inputs folder*、*Docker image*、*CLI DLL override*、*Repository root override*。
4. **点击 Run preflight。** 缺少工具时会先自动运行 provision，然后检查所有项目并以 OK / WARN / FAIL / SKIP 行和 `Fix:` 提示列出；按提示修复 FAIL 行后重跑。在 Linux 上：
   - .NET SDK 11.0.101 和 Python 3.12.16 会便携安装到 `$XDG_DATA_HOME/StardewMAPI-nx/tools`（或 `~/.local/share/StardewMAPI-nx/tools`）。
   - 会使用已有的 Docker 或 Podman；两者都没有时，会把便携版 rootless Podman 6.2.1 安装到 `<data>/tools/podman`，无需 sudo。如果它无法在该机器上运行，日志会输出手动步骤，preflight 会报告失败。
   - 工具链镜像 `stardewmapi-nx-toolchain:20260219-rel3-sdk-net10` 缺失时通过 `scripts/docker/build_release_sdk_image.sh` 构建。
5. **点击 Build。** 右侧显示阶段标签（`prepare → patch → [bake] → aot → link → package [→ nsp]`；设置 Mods 文件夹后会出现 `bake`）并实时输出日志。可使用 **Cancel build**、**Open output folder**、**Open stage logs**、**Copy output path**。
6. **获取结果：** NSP 构建输出 `<output>/StardewMAPI-nx-<version>.nsp` 和 `nsp-manifest.json`；SD 构建输出 `<output>/sdcard/`；两者都会生成 `<output>/build-manifest.json`（并保留 `build-plan.json`）。各阶段日志在 `<workdir>/logs/<stage>.log`。
7. **在 Switch 上安装** —— 见 [在 Switch 上安装](#install-switch)。

#### Linux — CLI

同一个二进制既是 GUI 也是 CLI：不带参数打开 Builder，带参数则运行 CLI（委托给内置的 `bin/stardewmapi-nx`）。`--help` 和 `--version` 在进程内直接响应，不会解压运行时。

```bash
chmod +x stardewmapi-nx-linux-x64
./stardewmapi-nx-linux-x64 --version
./stardewmapi-nx-linux-x64 provision --dry-run     # 显示缺少什么 / 将安装什么
./stardewmapi-nx-linux-x64 provision               # 下载/配置缺失工具 + 构建工具链镜像

./stardewmapi-nx-linux-x64 doctor --game "$HOME/Stardew Valley" --mods "$HOME/Stardew Mods"
./stardewmapi-nx-linux-x64 game inspect --path "$HOME/Stardew Valley" --mods "$HOME/Stardew Mods"
./stardewmapi-nx-linux-x64 mods validate --mods "$HOME/Stardew Mods" --json -

# 带模组的 NSP
./stardewmapi-nx-linux-x64 build \
  --game-dir "$HOME/Stardew Valley" \
  --mods-dir "$HOME/Stardew Mods" \
  --workdir "$HOME/.cache/stardewmapi-nx" \
  --out-dir "$HOME/.cache/stardewmapi-nx/out" \
  --json-saves --nsp --keys "$HOME/.switch/prod.keys" --aot-mode optimized

# SD 卡包：同一条命令去掉 --nsp --keys
./stardewmapi-nx-linux-x64 build \
  --game-dir "$HOME/Stardew Valley" \
  --mods-dir "$HOME/Stardew Mods" \
  --workdir "$HOME/.cache/stardewmapi-nx" \
  --out-dir "$HOME/.cache/stardewmapi-nx/out" \
  --json-saves --aot-mode optimized
```

加上 `--dry-run` 可只打印计划阶段而不写入任何文件；`--help` 或 `build --help` 列出全部选项。从源码运行时使用 `tools/stardewmapi-nx.sh` 或 `dotnet run --project src/StardewMAPI.Nx.Cli -- ...`。

### macOS

#### macOS — GUI

1. **下载** [发布页](https://github.com/DreadLord025/StardewMAPI-nx/releases) 中的 `stardewmapi-nx-macos-arm64`（Apple Silicon）或 `stardewmapi-nx-macos-x64`（Intel）。
2. **赋予执行权限并启动：**
   ```bash
   chmod +x stardewmapi-nx-macos-arm64
   ./stardewmapi-nx-macos-arm64
   ```
   发布版使用 ad-hoc 签名。如果 Gatekeeper 阻止运行，请右键点击二进制 → **Open**（确认一次），或移除隔离属性：`xattr -dr com.apple.quarantine stardewmapi-nx-macos-arm64`。不带参数启动会打开 Builder 窗口（Avalonia），并把内置运行时载荷解压到 `~/Library/Application Support/StardewMAPI-nx/runtime/<hash>`。
3. **填写左侧设置面板：**
   - **Folders：** *Stardew Valley game folder* —— 含 `Stardew Valley.dll`、`MonoGame.Framework.dll` 和 `Content/` 的桌面安装目录；*Mods folder (optional)* —— 子文件夹是带 `manifest.json` 的 SMAPI 模组；选择文件夹会扫描模组并把结果写入构建日志，留空则不构建模组；*Output folder* 和 *Work / cache folder* —— 两者都放在仓库之外并位于 `/Users` 下，以便 Docker Desktop / Colima 挂载（除非勾选 *Fresh prepare*，否则工作文件夹会在多次构建间复用）。
   - **Output：** *Output type* —— `Single-file NSP (install from the home menu)` 或 `SD package (NRO + sdcard/ layout)`；*Version string* —— 默认 `1.00`，会写入清单、文件名和 NACP。
   - **Build profile：** *AOT mode* —— `Fast`（默认，标准 Mono AOT，构建更快）或 `Optimized`（LLVM AOT + 泛型去重：AOT 阶段明显更久，代码更小更快）；*Fast JSON saves*（`--json-saves`）—— **默认开启**（强类型 `SJ01` + zlib JSON 主存档；旧 XML/zlib 存档仍可读取，`SaveGameInfo` 保持 XML）。
   - **Mods**（选择 Mods 文件夹后启用）：*Mod AOT inputs* —— `Full`（默认，全部模组程序集）或 `Minimal`（精简集合）。
   - **Build options：** *Generate ContentReaders.dll automatically*；*Fresh prepare*（从头重跑 prepare，`--fresh`）；*Transcode XNB LZX → LZ4*（默认关闭；Switch 上资源解码更快，NSP 更大）；*Performance logging*（默认关闭；在 launcher 日志中启用 `--fps-profile` 和 `--save-timing`）；*Docker (aot / link / nsp stages)* —— `Auto`、`Force Docker`、`Disable Docker`；*Content root*（可选，例如 `romfs:/Content`；NSP 构建已默认使用它）。
   - **NSP metadata**（仅 NSP 输出）：*prod.keys* —— 只保存路径，内容永远不会显示、写入日志、复制或保存；*Title ID* —— 默认 `0100535444570000`（Homebrew 范围）；*Title name*；*Icon* —— 256×256 JPEG（默认使用内置的 `scripts/nsp/icon-256.jpg`）。作者始终为 `DreadLord025`（没有作者输入框）。
   - **Advanced**（位于 *Show advanced options* 下）：*Link inputs folder*、*Docker image*、*CLI DLL override*、*Repository root override*。
4. **点击 Run preflight。** 缺少工具时会先自动运行 provision，然后检查所有项目并以 OK / WARN / FAIL / SKIP 行和 `Fix:` 提示列出；按提示修复 FAIL 行后重跑。在 macOS 上：
   - .NET SDK 11.0.101 和 Python 3.12.16 会便携安装到 `~/Library/Application Support/StardewMAPI-nx/tools`。
   - 会使用已有的 `docker`、`podman` 或 `colima`。如果装有 Homebrew，缺失的 `docker`/`colima` 会通过 `brew install docker colima` 安装并以 `colima start --cpu 4 --memory 8` 启动。没有 Homebrew 时，日志会输出 Homebrew 命令和 Docker Desktop 的 `.dmg` 链接（不会自动以管理员权限安装）。构建前请先启动容器运行时。
   - 工具链镜像 `stardewmapi-nx-toolchain:20260219-rel3-sdk-net10` 缺失时通过 `scripts/docker/build_release_sdk_image.sh` 构建。
5. **点击 Build。** 右侧显示阶段标签（`prepare → patch → [bake] → aot → link → package [→ nsp]`；设置 Mods 文件夹后会出现 `bake`）并实时输出日志。可使用 **Cancel build**、**Open output folder**、**Open stage logs**、**Copy output path**。
6. **获取结果：** NSP 构建输出 `<output>/StardewMAPI-nx-<version>.nsp` 和 `nsp-manifest.json`；SD 构建输出 `<output>/sdcard/`；两者都会生成 `<output>/build-manifest.json`（并保留 `build-plan.json`）。各阶段日志在 `<workdir>/logs/<stage>.log`。
7. **在 Switch 上安装** —— 见 [在 Switch 上安装](#install-switch)。

#### macOS — CLI

同一个二进制既是 GUI 也是 CLI：不带参数打开 Builder，带参数则运行 CLI（委托给内置的 `bin/stardewmapi-nx`）。Apple Silicon 使用 `stardewmapi-nx-macos-arm64`，Intel 使用 `stardewmapi-nx-macos-x64`；`--help` 和 `--version` 在进程内直接响应，不会解压运行时。

```bash
chmod +x stardewmapi-nx-macos-arm64
./stardewmapi-nx-macos-arm64 --version
./stardewmapi-nx-macos-arm64 provision --dry-run     # 显示缺少什么 / 将安装什么
./stardewmapi-nx-macos-arm64 provision               # 下载/配置缺失工具 + 构建工具链镜像

./stardewmapi-nx-macos-arm64 doctor --game "$HOME/Stardew Valley" --mods "$HOME/Stardew Mods"
./stardewmapi-nx-macos-arm64 game inspect --path "$HOME/Stardew Valley" --mods "$HOME/Stardew Mods"
./stardewmapi-nx-macos-arm64 mods validate --mods "$HOME/Stardew Mods" --json -

# 带模组的 NSP
./stardewmapi-nx-macos-arm64 build \
  --game-dir "$HOME/Stardew Valley" \
  --mods-dir "$HOME/Stardew Mods" \
  --workdir "$HOME/.cache/stardewmapi-nx" \
  --out-dir "$HOME/.cache/stardewmapi-nx/out" \
  --json-saves --nsp --keys "$HOME/.switch/prod.keys" --aot-mode optimized

# SD 卡包：同一条命令去掉 --nsp --keys
./stardewmapi-nx-macos-arm64 build \
  --game-dir "$HOME/Stardew Valley" \
  --mods-dir "$HOME/Stardew Mods" \
  --workdir "$HOME/.cache/stardewmapi-nx" \
  --out-dir "$HOME/.cache/stardewmapi-nx/out" \
  --json-saves --aot-mode optimized
```

加上 `--dry-run` 可只打印计划阶段而不写入任何文件；`--help` 或 `build --help` 列出全部选项。从源码运行时使用 `tools/stardewmapi-nx.sh` 或 `dotnet run --project src/StardewMAPI.Nx.Cli -- ...`。

### CLI 选项、输出与退出码（所有平台）

完整参考见 CLI 帮助（`--help`、`build --help`、`provision --help` 等）。常用选项：

| 选项 | 含义 |
| --- | --- |
| `--game-dir <dir>`（别名 `--game`、`--path`） | Stardew Valley 安装目录。 |
| `--mods-dir <dir>`（别名 `--mods`） | Mod root folder; `build`/`plan` accept one root (multiple roots fail with `MULTIPLE_MODS_ROOTS`); baked when present. |
| `--workdir <dir>` | 各阶段的工作/缓存目录（默认 `~/.cache/stardewmapi-nx`）。 |
| `--out-dir <dir>`（别名 `--output`、`-o`） | Output directory for `build-manifest.json`, `nsp-manifest.json`, the `.nsp` or `sdcard/` (default: `STARDEWMAPI_NX_OUT_DIR` or `<workdir>/dist`). |
| `--nsp` / `--keys <path>` | 运行 NSP 打包阶段；`prod.keys` 路径（只读，永不复制或打印）。 |
| `--json-saves` | 生成 `SaveSerialization.dll`，并将主存档切换为强类型 JSON（`SJ01` + zlib）。 |
| `--no-bake` | 即使存在模组也跳过 bake 阶段。 |
| `--aot-mode fast\|optimized` | AOT 配置：`fast`（默认）或 `optimized`（LLVM AOT + 泛型去重；构建更久，代码更小更快）。 |
| `--lz4-xnb` | 在 package/NSP 阶段将 XNB 的 LZX 转码为原始 LZ4（默认关闭）。 |
| `--perf-logging` / `--no-perf-logging` | 强制开启或关闭 stage_patch 性能诊断（`--fps-profile` + `--save-timing`）；CLI 帮助说明直接 CLI 构建默认开启，而 GUI 构建在未勾选 *Performance logging* 时会传入 `--no-perf-logging`。 |
| `--docker` / `--no-docker` | Force or disable Docker wrapping of the aot/link/nsp stages (default: auto - Docker on Windows/macOS, and on Linux without both devkitPro and mono-nx SDK). |
| `--fresh` | 从头重跑 prepare（`stage_prepare.sh --clean`）。 |
| `--json`、`--dry-run`、`--help`、`--version` | JSON 输出、只打印计划不写文件、帮助、版本。 |

**输出：** `<output>/StardewMAPI-nx-<version>.nsp` + `nsp-manifest.json`，或 `<output>/sdcard/`；`<output>/build-manifest.json` 和 `build-plan.json`；各阶段日志在 `<workdir>/logs/<stage>.log`。

**退出码：** `0` 成功；`1` 错误 / 无效输入（包括下载、校验和、解压或镜像构建失败以及验证失败）；`2` 用法错误（参数错误或未知命令）；`3` 缺少前提或需要手动操作（例如 Docker 守护进程未运行）；构建阶段失败时会传播该阶段自己的非零退出码。

<a id="install-switch"></a>

### 在 Switch 上安装（所有平台）

**方式 A —— 单文件 NSP。** 在带签名补丁（sys-patch/sigpatches）的 CFW 主机上，通过 DBI over MTP 安装 `<output>/StardewMAPI-nx-<version>.nsp`，然后从主菜单启动新的 Homebrew 应用。NSP 会作为普通 Homebrew 应用安装，并在其 RomFS 中嵌入 Content、Mods 和 `smapi-internal`。

**方式 B —— SD 卡包。** 将 `<output>/sdcard/` 的内容复制到 SD 卡根目录，得到 `/switch/StardewMAPI-nx.nro` 和 `/switch/StardewMAPI-nx/...`，然后从 hbmenu 启动 `/switch/StardewMAPI-nx.nro`。

**首次启动与运行时数据（两种方式相同）：**

- 首次启动时，启动器会按需把内置数据镜像到 `/switch/StardewMAPI-nx/`：对于 NSP 构建，内置的 `Mods/` 和 `smapi-internal/` 会从 NSP 的 RomFS 复制到 SD 卡（内置目录树未变化时，后续启动会跳过复制），`Content/ContentHashes.json` 会镜像到 `/switch/StardewMAPI-nx/Content/`，而 Content 本身从 RomFS 读取。SD 卡包已经在 `/switch/StardewMAPI-nx/` 下包含 `Content/`、`Mods/` 和 `smapi-internal/`。
- 首次启动时会从主机的官方存档数据中导入现有的 Switch 存档。
- 数据与存档位于 `/switch/StardewMAPI-nx/home/`；日志位于 `/switch/StardewMAPI-nx/logs/`，每次运行一个启动器日志，路径为 `logs/launcher/launcher-*.log`；SMAPI 存档备份位于 `/switch/StardewMAPI-nx/save-backups/`。
- 可选的 `/switch/StardewMAPI-nx/managed.env`（每行一个 `KEY=VALUE`）无需重新构建即可覆盖运行时调优参数。

<a id="roadmap"></a>

## 路线图

项目在 1.1.2-hotfix 版本进入稳定状态。后续为渐进式改进：更大的模组集合与更多动态 Harmony/转译器模式、进一步优化加载与帧时间，以及整体打磨。

<a id="credits"></a>

## 致谢

特别感谢所有原作者：

- **Eric "ConcernedApe" Barone** 与 Stardew Valley 团队 —— 创造了这款游戏。
- **Pathoschild 与 SMAPI 贡献者** —— SMAPI、工具包与模组生态。
- **jackson-72811** —— 最初的 Switch-Smapi 项目，是本移植的起点。
- **Sickhead Games** 与 **MonoGame 团队** —— MonoGame 及其主机/Vulkan 后端。
- **Atmosphere-NX 与 UltraNX (redraz)** —— 用于硬件验证的 CFW/Homebrew 生态。
- **devkitPro、libnx、switch-tools、Mesa / NVK、SDL2 与 FAudio 贡献者** —— 开源 Homebrew 工具链。
- **Andreas Pardeike 与 Harmony / MonoMod 贡献者** —— Harmony 与运行时补丁。
- **exelix11 与 JohnUzoka** —— mono-nx / dotnet_runtime；**pixelomer 与 zxkzxx** —— mono-nx 的 LLVM AOT 工作与 Stardew-on-Switch 研究。
- **masagrator** —— SaltyNX 与 NX-FPS 共享块协议。
- **StardewModders、NeXium 模拟器开发者、rlaphoenix (hacBrewPack) 与 SciresM (hactool)** —— 参考程序集、模拟器与 NSP 打包工具。
- 所有 Stardew Valley 与 Switch Homebrew 社区的模组作者、测试者和贡献者。

`external/Switch-Smapi` 中的 Switch-Smapi 分支作为插件嵌入（SMAPI no-JIT 兼容层、`0Harmony` 门面、模组语义），而不是 Atmosphère 系统模块。

<a id="docs"></a>

## 文档

- [架构](docs/ARCHITECTURE.md) —— 组件、流水线、运行时与技术约束。
- [分支与上游项目](docs/FORKS.md) —— 已发布的基础分支、改动与上游链接。
- [第三方声明](THIRD_PARTY_NOTICES.md) —— 许可证与上游链接。
- [构建脚本 README](scripts/README.md) 与 [GUI README](src/StardewMAPI.Nx.Gui/README.md) —— 各阶段、选项、清单与退出码。
- [系统设计](docs/superpowers/specs/2026-12-19-stardewmapi-nx-design.md) 与 [bring-up 记录](docs/plans/2026-12-19-initial-plan.md)。
- 研究与性能笔记见 [`docs/research/`](docs/research/)。

<a id="license"></a>

## 许可证与法律声明

- **项目许可证：** [MIT](LICENSE)（Copyright © 2026 DreadLord025）。第三方组件保留各自许可证 —— 见 [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md) 与 [docs/FORKS.md](docs/FORKS.md)。
- **不含专有材料：** 本仓库与发布版不包含任何 Stardew Valley 游戏文件或资源、模组二进制、Nintendo SDK、Sickhead BRUTE、主机密钥（`prod.keys`）或 title keys。
- **仅用于 Homebrew：** 未签名 NSP 需要带签名补丁的 CFW/Homebrew 主机。本项目仅用于你合法拥有的游戏的个人使用，不用于盗版或再分发游戏内容。
