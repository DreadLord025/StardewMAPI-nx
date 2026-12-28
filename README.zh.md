[English](README.md) | [Русский](README.ru.md) | [Українська](README.uk.md) | **中文**

<div align="center">

# StardewMAPI-nx

**离线 Homebrew 构建器：将你自己的桌面版 Stardew Valley 与 SMAPI 模组打包成自包含的 Nintendo Switch 应用——全程序提前编译，无需 JIT。**

[![Status](https://img.shields.io/badge/status-stable-22C55E?style=for-the-badge)](#roadmap)
[![Version](https://img.shields.io/badge/version-1.1.1-hotfix-3B82F6?style=for-the-badge)](https://github.com/DreadLord025/StardewMAPI-nx/releases/tag/v1.1.1-hotfix)
[![License](https://img.shields.io/badge/license-MIT-22C55E?style=for-the-badge)](LICENSE)
[![Host](https://img.shields.io/badge/host-Windows%20%7C%20Linux%20%7C%20macOS-3B82F6?style=for-the-badge)](#quick-start)
[![Target](https://img.shields.io/badge/target-Switch%20homebrew-E11D48?style=for-the-badge)](#how-it-works)

</div>

StardewMAPI-nx 是一个面向个人使用的独立 Homebrew 项目。它不会修改官方 eShop 版本，也不包含任何游戏文件、模组二进制或主机密钥：你需要提供自己的 Stardew Valley 1.6.x 安装、模组，以及（构建 NSP 时的）`prod.keys`。

> **状态：stable，版本 1.1.1-hotfix。** 已在真实 Switch V2（HOS 23.6.0，Atmosphère/UltraNX）上用 28 个模组的整合包验证通过——包括 SMAPI、Content Patcher、Harmony 模组、SVE、FTM、JSON 存档和系统 FPS 计数器。

<a id="features"></a>

## 主要特性

- **无 JIT 运行模组。** Switch Homebrew 应用没有 JIT 和解释器，因此游戏、运行时、SMAPI 与模组全部提前编译。构建器静态分析每个模组，离线应用受支持的 Harmony 补丁与转译器，生成 API 代理，烘焙模组目录，并嵌入带 `0Harmony` 门面的 no-JIT SMAPI 兼容层。
- **基于 Mesa NVK 的 Vulkan 图形。** 运行时为 MonoGame DesktopVK，链接静态 NVK 驱动（`turbo-switch-vulkan`），并使用打过补丁的 SDL2 与 FAudio 处理音频、输入和 HD 震动。
- **底座与掌机双模式。** 固定逻辑画布：底座输出 1080p，掌机 720p，并可在游戏选项中切换 Full HD。
- **面向主机的存档。** 生成的强类型 JSON 序列化器替代基于反射的 XML 作为主存档格式（旧 XML/zlib 存档仍可读取），首次启动时还可从主机导入现有的 Switch 存档。
- **更快的加载与更稳的帧率。** 见下方要点。
- **Switch 集成：** 所有文本输入框使用真正的系统屏幕键盘，Switch 按键图标，Status Monitor / Horizon OC 中的系统 FPS 计数器（通过 SaltyNX NX-FPS），以及可选的 SD 文件 `managed.env`（无需重新构建即可调整运行时参数）。
- **全平台 GUI 与 CLI。** Windows（WPF Builder）、Linux 与 macOS（Avalonia Builder，同一二进制也可作为 CLI）提供单文件发布版，内置运行时载荷并自动配置缺失的宿主工具。

### 性能与加载优化（1.1.1-hotfix）

- **LLVM AOT + 泛型实例去重**（.NET 10 LTS）：代码更小、更快。
- **NPC 更新 LOD：** 不在玩家当前地点的 NPC、怪物和其他角色以较低频率更新，并同步缩放移动速度。
- **SMAPI 热路径：** 脏跟踪 watchers、增量背包/箱子快照、更轻量的事件触发，以及对相同重复模组错误的节流——过时的模组不再刷屏日志或拖慢帧率。
- **加载：** 后台 XNB 预取与载荷缓存、惰性图块表存在性探测（建图时不加载完整纹理）、通用空闲内容缓存淘汰、可选 LZX→LZ4 转码，以及强类型 JSON 存档。
- **渲染：** 更快的 SpriteBatch 排序/刷新、独立精灵顶点缓冲、采样器/矩阵缓存、xTile 绘制与图块边界缓存。
- **28 模组整合包实测（默认频率）：** 农场约 58–60 FPS（此前约 38），农场加载约 24 秒（此前约 45 秒），内存占用明显降低。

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

## 快速开始

**要求：** Windows、Linux 或 macOS 宿主机（Linux 工具链需要 Docker）、带子模块的 Git、你自己的桌面版 Stardew Valley 1.6.x 副本、你的模组，以及用于 NSP 的 `prod.keys`（绝不会复制到仓库或日志中）。

```bash
# 构建带模组的 NSP（去掉 --nsp/--keys 得到 SD 卡 NRO 包）
bash scripts/docker/build_release_sdk_image.sh
dotnet run --project src/StardewMAPI.Nx.Cli -- build \
  --game-dir "/path/to/Stardew Valley" \
  --mods-dir "/path/to/Mods" \
  --workdir "$HOME/.cache/stardewmapi-nx" \
  --out-dir "$HOME/.cache/stardewmapi-nx/out" \
  --nsp --keys "/path/to/prod.keys"
```

或者下载对应系统的发布二进制并使用 Builder GUI（或以 CLI 参数运行同一二进制）。

- `stardewmapi-nx doctor` 检查宿主机是否就绪；`--help` 列出所有选项。
- 在 CFW 主机上通过 DBI over MTP 安装 NSP，或把 `sdcard/`（NRO 与 `/switch/StardewMAPI-nx/`）复制到 SD 卡，然后从主菜单 / hbmenu 启动。
- 发布二进制与说明：<https://github.com/DreadLord025/StardewMAPI-nx/releases>。

<a id="roadmap"></a>

## 路线图

项目在 1.1.1-hotfix 版本进入稳定状态。后续为渐进式改进：更大的模组包与更多动态 Harmony/转译器模式、进一步优化加载与帧时间，以及整体打磨。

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
