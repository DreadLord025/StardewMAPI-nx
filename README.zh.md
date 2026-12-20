**English** | [Русский](README.ru.md) | [Українська](README.uk.md) | **中文**

<div align="center">

# StardewMAPI-nx

**离线 AOT 模组烘焙器与运行时移植：将你自有的桌面版 Stardew Valley 1.6.15.x 和 SMAPI 模组构建成 Nintendo Switch 自制程序 NRO。**

[![Status](https://img.shields.io/badge/status-early%20preview-F59E0B?style=for-the-badge)](#status)
[![License](https://img.shields.io/badge/license-MIT-22C55E?style=for-the-badge)](LICENSE)
[![Host](https://img.shields.io/badge/host-Windows%20%7C%20Linux-3B82F6?style=for-the-badge)](#requirements)
[![Target](https://img.shields.io/badge/target-Switch%20homebrew%20NRO-E11D48?style=for-the-badge)](#how-it-works)
[![.NET](https://img.shields.io/badge/.NET-11-7C3AED?style=for-the-badge)](#requirements)
[![Toolchain](https://img.shields.io/badge/toolchain-Docker%20%7C%20WSL2-0EA5E9?style=for-the-badge)](#requirements)

</div>

> [!IMPORTANT]
> **早期预览——主机端工具已实现，运行时启动仍在进行中。** 解决方案构建 0 警告，**714 项测试全部通过**：`Core`（98）、`Analyzer`（11）、`Packaging`（29）、`SwitchAssets`（61）、`Patcher`（25）、`GamePatcher`（104）、`Baking`（76）、`ContentReaders`（64）、`NativeStubs`（70）、`Xnb`（70）、`Proxies`（53）与 `stardewmapi-nx` CLI（53）。主机端命令（`doctor`、`game inspect`、`mods inspect`、`mods validate`、`analyze`、`plugin list|probe`、`plan`、`build` 脚手架、`version`）均可运行。**Mono AOT hello-world NRO**（`native/hello`）已构建，并已在 NeXium 以及真实 Switch V2（Mariko，HOS 23.6.0，UltraNX 3.1 R4）上以 `MONO_AOT_MODE_FULL` 验证启动。**原生 Vulkan NVK smoke NRO**（`native/vk-smoke`，`VK_NN_vi_surface`，1280×720 RGBA8，FIFO，3 张交换链图像）在 NeXium 以及**真实 Switch V2** 上呈现 300 帧并通过 PASS（硬件验证：干净返回 hbmenu）。**MonoGame DesktopVK smoke NRO**（`mg-smoke.nro` —— `libmgruntime.a`、补丁版 SDL2 Vulkan WSI、FAudio、NVK）以 60 Hz 清除 300 帧并在 NeXium 与**真实 Switch V2** 上通过 PASS（硬件验证：纯 CornflowerBlue ~5 秒，干净返回菜单）。Stardew 在 MonoGame DesktopVK/NVK 上的完整启动与实际 Stardew NRO 生成**尚未完成**：`build` 目前只生成构建计划和阶段脚本骨架，尚不能生成可玩的 NRO。

---

## 目录

- [概述](#overview)
- [状态与路线图](#status)
- [工作原理](#how-it-works)
- [Switch-Smapi 嵌入式插件](#switch-smapi)
- [环境要求](#requirements)
- [计划中的 CLI](#planned-cli)
- [仓库结构](#layout)
- [开始使用](#getting-started)
- [许可证](#license)
- [文档](#docs)
- [致谢与免责声明](#credits)

---

<a id="overview"></a>

## 概述

**StardewMAPI-nx** 是一个开源工具链，目标是把你自有的桌面版 **Stardew Valley 1.6.15.x**（Steam、GOG 或任何等效的本地安装）与一组 **SMAPI 模组**，构建成一个自包含的 **Nintendo Switch 自制程序 NRO**，并将模组提前编译（AOT）进去。

游戏和模组都在 **Windows 或 Linux 主机上离线处理**。Switch 专用展示资源（例如手柄按键图标）可以选择性地从你自己的 Switch 转储中叠加。本仓库不随附或分发任何游戏文件。

| 它是 | 它不是 |
| --- | --- |
| 为你自有的桌面游戏和 SMAPI 模组提供的离线 AOT 构建器 | 面向 Switch eShop 官方游戏的模组加载器 |
| 基于开放组件（`mono-nx`、MonoGame DesktopVK、Mesa NVK、SDL2、FAudio、libnx）的自制程序 NRO | Stardew Valley、模组、主机密钥或游戏转储的分发渠道 |
| 面向 ARM64 / Horizon OS 的提前编译流水线（Mono AOT + LLVM） | 基于 JIT 的运行时；添加或修改模组需要重新构建 NRO |
| 不使用官方 Switch 游戏的自制程序项目 | 与 ConcernedApe、SMAPI、Nintendo 或 devkitPro 存在关联或获得其认可 |

> **一句话概括流水线：** 你的游戏 + 你的模组 → 离线 Harmony IL 重写 → Mono AOT + LLVM → 链接 Vulkan 的 NRO → SD 卡负载。

---

<a id="status"></a>

## 状态与路线图

> **当前阶段：** 阶段 1 —— 主机端工具已实现（早期预览）；阶段 2 —— Mono AOT hello-world NRO 已在 NeXium 中启动，渲染器与游戏启动仍在进行中。

| 阶段 | 内容 | 状态 |
| --- | --- | --- |
| **0 —— 脚手架** | 仓库设置、`external/Switch-Smapi` 子模块、设计/计划、文档、CI | **完成** |
| **1 —— Host builder MVP** | 游戏验证、Mod 依赖图、分析器、离线 Harmony 修补器原型、插件主机、CLI、打包、Switch 资源差异、测试 | **已实现**（CLI 覆盖 `game inspect`、`mods inspect`、`mods validate`、`analyze`、`plan`、`build` 脚手架；运行时阶段接入进行中） |
| **2 —— 运行时启动** | Mono AOT hello-world NRO、DesktopVK + NVK 渲染器、原版游戏启动 | **进行中**（libnx smoke NRO 与 Mono AOT hello-world NRO 已在 NeXium 中启动；Mono AOT hello-world 已在真实 Switch V2 硬件上验证；原生 Vulkan NVK smoke NRO 已在 NeXium 与真实 Switch V2 硬件上通过 PASS；Stardew 托管程序集 AOT 编译可行性验证通过——`Stardew Valley.dll` 53,976/53,999 方法、28.5 秒，裁剪后 72 个 DLL 中 71 个编译成功（见 `docs/research/stardew-aot-spike.md`）；`stage_aot.sh` 已加固并通过端到端验证（14 个游戏输入 → 71 个裁剪程序集 → 71/71 AOT，231,963/232,780 方法，124.8 秒）；MonoGame DesktopVK `mgruntime` 已构建（`libmgruntime.a`、带 Vulkan WSI 的补丁版 `libSDL2.a`、`libFAudio.a`），`mg-smoke.nro`（Mono AOT + NVK 的 MonoGame 清屏）在 NeXium 中通过 PASS——60 Hz 下 300 帧 CornflowerBlue；**已在真实 Switch V2 硬件上验证** —— 干净返回菜单；原生启动器 + `stage_link.sh` 已端到端验证（`stage_aot` hello → 61.5 MB NRO → NeXium 启动）；XNB 资源审计（3,550 个文件、57 种 reader 类型；1,019 张贴图全部为 `Color`）+ 重建的 Vulkan `ShadowRemove` 效果 XNB（1,486 B，已离线验证）（`docs/research/xnb-effects-audit.md`）；**完整 vanilla 管线已链接**：`stage_patch` v2（GamePatcher 9/9 + MonoGame 替换 + NativeStubs 2,963 个桩）→ `stage_aot`（71 个 DLL，231,775/232,595 方法，`.text` 96.5 MiB）→ `stage_link` → `StardewMAPI-nx.nro` 225,352,060 B；NeXium 启动到达托管 `Main`，首个失败为 `GameRunner..ctor` 的 JIT 尝试（缺少 13 个 MonoGame API）+ `GetFolderPath` Debug.Fail（`docs/research/vanilla-nro-bringup.md`）；修复进行中；**MonoGame smoke ladder 第 2 级在 NeXium 中通过 PASS**——`SpriteBatch`/`SpriteEffect` + `BasicEffect`（`mw3d draws=600`）、SDL 映射手柄、FAudio 音调、27/27 像素快照（`mg-smoke2.nro` 77.7 MB 已部署到 SD 供硬件测试）；链接变通方案（`.mono_aot_method_tables` 链接脚本/specs + 105 个弱 BCL-native 桩）与启动器 HOME 修复已入库——仅用仓库脚本即可链接 vanilla NRO 225,352,060 B（0 undefined），NeXium 已通过 `Program.WriteLog`，游戏写出 `ErrorLogs/NullPlayer_*.txt`（首个失败曾是 `GameRunner..ctor` JIT）；**MonoGame 托管兼容 DLL 已构建**（`native/monogame-compat`：对照 Stardew 引用 0 缺失类型/成员，96 类型/454 成员；AOT `Stardew Valley.dll` 46,265/46,288，跳过 47→23，`GameRunner..ctor` 已编译；总计 231,833/232,629，`.text` 96.60 MB）；`mg-smoke2` 首次硬件实测确认手柄（10 次摇杆事件）与 FAudio 蜂鸣声，但精灵撕裂/闪烁——已在 `native/mgruntime/patches/monogame-buffer-sync.patch` 修复（NVK 非一致性映射动态缓冲缺少 VMA flush + 在途 discard 缓冲复用；新 NRO **已在硬件上验证 PASS**：精灵与渐变四边形稳定、可移动方块、可听见蜂鸣、50 次输入事件）；**vanilla bring-up v3**（compat DLL + HOME + `sdmc:/stardew/Content`）：启动通过 `GameRunner..ctor`、NVK/SDL 初始化、XACT wave banks、`ContentHashes.json`，并从 SD 通过反射 reader 加载 XNB，随后在 `Data/Weapons.xnb` 处因 `Ran out of trampolines of type 0 ... (limit 4096)` 中止；诊断用 `ntrampolines=65536` 可加载全部 `Data/*`、`LooseSprites`、`Maps`、`Lighting`、`Cursors`、`TileSheets`、`Characters/Farmer`，然后在 `Characters/Farmer/pants.xnb` 纹理上传处遇到 `VK_ERROR_OUT_OF_DEVICE_MEMORY`（NeXium 来宾内存；96 个活跃 GPU 分配 = 287 MB，0 释放）（`docs/research/vanilla-nro-bringup-v3.md`）；`stage_aot.sh` 新增 AOT trampoline 池（`ntrampolines`，默认 65536，最小可用 4608；其他池用 `AOT_TRAMPOLINE_OPTIONS`）：65536 可加载全部 51 个 XNB（`Data/*`、`LooseSprites`、`Maps`、`TileSheets`、`Characters/Farmer/{hairstyles,shirts,pants}`），随后遇到 GPU OOM；每个 trampoline 约 +28 B `.text`，NRO 相对 4096 增加 1.72 MB；`docs/research/aot-trampolines.md`）；**ContentReaders**：`StardewMAPI.Nx.ContentReaders` 生成 `ContentReaders.dll`（176,640 B，SHA-256 `f5387c8f…2022`；最初仅 Color 的构建为 173,568 B `b8fcf29d…8210`；v5 新增 Dxt1/3/5 字体图集解码），通过 `ContentTypeReaderManager.AddTypeCreator` 注册全部 333 个 XNB reader 字符串（注册 323 个——317 个 MonoGame 封闭泛型、4 个内部 reader 的烘焙替换、2 个直接 `xTile`/`BmFont`——另有 10 个已预注册；0 个未映射；桌面探针验证 333/333 精确键；10 个真实 XNB 通过生成的 reader 加载），新增 GamePatcher 遍 `register-baked-content-readers` 在 `Game1::.ctor` 中插入 `ContentReaderRegistration.Register()`（`--content-readers`；真实程序集应用已验证）；设备端 AOT/NeXium 端到端尚未运行（`docs/research/content-readers.md`）；**`XmlSerializer` 探针**：`native/xml-probe`（22 个 AOT 模块，NRO 96,736,440 B）在 NeXium 中 PASS——mono-nx full AOT 报告 `IsDynamicCodeSupported=false`，因此 BCL `XmlSerializer` 走 `ReflectionOnly` reader/writer 路径，对所有 Stardew 形状的模式生成与桌面 .NET 9 逐字节相同的 XML（8/10 通过；2 个预期内的 `IDictionary` BCL 限制失败）；无需变通（`docs/research/xmlserializer-aot.md`）；**NeXium 内存根因**（`docs/research/nexium-memory.md`）：`VK_ERROR_OUT_OF_DEVICE_MEMORY` 来自来宾 libnx/newlib 堆的一半（NeXium 硬编码 1.5 GiB NRO 堆中的 768 MiB）——NVK 用 `memalign()` 从中分配全部 GPU 内存，且没有任何 env/config/CLI 开关；重建的内存补丁 NeXium（堆 `0xCC000000`，1632+1632 MiB 拆分）可越过 `pants.xnb`、编译着色器并在 Dynarmic 下呈现首帧（堆峰值 950.5 MiB；Rustarmic 在 `nak_rs` 中发散；未修改原版二进制与用户 `%APPDATA%\NeXium`；硬件上 ~3.1 GB 堆拆分 1574+1570 MB 不受影响））；**Vanilla bring-up v5——进入标题界面渲染循环**：`stage_patch --content-readers`（compat MonoGame + 10 个补丁遍，含 `register-baked-content-readers`；Stardew Valley.dll 5,390,848 B `013d50cf…`）→ `stage_aot`（15 个根，72 个模块含 `ContentReaders.dll` 3,723/3,723，235,556/236,352 方法，`ntrampolines=65536`）→ `stage_link` → **NRO 229,931,816 B SHA-256 `f4effed3…c07d5`**；首次启动暴露 23 个 Dxt3 SpriteFont 图集 → `BakedTexture2DReader` 现可解码 Dxt1/3/5（`BakedDxt`，与 MonoGame `DxtUtil` 逐字节一致；`ContentReaders.dll` 176,640 B `f5387c8f…2022`）；在 NeXium 0.1.0（打补丁 1632+1632 MB 与**原版** 1024+512 MB 堆拆分）中 NRO 稳定运行 **60 Hz 呈现循环 4+ 分钟**（13,200 帧，0 错误，无 `ErrorLogs/`，注入输入运行 3,000 帧）——NeXium 中纹理不可见（缺少 NVK compute 纹理上传）；硬件测试待做（`docs/research/vanilla-nro-bringup-v5.md`）；OOM v4：libnx/newlib 768 MB 半区被 466 MiB FAudio XACT 拷贝 + NVK 耗尽；mgruntime VMA 错误检查/staging 清理 + 无缓冲 `launcher.log` + ≤2 GiB 堆使用 2/3–1/3 拆分（`docs/research/vanilla-nro-bringup-v4.md`）；**实机运行（Switch V2 Mariko，HOS 23.6.0，UltraNX 3.1 R4，全内存 title takeover）**：原版 NRO 进入**带画面的标题界面**，手柄输入正常；第一次运行在创建世界时崩溃 -> `Ran out of trampolines of type 2 ... (limit 512)`（IMT 池）-> `stage_aot.sh` 现为全部 mono trampoline 池提高默认值（nimt 65536、nrgctx 16384、gsharedvt 4096 等）；**hw2 NRO 234,897,104 B** 可进入农场（创建世界成功，脚本 NPC 对话可用）。遗留实机缺陷：首次保存崩溃于 `ReflectionXmlSerializationWriter.WriteStructMethod` NRE（reflection-only XmlSerializer，`WriteDerivedTypes` -> `Inventory.WriteXml`/`Serialize<Item>`）、**游戏内完全无声音**（FAudio/XACT 路径；mg-smoke2 提示音在实机可闻，Horizon OS 系统音可闻）、**UI 与世界画面放大约 1.5 倍**（自动 `uiScale=-1`；游戏看到的是 1920x1080 而非掌机 1280x720 面板；窗口模式为未拉伸小矩形）——修复进行中；`docs/research/xml-save-crash.md`、`hw-defect-audio.md`、`hw-defect-ui-scaling.md`、`switch-save-compat.md` |
| **3 —— 离线 SMAPI 烘焙** | 无 JIT 的 SMAPI 层、离线 Harmony 补丁应用、测试 Mod | **进行中** —— SMAPI 4.5.2 无 JIT 层已合并（`nojit/switch-aot` → `076ffda`：`IPlatformHost`、烘焙 Mod 目录契约、`SMAPI_NO_JIT` 下禁用动态代码、`HarmonyPlanRegistry`）；`GamePatcher` 离线游戏 IL 修补器已实现（8 个补丁遍在 1.6.15.24356 上验证，55 项测试）；`Patcher` v2 增加 `__state`、finalizer、ref/out 参数与符合 `HarmonyPlanRegistry` 的 `patch-plan.json` 导出（25 项测试）；`Baking` 生成面向 no-JIT 契约的 `BakedModCatalog.g.cs` + csproj（50 项测试，已用真实 no-JIT SMAPI DLL 验证编译）；`0Harmony` 桩外观已加入分支（`c3eaa12`：Harmony 2.2.2.0 API 表面、纯反射 `AccessTools`/`Traverse`、零动态代码、运行时补丁路由到 `HarmonyPlanRegistry`；264/264 契约检查）；`GamePatcher` v2 增加 `disable-lz4-compression`（`NullNetCompression`）、`disable-newtonsoft-dynamic-delegates`（late-bound 工厂）与多程序集应用（104 项测试）；`Proxies` 扫描 `GetApi<T>` 调用并生成经 `BakedApiProxyRegistry` 注册的反射代理（52 项测试；NPCMapLocations 的 GMCM + BetterGameMenu 代理已针对真实 no-JIT SMAPI DLL 编译）；`Baking` 已集成 `Proxies`（`GeneratedApiProxies.g.cs` 编入 `BakedMods.csproj`，`RegisterInterfaceProxies()` → `GeneratedApiProxyRegistry`），**NPCMapLocations 3.5.2 已端到端烘焙**（`BakedMods.dll` 17,920 B，0 警告；3 接口/3 请求；运行时探针 `TryCreate` 转发 OK）；新增 GamePatcher 遍 `register-baked-content-readers`（`--content-readers`，已在真实程序集验证：`Game1::.ctor` +1 调用、`ContentReaders` 程序集引用）与 `ContentReaders` reader 激活（333/333 XNB reader 字符串，`ContentReaders.dll` 173,568 B）；transpiler/动态调用待完成；**`stage_bake.sh` + `stage_aot.sh --extra-assemblies-dir`**（Mod 烘焙阶段：Patcher `plan`/`apply`、`stardewmapi-nx-baking generate`、AOT 输入含 no-JIT SMAPI + `0Harmony` 外观 + mod DLL）：NPCMapLocations 3.5.2 烘焙 → 14 个 AOT 输入（3,517,200 B），`BakedMods.dll` 17,920 B `999eefb1…`；带 extras 的 AOT 28 个根 → 105 个模块，368,701/369,520 方法，`.text` 149,034,568 B——**带 extras 的 NRO 尚无法链接**（CALL26 relocation truncated，`.text` 超出约 128 MiB 窗口）；启动器尚未调用 `EmbeddedEntry.Run(host, catalog)`；仅在存在 extras 时以 `--disable-opt ipconstprop` 绕过 ILLink Debug 断言（`docs/research/mod-bake-stage.md`）；**Mod 链接预算完成**（`mods-link-budget.md`）：`stage_bake.sh --minimal-aot-inputs` + `stage_aot.sh --extra-library-trim` -> 81 个 AOT 模块，extras **NRO 265,459,488 B** 成功链接（ELF `.text` 132,030,608 B，CALL26 余量 0.91 MiB，0 未定义符号）并在 NeXium 启动（60 Hz，0 错误）；LLD 评估（默认同样过不了 CALL26；配合原生改造可链接 105 模块，但 NeXium 加载器 code_size 上限 256 MiB；mono LLVM AOT 不可用）；`EmbeddedEntry.Run` 引导链已到达 `SCore..ctor`（需 POSIX 主机路径）；**NSP 打包研究**（`nsp-packaging.md`）：含内嵌 Content 的单文件未签名 homebrew NSP 可用 hacbrewpack/prod.keys 构建（原型 677,697,240 B `32451f0b…`），经 DBI 安装，以完整 Application 运行；已设计 content-root 改动集；CI 已修复（Host 移出 `.sln`，CI 绿色）；`docs/research/ci.md` |
| **4 —— 资源与打磨** | 可选 Switch 按键图标覆盖、输入映射、打包、CI、真机验证 | 计划中 |

**当前已有：** .NET 11 解决方案，包含 `StardewMAPI.Nx.Core`（98 项测试）、`Analyzer`（11）、`Packaging`（29）、`SwitchAssets`（61）、`Patcher`（25 项测试：`__state`、finalizer、ref/out 参数、面向 `HarmonyPlanRegistry` 的 `patch-plan.json` 导出）、`GamePatcher`（104 项测试：10 个在真实 1.6.15.24356 游戏程序集上验证的离线 IL 补丁遍：多程序集应用、LZ4→`NullNetCompression`、Newtonsoft→late-bound 工厂、`register-baked-content-readers`）、`ContentReaders`（64 项测试：XNB reader 激活生成器 + GamePatcher 遍——333/333 reader 字符串已映射，`ContentReaders.dll` 173,568 B，10 个真实 XNB 在桌面加载）、`Baking`（65 项测试：生成 `BakedModCatalog.g.cs` + `GeneratedApiProxies.g.cs` + 面向 SMAPI no-JIT 契约编译的 csproj；NPCMapLocations 3.5.2 已端到端烘焙含 3 个 API 代理）、`NativeStubs`（70 项测试：P/Invoke 扫描器 + `pinvoke_stubs.c/h` 生成器——2,974 个游戏唯一符号，2,969 个 C 桩函数由 devkitA64 GCC 无警告编译）、`Xnb`（70 项测试：XNB v5 + LZX/LZ4 解析器、3,550 个文件的资源扫描、reader/MGFX 审计；重建的 Vulkan `ShadowRemove` 效果 XNB 已验证）、`Proxies`（53 项测试：`GetApi<T>` 扫描器 + 反射代理生成器——NPCMapLocations 的 2 个 API 代理已针对真实 no-JIT SMAPI DLL 编译）、插件与 53 项测试的 `stardewmapi-nx` CLI（`doctor`、`game inspect`、`mods inspect`、`mods validate`、`analyze`、`plugin list|probe`、`plan`、`build` 脚手架、`version`）、可构建的 libnx smoke NRO、已在 NeXium 和真实 Switch V2（Mariko，HOS 23.6.0，UltraNX 3.1 R4）上验证启动的 Mono AOT hello-world NRO（`native/hello`，61.5 MB，无 JIT/解释器）、在 NeXium 与真实 Switch V2 硬件上通过 PASS 的原生 Vulkan NVK smoke NRO（`native/vk-smoke`，`VK_NN_vi_surface`，300 帧）、`docs/research/` 调研报告、CI 与 `Switch-Smapi` 子模块。原版 **StardewMAPI-nx.nro/hw2**（234,897,104 B）已在**真实 Switch V2** 上启动到标题界面并进入新农场（画面、输入、对话）；含 NPCMapLocations/SMAPI 的 extras NRO 可链接（265,459,488 B）；单文件 NSP 打包已有原型（内嵌 Content 的 677 MB NSP）；**尚未完成：** 音频、正确的 UI/世界缩放、存档写入（XmlSerializer NRE 修复中）、官方 Switch 存档导入、Mod 端到端运行以及完整的 `build` 命令。参见[初始计划](docs/plans/2026-12-19-initial-plan.md)。

---

<a id="how-it-works"></a>

## 工作原理

计划中的构建器是一个 .NET 11 主机应用。它在主机上校验输入、执行静态分析、离线把受支持的 Harmony 补丁应用到 IL，并驱动固定版本的 devkitA64 工具链（通过 Docker Desktop 或 WSL2）生成 NRO 和 SD 卡负载。

```mermaid
flowchart LR
    subgraph Inputs["输入（由用户提供）"]
        G["桌面游戏<br/>Stardew Valley 1.6.15.x"]
        M["SMAPI 模组"]
        S["可选：来自你自己<br/>Switch 转储的资源"]
    end

    subgraph Host["Windows / Linux 离线构建（.NET 11）"]
        V["发现并<br/>校验游戏"] --> A["校验模组与<br/>依赖关系"] --> X["静态兼容性<br/>分析"] --> P["离线 Harmony<br/>IL 重写"]
        P --> C["Mono AOT + LLVM"] --> L["链接 NRO<br/>Vulkan / NVK"] --> K["打包 SD 布局"]
    end

    G --> V
    M --> A
    S -.->|可选叠加| K
    L --> O["自制程序 NRO<br/>StardewMAPI-nx.nro"]
    K --> D["SD 卡负载"]
```

| 阶段 | 计划完成的工作 | 计划输出 |
| --- | --- | --- |
| **发现与校验** | 从 Steam、GOG 或任意本地路径定位桌面版 `Stardew Valley 1.6.15.x`，校验版本、文件与托管程序集。不执行 DRM 或许可证检查。 | 已校验的游戏清单 |
| **校验模组** | 扫描 SMAPI 模组，校验 `manifest.json`、依赖项、版本和加载顺序，并给出清晰的诊断信息。 | 解析后的模组列表 |
| **静态分析** | 使用 Mono.Cecil 静态检查模组 DLL 中的 Harmony 补丁、反射、动态代码、P/Invoke 和仅限桌面系统的 API，报告 AOT 可行性与阻塞项。 | 兼容性报告 |
| **离线补丁** | 尽可能为不支持的桌面专用 API 提供桩实现，并在编译前将受支持的 SMAPI/模组 Harmony 补丁应用到 IL。 | 已修补的 IL / 程序集 |
| **AOT 编译** | 使用 **Mono AOT + LLVM** 为 ARM64 编译游戏、MonoGame、SMAPI 兼容层和模组。 | ARM64 目标文件 + AOT 注册 |
| **链接** | 将 libnx 启动器、Mono 运行时、MonoGame DesktopVK、Mesa NVK Vulkan、SDL2、FAudio 和 AOT 模块链接在一起。 | `StardewMAPI-nx.nro` |
| **打包** | 组装 SD 卡布局、元数据和构建报告。游戏文件绝不会提交到仓库或随发布归档分发。 | SD 卡负载 + 报告 |

**渲染目标。** 默认路径为 **Vulkan**：MonoGame 的 `DesktopVK` 后端（SDL2 + Vulkan + FAudio）搭配基于 **Mesa NVK** 的 Switch 自制程序 Vulkan 驱动（静态 `libvulkan.a`，支持 `VK_NN_vi_surface`）。实现不使用专有的 NVN、Switch 官方游戏、Sickhead BRUTE 或 NintendoSDK。后续可能会探索 OpenGL/Mesa 作为调试用的后备方案。

**AOT 限制。** Horizon 自制环境没有适合此类负载的实用 JIT 运行时，因此默认配置采用无解释器的静态 AOT。依赖运行时动态生成代码（`Reflection.Emit`）、任意动态 Harmony 补丁、仅限桌面系统的原生库或不受支持的操作系统 API 的模组会被标记为不兼容，而不会被悄悄错误编译。

---

<a id="switch-smapi"></a>

## Switch-Smapi 嵌入式插件

[`Switch-Smapi`](https://github.com/DreadLord025/Switch-Smapi) 以 git 子模块的形式集成在 [`external/Switch-Smapi`](external/Switch-Smapi)，并在构建流水线中作为**嵌入式插件**使用。它不再作为针对官方游戏的 Atmosphere `exefs/subsdk9` 引导模块。

| StardewMAPI-nx 使用的部分 | 在本流水线中保持停用的部分 |
| --- | --- |
| SMAPI 4.5.2 公共 API 兼容垫片（`StardewModdingAPI.dll`、`SMAPI.Toolkit.CoreInterfaces.dll`） | Atmosphere `exefs/subsdk9` 引导模块 |
| 清单、语义化版本和模组加载语义 | `main.npdm` 权限修补 |
| Harmony/JSON 依赖资源与离线补丁贡献 | IPS/exefs 补丁生成与 SD 卡日志引导 |

适配器预计会把仅属于 Atmosphere 的部分标记为停用，并指向主机端的替代实现（libnx 启动器、Mono 日志重定向等）。该分支的独立 Atmosphere 打包仍保留在其自己的仓库中；StardewMAPI-nx 本身不会修改或注入官方 Switch 游戏。

---

<a id="requirements"></a>

## 环境要求

**参考硬件与测试环境：** Nintendo Switch V2 (Mariko)，系统固件 **HOS 23.6.0**，CFW **UltraNX 3.1 R4**（基于 Atmosphere 1.12.3），**Stardew Valley 1.6.15.13**（Global `0100E65002BB8000` / Japan `01009DF004CBC000`）。开发测试循环使用 Windows 上的 **NeXium** 模拟器，并加载用户自有 dump。

开发和（未来）运行构建器所需的目标环境：

| 要求 | 说明 |
| --- | --- |
| **.NET 11 SDK** | 计划中的 C# 主机、库和测试所需。`global.json` 当前固定 SDK 为 `11.0.101`，允许在 feature band 内向前滚动。 |
| **Git** | 用于克隆仓库并初始化 `external/Switch-Smapi` 子模块。 |
| **Docker Desktop 或 WSL2** | 用于运行 Linux 版 devkitA64 / mono-nx AOT 工具链容器，构建完整 NRO。 |
| **Python 3** | 可选——用于辅助脚本和工具。 |
| **你自己的游戏与模组** | 合法获得的桌面版 Stardew Valley `1.6.15.x` 安装及要烘焙的 SMAPI 模组。 |
| **可选的测试目标** | 用于硬件验证的、已安装 CFW 的 Nintendo Switch；模拟器启动是计划中的开发流程。 |

---

<a id="planned-cli"></a>

## CLI

`stardewmapi-nx` CLI 已在 `src/StardewMAPI.Nx.Cli` 实现，运行于 .NET 11：

```bash
stardewmapi-nx doctor
stardewmapi-nx game inspect --path "<Stardew-Valley-路径>" --mods "<Mods-路径>" --json
stardewmapi-nx mods inspect --mods "<Mods-路径>"
stardewmapi-nx mods validate --mods "<Mods-路径>" [--game "<Stardew-Valley-路径>"] [--json]
stardewmapi-nx analyze --mods "<Mods-路径>" [--assembly <mod.dll>] [--json]
stardewmapi-nx plugin list
stardewmapi-nx plugin probe switch-smapi --switch-smapi-bin "<兼容 DLL 目录>"
stardewmapi-nx plan --game "<Stardew-Valley-路径>" --mods "<Mods-路径>" --renderer vulkan [--json]
stardewmapi-nx build --game "<Stardew-Valley-路径>" --mods "<Mods-路径>" --output ./stardewmapi-workspace --renderer vulkan [--dry-run]
```

| 命令 | 用途 | 状态 |
| --- | --- | --- |
| `doctor` | 检查 .NET、Docker/WSL2、固定工具链镜像、规范阶段脚本、子模块、NeXium 模拟器、原生测试 NRO、mtp-tool、可选游戏路径 | 已实现 |
| `game inspect` / `inspect` | 验证桌面游戏目录、版本与文件；扫描 Mod 清单（Core `StardewNxInspector`） | 已实现 |
| `mods inspect` | 扫描 Mod 根目录中的 `manifest.json`，统计 Mod/内容包（Core `ModDiscovery`） | 已实现 |
| `mods validate` | 解析 Mod 依赖图：缺失必需依赖、版本不匹配、循环、警告；可选分析 | 已实现 |
| `analyze` | Mod DLL 的 Cecil 静态分析：Harmony 使用、动态代码、P/Invoke、不支持的桌面 API、兼容性等级（JSON 报告） | 已实现 |
| `plugin list` / `plugin probe` | 查看并探测内置 `Switch-Smapi` 内嵌插件 | 已实现 |
| `plan` | 包含 Core 依赖解析与 Analyzer 摘要的只读构建计划（`--json`） | 已实现 |
| `build` | 生成 `build-plan.json`（Mod/分析摘要、`--workdir`、`--overlay`、`--zip`、Patcher DLL）以及调用规范 `scripts/stage_{prepare,patch,aot,link,package}.sh` 的薄包装 `stages/*.sh` | 脚手架已实现；AOT/link 阶段进行中 |
| `version`, `help` | 版本与帮助（包含 Core/Analyzer 库版本） | 已实现 |

Mod 在构建时烘焙：更改 Mod 集合必须重新生成 NRO。

---

<a id="layout"></a>

## 仓库结构

当前结构（详见 [`docs/ARCHITECTURE.md`](docs/ARCHITECTURE.md)）：

```text
StardewMAPI-nx/
├── README.md · README.ru.md · README.uk.md · README.zh.md
├── LICENSE                              # MIT
├── THIRD_PARTY_NOTICES.md
├── global.json                          # .NET 11 SDK 固定版本
├── StardewMAPI-nx.sln
├── src/
│   ├── Directory.Build.props
│   ├── StardewMAPI.Nx.Cli/              # 命令行宿主（stardewmapi-nx）
│   ├── StardewMAPI.Nx.Core/             # 游戏发现、验证、Mod 解析
│   ├── StardewMAPI.Nx.Analyzer/         # IL 静态兼容性分析（+ Analyzer.Cli）
│   ├── StardewMAPI.Nx.Packaging/        # SD payload / NRO 打包（+ Cli）
│   ├── StardewMAPI.Nx.SwitchAssets/     # Switch 资源差异 / overlay 规划（+ Cli）
│   ├── StardewMAPI.Nx.Patcher/          # 离线 Harmony 扫描/修补原型（+ Cli）
│   └── StardewMAPI.Nx.Plugins.*/        # 插件宿主 + SwitchSmapi 适配器
├── tests/                               # xUnit / NUnit 测试项目
├── docs/
│   ├── ARCHITECTURE.md                  # 详细架构
│   ├── research/                        # 工具链与运行时调研
│   ├── plans/
│   └── superpowers/specs/
├── scripts/                             # 阶段脚本（prepare/patch/aot/link/package）+ 工具链容器
├── tools/                               # CLI 启动包装（bash/PowerShell）
├── native/                              # Switch homebrew 源码（smoke NRO、Mono AOT hello NRO、未来启动器）
└── external/
    └── Switch-Smapi/                    # git 子模块 —— 内嵌插件
```

---

<a id="getting-started"></a>

## 快速开始

```bash
# 克隆并初始化 Switch-Smapi 子模块
git clone --recurse-submodules https://github.com/DreadLord025/StardewMAPI-nx.git
cd StardewMAPI-nx
git submodule update --init --recursive

# 构建并测试 .NET 11 解决方案
dotnet build StardewMAPI-nx.sln --configuration Release
dotnet test StardewMAPI-nx.sln --configuration Release --no-build

# 运行 CLI
dotnet run --project src/StardewMAPI.Nx.Cli -- doctor
dotnet run --project src/StardewMAPI.Nx.Cli -- game inspect --path "C:\Program Files (x86)\Steam\steamapps\common\Stardew Valley"
```

`native/smoke` 中的 smoke NRO 可用 Docker 构建并在 NeXium 中运行：

```bash
bash native/smoke/build.sh
"C:\Users\DreadLord\Downloads\nexium-windows-x86_64\nexium.exe" native/smoke/out/stardewmapi-smoke.nro
```

`native/hello` 中的 Mono AOT hello-world NRO 在固定工具链镜像中构建，已在 NeXium 和真实 Switch V2 上启动验证（见 `docs/research/hello-aot-nro.md`）：

```bash
bash native/hello/build.sh
```

`native/vk-smoke` 中的原生 Vulkan NVK smoke NRO（`VK_NN_vi_surface`）在 devkitA64 镜像中构建，并在 NeXium 中通过 PASS（见 `docs/research/vk-smoke-nro.md`）：

```bash
bash native/vk-smoke/build.sh
```

完整 Stardew NRO 生成（Mono AOT + MonoGame DesktopVK/NVK）仍在启动中——参见 `docs/research/` 与 `docs/plans/`。

---

<a id="license"></a>

## 许可证

StardewMAPI-nx 采用 **[MIT 许可证](LICENSE)** 发布（Copyright © 2026 DreadLord025）。

**为什么选择 MIT？**

- **宽松且广为人知。** 任何人都可以研究、修改和再分发构建器与运行时补丁，只需保留署名和许可证声明。
- **契合自制程序生态。** 与本项目依赖的开源组件（`mono-nx`、MonoGame、Mesa/NVK、SDL2、FAudio、libnx）以及 MIT 许可的 Switch-Smapi 分支能够自然共存。
- **便于贡献。** 简短、易懂的许可证让参与和实验更加直接。

MIT 许可证仅覆盖**本仓库的原创代码和文档**。第三方组件保留各自许可证——特别是子模块中附带的 upstream SMAPI 源码采用 LGPL-3.0。分发编译产物前请阅读 [`THIRD_PARTY_NOTICES.md`](THIRD_PARTY_NOTICES.md)。以上不构成法律意见。

该许可证**不授予**任何与 Stardew Valley、第三方模组、Nintendo 软件、主机密钥或游戏转储相关的权利。你必须自行提供合法获得的游戏副本。

---

<a id="docs"></a>

## 文档

- [架构](docs/ARCHITECTURE.md) — 构建流水线、运行时栈、嵌入式插件边界与风险。
- [第三方声明](THIRD_PARTY_NOTICES.md) — 组件、许可证状态及上游链接。
- [系统设计](docs/superpowers/specs/2026-12-19-stardewmapi-nx-design.md) — 目标、非目标与约束。
- [初始计划](docs/plans/2026-12-19-initial-plan.md) — 按阶段划分的实施清单。
- [研究笔记](docs/research/) — 计划中的工具链、运行时与资源研究。
- [Switch-Smapi](https://github.com/DreadLord025/Switch-Smapi) — 嵌入式兼容插件分支。

---

<a id="credits"></a>

## 致谢、原作者与免责声明

StardewMAPI-nx 离不开许多个人与社区的付出。**特别感谢所有原作者：**

- **Eric “ConcernedApe” Barone** 与 Stardew Valley 团队 —— 创作了 Stardew Valley。
- **Pathoschild 与 SMAPI 贡献者** —— 带来原版 Stardew Modding API、工具包、文档与 Mod 生态。
- **jackson-72811** —— 创建了最初的 Switch-Smapi 项目，本移植由此起步。
- **Sickhead Games** —— MonoGame 主机移植与 BRUTE 的作者（官方 Switch 版 Stardew Valley 使用 BRUTE 编译；本项目不使用其专有工具）。
- **MonoGame 团队** —— 提供开源框架与 DesktopVK/Vulkan 后端。
- **Atmosphere-NX 团队与 UltraNX (redraz)** —— 提供让本研究得以实现的自制固件与 homebrew 生态。
- **devkitPro、libnx、switch-tools、Mesa / NVK、SDL2 与 FAudio 贡献者** —— 提供开源 homebrew 工具链。
- **Andreas Pardeike (pardeike) 与 Harmony / MonoMod 贡献者** —— 提供运行时修补库。
- **exelix11 (mono-nx) 与 JohnUzoka (mono-nx / terrabuilder-nx)** —— 证明可通过 Mono AOT 在 Switch homebrew 上运行 .NET 游戏。
- **StardewModders (mod-reference-assemblies)** —— 提供构建所用的公开引用程序集。
- **NeXium 模拟器开发者** —— 提供测试循环使用的开源 Switch 模拟器。
- Stardew Valley 与 Nintendo Switch homebrew 社区的所有 Mod 作者、测试者和贡献者。

**Switch-Smapi 分支**（以 git 子模块形式集成）最初为 Nintendo Switch V2 (Mariko)、HOS 23.6.0 / UltraNX 3.1 R4 创建，现已专门为 StardewMAPI-nx 重构为内嵌插件（SMAPI 4.5.2 兼容层与 Mod 加载语义，而不再只是 Atmosphere 引导模块）。

**免责声明：** Stardew Valley 为其各自所有者的商标。Nintendo Switch 为 Nintendo 的商标。StardewMAPI-nx **与 ConcernedApe、SMAPI 团队、Sickhead Games、Nintendo 或 devkitPro 没有关联、赞助或认可关系**。本工具不包含也不支持专有 SDK、泄露软件、游戏文件或绕过许可证检查。你必须使用自己合法获得的游戏副本；禁止分发游戏文件或重新构建的游戏二进制文件。
