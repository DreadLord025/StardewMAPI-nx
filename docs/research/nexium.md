# NeXium research: running homebrew NROs and automating the test loop

Date: 2026-12-19
Scope: the NeXium 0.1.0 Windows x86-64 release at `C:\Users\DreadLord\Downloads\nexium-windows-x86_64`
(`nexium.exe`, 70,427,136 bytes, mtime 2026-10-31 10:33, SHA-256
`B62FF63F95744F6788E86C3C425D46601241890B6D34B9702695199457B0EA2D`, unsigned, `nexium-gui` 0.1.0),
its `README.md`, a `strings.exe` dump of the binary, one 7-second `nexium.exe --help` run under an
isolated `NEXIUM_DATA_ROOT`, the existing data under `%APPDATA%\NeXium`, and the public upstream source
at commit `d6eb909303` (the `main` HEAD on 2026-10-31, which matches the binary's timestamp and every
string/log line checked). No NRO was booted during this research and the real `%APPDATA%\NeXium` was
not modified.

---

## 1. TL;DR for the test harness

1. **CLI is positional only**: `nexium.exe <path-to.nro>` boots that NRO on startup. There are **no
   flags** (`--help`, `--nro`, `--headless`, `--config`, ... do not exist). The first argument is
   always treated as a file path: `nexium.exe --help` opened the GUI with window title
   `NeXium 0.1.0 | --help | Vulkan | NVIDIA GeForce RTX 4070 Laptop GPU` and logged
   `Booting NRO: --help` / `Auto-loaded NRO: --help (CPU: Dynarmic (C++))`. Extra arguments are ignored.
2. **The GUI always opens and never closes by itself.** With a path argument it skips the 3.9 s splash
   and boots the NRO on a background thread while the egui window stays up. When the guest exits, the
   window stays open on the last frame; the harness must kill `nexium.exe` (or use the UI).
3. **No keys and no firmware are needed for homebrew NROs.** NeXium never reads `prod.keys` or
   `title.keys`; it only accepts already-decrypted containers (`dnsp`, `dxci`, `dnca`). Firmware is
   optional and only supplies system archives (fonts, system version) through
   `%APPDATA%\NeXium\firmware`.
4. **Everything lives under one data root**: `%APPDATA%\NeXium` (`...\Roaming\NeXium`), overridable
   with `NEXIUM_DATA_ROOT=<dir>`. Logs: `<root>\logs\nexium-YYYYMMDD-HHMMSS.log` (new file per launch).
   SD card: `<root>\sdmc`. Saves: `<root>\nand`. Settings: `<root>\app.json`. Controller:
   `<root>\controller.json`.
5. **Best automation is not UI clicking**: launch with `Start-Process` (so `NEXIUM_*` env vars can be
   set), poll the log file for boot markers, drive the guest with the built-in `NEXIUM_HID_INJECT`
   text-file channel (polled every 25 ms, no focus needed) and/or `NEXIUM_TEST_AUTOPRESS_A=1`, inspect
   output via logs, `NEXIUM_PRESENT_DUMP=1` BMPs or Windows-MCP `Screenshot`, then kill the process.
6. **`svcOutputDebugString` output is hidden by default.** The kernel only logs it when `NEXIUM_DIAG`
   is set (use `NEXIUM_DIAG=lite` to avoid the 14 heavy debug defaults) *and* the log level allows
   debug for target `nexium_kernel::kernel::svc` (e.g. `NEXIUM_LOG_LEVEL=debug`). The line looks like
   `[DEBUG] [nexium_kernel::kernel::svc] OutputDebugString: <text>`.
7. **Windows-MCP caveat**: the UI is egui-drawn, so the UIA tree exposes only the top-level window
   (plus a child `STATIC` window `NeXium Vulkan Game` during play) — no buttons or labels. Use
   `Screenshot` + coordinate `Click`/`Shortcut`, or avoid the UI entirely as in (5).

---

## 2. What is in the release folder

| File | Notes |
|---|---|
| `nexium.exe` | GUI + emulator core (crate `nexium-gui`, binary name `nexium`). FileDescription/ProductName `nexium-gui`, FileVersion 0.1.0, not Authenticode-signed. |
| `ffmpeg.exe` | FFmpeg 9.0.1, used for guest video playback (H.264/VP9). NeXium looks for `ffmpeg` beside the exe or on `PATH`; override with `NEXIUM_FFMPEG=<exe>`, disable with `NEXIUM_VIDEO_FFMPEG=0`. Not needed by the smoke NRO. |
| `README.md` | Same text as the upstream repo README at that commit. |
| `LICENSE`, `THIRD_PARTY_NOTICES.txt`, `licenses/FFmpeg/` | MIT + FFmpeg LGPL notice/source. |

Useful architecture facts from the README and crate layout: two CPU backends (Dynarmic, default; Rustarmic),
Maxwell GPU emulated on wgpu/Vulkan with a SPIR-V shader path, Horizon kernel with HLE services, `.nro`
loading, SDL3 controllers, cpal audio, egui UI, 60 Hz frame pacer. Status: "Work in progress and rough.
Homebrew is the main focus right now; commercial titles are hit and miss. Expect crashes."

---

## 3. Command line

`main.rs` does `let nro_arg = std::env::args().nth(1);` and passes it to `HorizonApp::new`. There is no
argument parser, no help text, no environment variable for headless/no-UI mode, no `--` handling, no
argument for NRO argv (the guest argv is always synthesised, see §4.4).

| Form | Result |
|---|---|
| `nexium.exe` | UI opens, 3.9 s splash animation (any key/click skips), carousel. |
| `nexium.exe C:\path\app.nro` | UI opens, splash skipped, NRO auto-boots on a background thread (`Auto-loaded NRO: ...` in log). |
| `nexium.exe relative\app.nro` | Works if the process cwd is right; the path is used as-is (`File::open` / `Path::exists` / `mmap`). `Start-Process` should set `-WorkingDirectory` explicitly. |
| `nexium.exe --help` (any unknown flag) | Treated as the NRO path; GUI opens; boot fails because the file does not exist; window title still shows the `--help` suffix. |
| `nexium.exe game.dnsp` / `.dxci` | Also accepted (decrypted containers only, see §4.6); no firmware-install prompt is shown on this path. |

Observed from the `--help` run (isolated `NEXIUM_DATA_ROOT`, killed after 7 s):

```text
stdout/stderr: empty
MainWindowTitle: NeXium 0.1.0 | --help | Vulkan | NVIDIA GeForce RTX 4070 Laptop GPU
log:
[19:15:09.424] [ INFO] [nexium] === NeXium - Nintendo Switch Emulator ===
[19:15:09.425] [ INFO] [nexium] console mode initialized as Docked
[19:15:09.428] [ INFO] [nexium_memory::fastmem] fastmem: reserved 1024GB arena at 0x28067d60000 (bits=40, write-watch=true)
...
[19:15:13.346] [ INFO] [nexium::native_game] [present] game presentation path: native-win32 (child window of the GUI window)
[19:15:13.349] [ INFO] [nexium_runner::boot] Booting NRO: --help
[19:15:13.350] [ INFO] [nexium::app] Auto-loaded NRO: --help (CPU: Dynarmic (C++))
```

Notes:
- Startup to "Booting NRO" took ~3.9 s (host audio init, egui/wgpu adapter enumeration, UI music decode).
  Poll the log; do not sleep a fixed time.
- A nonexistent path produces **no error line**: the boot thread simply returns `Err("NRO file not
  found: ...")` and the handle drops it. Detect failure by absence of the next marker
  (`Loading NRO from:`). An existing-but-bad file logs `Boot failed: <reason>` at ERROR.
- Window title while a title is loaded: `NeXium 0.1.0 | <title or file stem> [version] | Vulkan | <GPU>`
  (+ ` | Unlocked` when the speed limit is off). It is set even for `--help`. Idle title is `NeXium`.
- On Windows, `NEXIUM_FAST_EXIT` is on by default (`!= "0"`): after `eframe::run_native` returns the
  process calls `TerminateProcess` (logger is flushed first). `NEXIUM_FAST_EXIT=0` restores normal exit.
- stdout/stderr are not used for logging; everything goes to the log file.

### 3.1 Log markers of a boot (default `Info` level unless noted)

| Marker | Target | Meaning |
|---|---|---|
| `Auto-loaded NRO: <path> (CPU: <backend>)` | `nexium::app` | CLI path accepted; the handle was created. |
| `Boot: NRO=<path> CPU=<backend>` | `nexium::app` | Boot triggered from the dock/file menu instead of argv. |
| `Booting NRO: <path>` | `nexium_runner::boot` | Worker thread started. |
| `NRO file not found: <path>` | (not logged — dropped) | Only logged when the thread result is joined, which does not happen on the normal path. |
| `Loading NRO from: <path>` | `nexium_kernel::boot` | File opened and detected as NRO. Missing after `Booting NRO:` ⇒ path wrong. |
| `NRO: magic=0x304f524e, version=..., size=..., file_offset=...` (**DEBUG**) | `nexium_loader::nro` | Header parsed (accepts NRO at offset 0 or a homebrew wrapper with the NRO body at offset 16). |
| `NRO: romfs (<n> bytes) at file offset 0x... (zero-copy slice)` | `nexium_loader::nro` | Embedded NRO asset RomFS located. |
| `Mapping memory regions`, `NRO image size ..., code region size ...`, `Mapping code text+ro @ ...`, `Mapping code data+bss @ ...`, `Mapping heap @ ...`, `Mapping stack @ ...`, `Writing NRO (...)`, `homebrew_dir = ...`, `Initializing environment block @ ...`, `Initializing CPU (backend: ...)`, `Setting up CPU registers`, `Boot context ready` | `nexium_kernel::boot` | Memory layout and env block built. |
| `Starting CPU execution` | `nexium_kernel::boot` | Guest starts running. |
| `OutputDebugString: <text>` (**DEBUG**) | `nexium_kernel::kernel::svc` | libnx `svcOutputDebugString`; requires `NEXIUM_DIAG` + debug level, see §7.1. |
| `Process exited`, `Emulation complete: N cycles, N SVCs` | `nexium_runner::boot` | Guest called exit. GUI stays open. |
| `Chain-launch: <old> -> <new> argv=...` | `nexium_runner::boot` | Guest requested a next NRO (see §4.4). |
| `Boot failed: <reason>` (ERROR) | `nexium_runner::boot` | `BootContext::new` failed (bad format, invalid NRO, ...). |
| `Launching application: ... (title_id=...)`, `Loading application: ...` | `nexium_kernel::boot` | Container path instead of NRO. |
| `[fps] second=N presents=M` (WARN) | `nexium_kernel::kernel::svc` | Only with `NEXIUM_FPS_LOG=1` (or any value ≠ `0`); **off when unset**. |
| `PRESENT DUMP seq=N -> <path>` (WARN) | `nexium_kernel::kernel::svc` | Only with `NEXIUM_PRESENT_DUMP=1`. |
| `input change: pressed=... buttons=... sticks=...` (INFO) | `nexium::app` | Only when `NEXIUM_DIAG` is set. |

---

## 4. Data root, config files, firmware, keys, saves

### 4.1 Data root

`paths::data_root()` = `NEXIUM_DATA_ROOT` if set and non-empty, else `directories::BaseDirs::config_dir()/NeXium`
on Windows = `C:\Users\<user>\AppData\Roaming\NeXium`. (The `...\Roaming\nexium` path seen in Explorer is the
same directory, NTFS is case-insensitive.)

On this machine at the time of research `%APPDATA%\NeXium` contained: `app.json` (2,439 B, all defaults),
`logs\nexium-20261219-180014.log` (a 2 s idle launch, no game), empty `firmware\`, `NRO\`, `sdmc\`.

| Path (relative to data root) | Created by | Purpose |
|---|---|---|
| `app.json` | first settings save (not at startup unless a sanitised `performance_debug` flag forces a save) | `AppSettings` (serde JSON, see §4.2) |
| `controller.json` | first controller/key binding change | `ControllerConfig` bindings + gamepad map (§6) |
| `playtimes.json` | play-time tracker save (every 20 s while running / on stop) | per-path play time |
| `logs\nexium-YYYYMMDD-HHMMSS.log` | every launch (local time) | text log; one new file per process |
| `NRO\` | library scan (`paths::nro_dir()`) | default homebrew folder; scanned by the library; also the `homebrew_dir` used for `/switch` listing and chain-load; **hard-coded to the real `%APPDATA%\NeXium\NRO` even when `NEXIUM_DATA_ROOT` is set** |
| `sdmc\` | library scan / first NRO boot (`paths::init()`) | simulated SD card root (`sdmc:`) |
| `sdmc\switch\<app>\` | NRO boot | auto-created per app (app = NRO file stem, with `/ \ : space` replaced by `_`); this is argv[0]'s directory |
| `nand\` | `paths::init()` at first real boot | device/account save data and system saves (§4.3) |
| `content\` | container boot / content manager | installed updates/DLC + `content.json` |
| `mods\<TITLEID16>\` | mod manager | RomFS overlays — **application containers only, ignored for NRO** |
| `firmware\` | firmware install / settings | `firmware.json` registry + `<version>\*.nca` (§4.6) |
| `system\fonts\` | user-provided (optional) | `*.bfttf` system fonts consumed by `pl:u`; if absent, installed firmware archives are used; else built-in NotoMono fallback |
| `nextendo\` | Nextendo background service | cached `title-index.json`, patch catalogs (network; not needed offline) |
| `dump\`, `icons\` | dump feature / custom icons | not relevant to NRO tests |

`paths::init()` (creates `sdmc`, `nand`, `NRO`, `logs`) runs only when a real NRO/container boots, so a
fresh isolated root with a failing path contains only `logs\`, `NRO\`, `sdmc\`.

### 4.2 `app.json` (defaults from the live file; only fields relevant to testing)

| Key | Default | Notes |
|---|---|---|
| `log_level` | `"Info"` | one of `"Error"`, `"Warn"`, `"Info"`, `"Debug"`, `"Trace"`; overridden by `NEXIUM_LOG_LEVEL`. |
| `cpu_backend` | `"Dynarmic"` | or `"Rustarmic"`; `NEXIUM_CPU_BACKEND=dynarmic` or `rustarmic` overrides. |
| `gpu_backend` | `"Vulkan"` | only variant. |
| `gpu_device` | `null` | `null` = Auto (prefers a discrete GPU); no env override — set via Settings → Graphics or edit JSON (restart to apply). |
| `docked` | `true` | console mode; `NEXIUM_DOCKED=0` ⇒ handheld. |
| `view_mode` | `"Carousel"` | `"Grid"` shows the menu bar; see §5. |
| `library_folders` | `[]` | extra folders scanned (depth 2) for `nro`/`dxci`/`dnsp`. |
| `resolution_preset` / `output_scale` | `"P720"` / `1` | 1/2/2/3 scale for 720/1080/1440/2160 display presets. |
| `aspect`, `filter`, `fsr_sharpness` | `"Letterbox"`, `"Nearest"`, `87` | presentation scaling. |
| `vsync` | `true` | host vsync; `NEXIUM_HOST_VSYNC` overrides. |
| `multicore` | `true` | multi-core guest; `NEXIUM_SINGLECORE` forces single. |
| `emulate_mouse` / `emulate_keyboard` / `emulate_touch` | `true` / `true` / `true` | host mouse/keyboard reported to the guest in addition to controller bindings (§6.2). |
| `motion_enabled`, `motion_recenter_key` | `true`, `"F8"` | |
| `gamepad` | `null` | chosen SDL gamepad name; `null` = auto. |
| `audio_output_device`, `audio_volume` | `null`, `1.0` | host audio via cpal; failure is non-fatal. |
| `performance_debug.*` | all `false` | debug env overrides; unsafe GPU ones are force-cleared on load. |
| `nextendo.online_play` etc. | `true` | background service; harmless offline (log lines `nextendo: ...`). |
| `log_viewer.keep_target_levels` / `target_levels` | `false` / `""` | persisted per-target log rules, e.g. `"nexium_kernel::kernel::svc=debug"` (applied at start when `keep_target_levels` is true). |

### 4.3 Save data (`nand` / `sdmc`) mapping for a directly booted NRO

`fs_save_data_root()` in `nexium-kernel/src/kernel/svc.rs` maps the three save-data fields as follows.
For an NRO the synthetic account user id is `00000000000000000000000000000001` (16 bytes `01 00 ... 00`)
and `kernel.title_id` stays `0000000000000000` (only set for application containers).

| Space / type | Host path under data root |
|---|---|
| account save (space 1, default; `save_type` 1) | `nand\user\save\0000000000000000\00000000000000000000000000000001\0000000000000000\` |
| device save (space 1, type 4) | `nand\temp\0000000000000000\<uid>\0000000000000000\` |
| cache save (space 1, type 5) | `nand\user\save\cache\0000000000000000\` |
| system save (space 0) | `nand\system\save\<system_save_data_id_hex16>\<uid>\` |
| space 2 or 4 (SD save) | `sdmc\save\0000000000000000\<uid>\0000000000000000\` |
| space 3 | `nand\temp\0000000000000000\<uid>\0000000000000000\` |

`SaveData` creation is automatic (root created on demand) unless it is "another application's save"
(space 1, `program_id` ≠ 0 and ≠ current title), which must already exist.

### 4.4 NRO environment, argv and SD card

From `nexium-kernel/src/boot.rs` (`new_nro`):

- Code base, heap base, stack base and env block are placed in the direct-mapped fastmem arena:
  code region `max(align(image_size), 256 MiB)` at `base + 0x1_0000_0000`;
  heap **1.5 GiB** at `base + 0x4_0000_0000` (exported via the `OverrideHeap` env entry);
  stack **16 MiB** at `base + 0x8_0000_0000`; env/TLS at `base + 0x10_0000_0000`.
  Guest address space end = `base + min(1 TiB, arena size)`.
- `X0` = env block, `X1` = sentinel, `X30` = exit stub, `PC` = code base.
- Env block entries: MainThreadHandle, ProcessHandle, AppletType, OverrideHeap, SyscallAvailableHint(2),
  RandomSeed (fixed constants, not random), HosVersion (`0x000F_0000` = 15.0.0), Argv, NextLoadPath.
- `argv[0]` is synthesised as `sdmc:/switch/<app_name>/<nro file name>` (`app_name` = sanitised NRO stem).
  The NRO file itself is not copied into `sdmc`. There is no way to pass custom argv via the CLI.
- `homebrew_dir` = real `%APPDATA%\NeXium\NRO` (created if missing). If the NRO is loaded from another
  directory, every sibling `*.nro` in that directory is copied into `%APPDATA%\NeXium\NRO` when a file
  with that name is not already there (no overwrite; **this side effect ignores `NEXIUM_DATA_ROOT`**).
- `NextLoadPath` starts as the same `sdmc:/switch/<app>/<file>.nro`. If the guest overwrites it (libnx
  `envSetNextLoad`, e.g. hbmenu) and exits, the runner chain-loads the file with that **basename** from
  `%APPDATA%\NeXium\NRO` (not from `sdmc`); if absent it logs `chained_load_path: requested ... not found
  in ...` and stops. `NextLoadArgv` becomes the next NRO's argv.

### 4.5 Firmware (optional for NROs)

- Install sources: a decrypted NXDecrypt firmware `.dnsp`, or a `.dxci` whose update partition carries
  firmware. `nexium-loader/src/firmware.rs` scans it for `0100000000000816` (SystemUpdate) metadata and
  copies only the resolved `.nca` files (lowercase names, ≤64 chars, alphanumeric/`.` only).
- Install UI: the Settings/Preferences panel → **Emulation** tab (open it with the dock `Settings` icon
  in either view, or `Settings > Preferences` in Grid view) has **Install Firmware** / **Remove
  Firmware**; `File > Open game...`/drag-and-drop of a `.dxci`/`.dnsp` opens the firmware
  prompt ("This package contains firmware. Do you want to install it?"); dropping a `.dxci`/`.dnsp` on
  the window starts the same flow. `.nro` drops are ignored.
- Installed layout: `%APPDATA%\NeXium\firmware\<display-version>[-N]\*.nca` plus
  `%APPDATA%\NeXium\firmware\firmware.json` (`InstalledFirmware { version, display_version, directory,
  files, size_bytes, source }`). Removing deletes `firmware.json` and unlisted directories.
- Effect: `add_installed_system_archives()` maps each installed data NCA's RomFS by title id into the
  kernel's `system_romfs`, which is consulted by services such as `pl:u` fonts
  (`0100000000000810..0814`) and system version (`0100000000000809`). For a homebrew NRO this is only
  needed if it uses `pl:u` fonts/system archives; otherwise it boots without firmware. Absence is
  logged as `installed firmware is unavailable: ...` or nothing at all.
- Firmware install requires the app to be stopped (prompt: "Close the running game to install firmware").

### 4.6 Keys / encryption

There is **no key handling anywhere**: no `prod.keys`, `title.keys`, key derivation, or key file
loading in the binary or source. The loader refuses encrypted data:

- `XCI is encrypted (magic HEAD); only decrypted DXCI is supported`
- `NCA at {:#x} is encrypted (NCA3); only decrypted DNCA supported`
- `{path} is not a decrypted .dxci or .dnsp file`
- accepted containers: `.dnsp` (PFS0), `.dxci` (decrypted XCI), `.dnca` (bare NCA), `.nro` (NRO0 at 0 or
  at 16). The library/file picker accepts `nro`, `dxci`, `dnsp`.

So the user's Stock `Stardew Valley ...nsp` dumps cannot be fed to NeXium as-is; only decrypted dumps
(DNSP/DXCI) would work. NRO homebrew needs neither.

---

## 5. Using the UI (when not launching by CLI)

Window: winit/egui window titled `NeXium`, default 1280×720, min 640×480, Vulkan surface (wgpu host
backend `Backends::from_env().unwrap_or(VULKAN)`; `WGPU_BACKEND` can change the host window backend).
While a title is loaded the title becomes `NeXium 0.1.0 | <game> ... | Vulkan | <GPU>` and a Win32
child window `NeXium Vulkan Game` (class `STATIC`, `WS_CHILD | WS_DISABLED | WS_CLIPSIBLINGS`) is shown
over the game rectangle for native Vulkan presentation; egui draws menus/overlays on top. If a game is
minimized/hidden, frames are dropped (`[gui] window not painting...`) — keep it visible.

**Splash**: 3.9 s intro animation at startup (`splash.rs`); any key press or mouse press skips it;
skipped automatically when an emulation handle exists (CLI path).

**Carousel (default `view_mode: "Carousel"`)**

- Game cards in a horizontally scrolling ring; a synthetic **Add Dir** card sits at the end of the list.
- Bottom dock, 11 icons centred horizontally at `y = height − 112`, 52 px each, 14 px gap, in order:
  `Grid View`, `Rescan`, `Boot`, `Stop`, `Controller`, `Settings`, `Shop`, `Nextendo`, `Color`,
  `Debug`, `Quit`. A mouse click **arms** an item and a second click on the same item **activates** it
  (keyboard/gamepad A activates directly).
- Cards: first click selects; second click on the selected card launches it (or resumes, if it is the
  paused game, or opens the list/Add Dir if it is one of those). Enter = A, Esc = B, arrow keys move.
  Right-click a card opens a context menu (Launch, Close Game, Favorite, Download Icon…, View Game
  Information, Manage Mods, Updates & DLC, Dump RomFS & ExeFS…).
- `Add Dir` opens the native folder picker (`rfd`); chosen folders are appended to
  `app_settings.library_folders` (saved in `app.json`) and rescanned.
- `Boot` re-runs `boot_nro` on the current `nro_path` (logged as `Boot: NRO=... CPU=...`); `Stop` opens
  the "Close Game / Close the current game?" confirm dialog.

**Grid view (`Grid View` dock item or `view_mode: "Grid"`)** — adds a 36 px top menu bar:
`File` (Open game… → file filter `nro,dxci,dnsp`; Exit), `Emulation` (Pause/Resume, Boot, Stop), `Debug`
(Memory, Registers, Disassembler, Wait Tree, Logs, Performance Tuning…, Frame dumps (.bmp)),
`Settings` (Preferences), plus a Nextendo button and status text (Running/Idle, Docked/Handheld).

**During a game**

| Input | Action |
|---|---|
| `Home` or `` ` `` | Pause toggling. Running → pause, switch to carousel, playing card moved to front ("Home menu"). Press again (or click the playing card) → resume. |
| `Ctrl+B` | Toggle the in-game bar (VSync, Speed, FPS/perf overlay, shader build progress, volume slider, Hide). |
| `Ctrl+O` | Toggle performance overlay. |
| `Ctrl+U` | Toggle speed limit (title gains/removes ` \| Unlocked`; logs `Emulation speed: limited` or `unlocked`). |
| `F8` (configurable) | Recenter motion controls. |
| Dock `Stop` → confirm dialog "Close Game" (button `Close`, or Enter since it is preselected) | Stops emulation (`home`/pause first to see the dock). |
| Dock `Quit`, or `File > Exit`, or window close | Sends `ViewportCommand::Close`. |

Settings dialog tabs: General, Controller, Graphics, Audio, Emulation (firmware, CPU backend, clock
options), Logging (log level, per-target trace switches, "Copy launch command"). Preferences only open
from the top bar (Grid view) or the dock `Settings` icon.

`nexium-gui/src/app.rs` gates UI interactions on `modal_active()`; confirm dialogs take Enter/A =
confirm, Esc/B = cancel, Left/Right choose.

---

## 6. Input and controller setup

### 6.1 Gamepads

- SDL3 gamepad subsystem (`nexium-gui/src/input.rs`), initialised at startup (log `SDL3 gamepad
  subsystem initialized`). Switch Pro Controllers map 1:1 automatically; other pads use the standard
  layout (`ControllerConfig::default_pad`: A→East, B→South, X→North, Y→West, L/R/ZL/ZR, Plus→Start,
  Minus→Back, stick clicks, D-pad). HIDAPI hints for Joy-Con/PS4/PS5 are set; motion comes from
  SDL gyro where available; rumble via SDL or direct HID for Joy-Con.
- `NEXIUM_NO_GAMEPAD` set (any value) disables gamepad init. Chosen device name stored in
  `app.json.gamepad`; per-button remap stored in `controller.json` (`pad` map).
- Hot-plug and open retry logic exists; a missing gamepad is fine (keyboard still works).

### 6.2 Keyboard and mouse

Default `controller.json` keyboard→Switch button bindings (`ControllerConfig::default`):

| Switch | Key | Switch | Key |
|---|---|---|---|
| A | `C` | B | `X` |
| X | `V` | Y | `Z` |
| L / R | `Q` / `E` | ZL / ZR | `R` / `T` |
| Plus / Minus | `M` / `N` | D-pad | Arrow keys |
| Left stick | `W A S D` | Left stick click | `F` |
| Right stick | `I J K L` | Right stick click | `G` |

- **In-game**, every pressed key is also sent to the guest as a USB keyboard key (libnx `hid` keyboard)
  when `emulate_keyboard` is true (default), and the same key can trigger a controller button via the
  table above — both happen at once. `emulate_mouse` (default true) reports mouse position/buttons/wheel
  relative to the game rect as a USB mouse; `emulate_touch` (default true) also turns a left-button press
  inside the game viewport into a touchscreen tap at the cursor. Disable individually in `app.json` or
  Settings → Controller to avoid double input (e.g. for a mouse-driven Stardew port).
- Pointer/keyboard guest input requires the NeXium window to be focused (`input.focused`,
  `egui_is_using_pointer()` must be false over the game area).
- **In menus** (carousel/overlays, independent of controller.json): arrows/WASD move, Enter = A/confirm,
  Esc = B/back; gamepad D-pad/A/B work too.
- Motion recenter key default `F8` (`motion_recenter_key` in app.json, e.g. `"Num5"`).

### 6.3 `NEXIUM_HID_INJECT` — scriptable input channel (no focus, no UI)

`NEXIUM_HID_INJECT=<path to a plain-text file>` (see `nexium-kernel/src/hid_state.rs`). The file is
re-read every 25 ms; every whitespace-separated token must be `key=value` (a token without `=` makes
the whole file invalid → neutral).

| Token | Meaning |
|---|---|
| `buttons=A,B,ZR` | Held Switch buttons; names (case-insensitive): `A B X Y L R ZL ZR PLUS MINUS DUP DDOWN DLEFT DRIGHT LS RS`. |
| `lx=`, `ly=`, `rx=`, `ry=` | Stick axes, float −1.0 … 1.0 clamped (left stick, right stick). |
| `keys=ENTER,A,F5` | USB keyboard keys held: single letters `A`–`Z`, digits `0`–`9`, `ENTER`, `ESCAPE`, `TAB`, `SPACE`, `F1`–`F12`. |
| `ax= ay= az= gx= gy= gz=` | Motion accel/gyro values (presence enables injected motion); `motion=rest`, `motion=off`, `msrc=all` (or `p`, `l`, `r`, `lr`), `recenter=1`. |
| `ms=<n>` | Hold duration in milliseconds, timed from the moment the file text changes; after it elapses the injection is released automatically (until the file text changes again). |

Semantics: injected controller input is used **instead of** the host gamepad only while it is non-neutral
(any button/stick non-zero); when the file is neutral/invalid the host gamepad (or nothing) is used.
`NEXIUM_HID_INJECT_EXCLUSIVE=1` makes the injection the only source and blanks host keyboard/mouse/touch.
`NEXIUM_HID_TRACE=1` logs `[hid-inject] status=... input=... exclusive=...` (INFO); `NEXIUM_HID_MOTION_TRACE=1`
traces motion. Examples:

```text
# tap A for 120 ms
buttons=A ms=120
# hold right on the left stick for 2 s
lx=1.0 ms=2000
# press Enter as keyboard and B as controller
buttons=B keys=ENTER
# release everything (neutral file)
buttons=
```

Also `NEXIUM_TEST_AUTOPRESS_A=1` (any value): after 30 s of app uptime the GUI ORs the Switch A button
into the controller state for 0.25 s every 8 s while a game is running (not while the libnx swkbd is
open). Useful to page through title screens; not a general input tool.

---

## 7. Automating test runs

### 7.1 Recommended harness loop (CLI + env + log + HID inject)

1. **Isolate state**: `NEXIUM_DATA_ROOT=C:\Users\DreadLord\AppData\Local\Temp\opencode\nexium-run\<id>`
   (the directory is created automatically). Seed `<root>\sdmc\...` with any files the NRO should see
   (`sdmc:/` = `<root>\sdmc\`) and `<root>\app.json` if you need non-default settings. Remember the
   real `%APPDATA%\NeXium\NRO` is still used for the NRO-copy and chain-load directory.
2. **Launch** from PowerShell (so env vars apply), e.g. via Windows-MCP `PowerShell`:

   ```powershell
   $env:NEXIUM_DATA_ROOT = "$env:TEMP\nexium-run\smoke"
   $env:NEXIUM_DIAG = 'lite'          # enables svcOutputDebugString + input-change logs, no heavy dumps
   $env:NEXIUM_LOG_LEVEL = 'debug'    # or keep Info and add a target rule in app.json
   $env:NEXIUM_HID_INJECT = "$env:TEMP\nexium-run\hid.txt"
   Start-Process -FilePath 'C:\Users\DreadLord\Downloads\nexium-windows-x86_64\nexium.exe' `
     -ArgumentList 'C:\Users\DreadLord\Downloads\Nintendo\StardewMAPI-nx\native\smoke\out\stardewmapi-smoke.nro' `
     -WorkingDirectory 'C:\Users\DreadLord\Downloads\nexium-windows-x86_64'
   ```

   `Start-Process` returns immediately (non-blocking). Keep the `$env:` assignments and `Start-Process`
   in the same PowerShell command: each Windows-MCP `PowerShell` call is a new process, so the
   variables do not persist between calls. To also capture stdout/stderr use
   `-RedirectStandardOutput`/`-RedirectStandardError` (they stay empty in normal operation).
   Windows-MCP `App(mode="launch_executable", executable=..., args=[...], cwd=...)` works too but cannot
   set environment variables — use PowerShell or a `.cmd` wrapper when you need `NEXIUM_*`.
3. **Wait for boot markers** by tailing the newest `<root>\logs\nexium-*.log`: `Booting NRO:` →
   `Loading NRO from:` → (`NRO: magic=...` at debug level) → `Boot context ready` →
   `Starting CPU execution`; then wait for `OutputDebugString: <expected text>` and/or
   `Process exited` / `Emulation complete`. Timeout ~10 s for `Loading NRO from:`; a missing
   `Loading NRO from:` after `Booting NRO:` means a wrong path (nothing is logged for that case) —
   check the log, not the window.
4. **Drive input** by writing the `NEXIUM_HID_INJECT` file (`Set-Content` / `FileSystem write`), e.g.
   `buttons=A ms=120`, `buttons=PLUS ms=120` to exit the smoke NRO. No window focus needed. Optionally
   `NEXIUM_TEST_AUTOPRESS_A=1`.
5. **Observe**:
   - Log file (levels/targets per §4.2; `NEXIUM_DIAG` enables guest debug strings and input changes).
   - Frame capture without the desktop: `NEXIUM_PRESENT_DUMP=1` (+ `NEXIUM_PRESENT_DUMP_EVERY=N`,
     default 60) writes `present-<frame_seq>.bmp` (24-bit bottom-up) into `%APPDATA%\NeXium\logs\`
     — note this uses `APPDATA` directly, not `NEXIUM_DATA_ROOT`. Also `NEXIUM_SNAPSHOT_DIR=<dir>`
     with `NEXIUM_SNAPSHOT_EVERY_MS=<ms>` saves `snap-<unix_ms>.bmp`.
   - `NEXIUM_FPS_LOG=1` → `[fps] second=N presents=M` WARN lines once per second.
   - SD card side effects under `<root>\sdmc\...`; save data under `<root>\nand\...` (§4.3).
   - Windows-MCP `Screenshot` of the window if a human-visible image is needed.
6. **End the run**: the GUI stays open after the guest exits. Kill it with Windows-MCP
   `Process(mode="kill", name="nexium.exe", force=True)` or PowerShell
   `Stop-Process -Name nexium -Force`. UI alternative: `Home`/`` ` `` (pause → carousel) → dock
   `Stop` (two clicks) → confirm `Close` (Enter or click) → dock `Quit`; or just close the window.
   Call Windows-MCP `ControlStatus(release=true)` when desktop work is done.

### 7.2 Windows-MCP specifics and expected UI behaviour

Available Windows-MCP tools (as exposed here): `App`, `Click`, `Clipboard`, `ControlStatus`,
`DisplayInventory`, `FileSystem`, `Move`, `MultiEdit`, `MultiSelect`, `Process`, `PowerShell`,
`Registry`, `Screenshot`, `Scroll`, `Shortcut`, `Snapshot`, `Type`, `Wait`, `WaitFor`.

What to expect from the NeXium window:

- **No UIA children for egui widgets.** `Snapshot` / `use_ui_tree=true` will show the top-level window
  (and, while playing, a child `NeXium Vulkan Game` STATIC window), not cards, dock icons, menus or
  dialogs. `WaitFor(text=...)` and label-based `Click(label=...)` will not find UI text. Use
  `Screenshot` and pixel `Click(loc=[x, y])` (convert with the scale/origin printed in the capture
  response), or keyboard `Shortcut`/`Type`.
- **Window title changes** to `NeXium 0.1.0 | <game> ... | Vulkan | <GPU>` as soon as a title is loaded
  (even for a bad CLI path). `WaitFor(window_name="NeXium")` may or may not match the longer title; to
  check liveness use `PowerShell`: `Get-Process nexium | Select-Object Id, MainWindowTitle`.
- **Focus**: keyboard/mouse reach the guest only while the NeXium window is focused. A first click in
  a neutral area focuses it; avoid clicking on a card/dock item unless that is the intent (and remember
  dock/cards need a second click on the same item to activate). The splash is skipped by any click/key.
- **UI-only launch path** (no CLI arg): launch `nexium.exe` → wait ~4 s (or click to skip splash) →
  click dock `Settings` twice etc.; to add our NRO folder: focus the carousel, navigate to the
  `Add Dir` card (last card; press Right repeatedly or click it once, then click/Enter again) → in the
  native folder picker type the folder path into the file-name field and confirm → back in the app
  click dock `Rescan` twice → select the game card → click it again (or Enter). `Grid View` gives the
  `File > Open game...` dialog instead. The folder picker is a native Win32 dialog (UIA works there).
- **In-game controls**: `Shortcut(shortcut="ctrl+b")`, `ctrl+o`, `ctrl+u`, `Home`/backtick; mouse
  clicks in the game rect act as touch/mouse for the guest (§6.2); keyboard letters act as controller
  buttons and as USB keyboard keys simultaneously.
- Do not minimize/hide the window during a run: the GUI drops game frames while not painting.

### 7.3 Environment variables worth knowing (from source at `d6eb909303`; binary contains all of them)

| Variable | Effect |
|---|---|
| `NEXIUM_DATA_ROOT` | Data root override (§4.1). |
| `NEXIUM_LOG_LEVEL` | `error`, `warn`, `info`, `debug` or `trace`; overrides `app.json.log_level`. |
| `NEXIUM_LOG_TRACE_TARGETS` | Comma-separated module targets forced to Trace (e.g. `nexium_kernel,nexium_nvdrv`). |
| `NEXIUM_DIAG` | Enables `svcOutputDebugString` logging and `input change` logs; any value except `lite` also defaults 14 heavy debug vars (RT stats, texture dumps, shader dumps, present keys, ...). Use `NEXIUM_DIAG=lite`. |
| `NEXIUM_HID_INJECT`, `NEXIUM_HID_INJECT_EXCLUSIVE`, `NEXIUM_HID_TRACE`, `NEXIUM_HID_MOTION_TRACE` | Scripted input (§6.3). |
| `NEXIUM_TEST_AUTOPRESS_A` | Periodic A press after 30 s (§6.3). |
| `NEXIUM_PRESENT_DUMP`, `NEXIUM_PRESENT_DUMP_EVERY` | BMP present-frame dumps to `%APPDATA%\NeXium\logs\present-<seq>.bmp` (§7.1). |
| `NEXIUM_SNAPSHOT_DIR`, `NEXIUM_SNAPSHOT_EVERY_MS` | Periodic `snap-<ms>.bmp` snapshots. |
| `NEXIUM_FPS_LOG` | `1`/non-`0`: per-second `[fps] second=N presents=M` warn lines. Default off. |
| `NEXIUM_CPU_BACKEND` | `dynarmic`/`dyn` or `rustarmic`/`rust`. |
| `NEXIUM_CPU_CORES=4`, `NEXIUM_SINGLECORE` | Guest core count / single-core compatibility. |
| `NEXIUM_DOCKED=0` | Handheld instead of docked. |
| `NEXIUM_HOST_VSYNC`, `NEXIUM_VSYNC` | Host present mode / guest vsync overrides. |
| `NEXIUM_UNLOCKED=1` | Start with the 60 Hz speed limit disabled (title shows ` \| Unlocked`). |
| `NEXIUM_FAST_EXIT` | Windows: default on (`TerminateProcess` after exit); `=0` disables. |
| `NEXIUM_NO_GAMEPAD` | Skip SDL3 gamepad init. |
| `NEXIUM_MODS_DIR` | Extra mods root (containers only). |
| `NEXIUM_FFMPEG`, `NEXIUM_VIDEO_FFMPEG=0` | Video decoder executable / disable video. |
| `NEXIUM_ASYNC_SHADERS`, `NEXIUM_ASYNC_GPU`, `NEXIUM_GPU_PIPELINE`, `NEXIUM_GPU_ACCURACY`, `NEXIUM_FAST_GPU_TIME`, `NEXIUM_DEPTH_SHARE`, `NEXIUM_ASTC_DECODE`, `NEXIUM_ASTC_RECOMPRESSION`, `NEXIUM_ASYNC_RENDER`, ... | GPU tuning knobs (mostly also in `app.json` / Settings → Graphics). |
| Tracing: `NEXIUM_SVC_TRACE`, `NEXIUM_IPC_TRACE`, `NEXIUM_IPC_TRACE_FILTER`, `NEXIUM_HID_TRACE`, `NEXIUM_DUMP_DIR`, `NEXIUM_RT_STATS`, ... | Diagnostics; see `nexium-common/src/file_logger.rs`, `nexium-kernel`, `nexium-nvdrv`. |
| `WGPU_BACKEND` | Host window backend override (default Vulkan). |

---

## 8. Known limitations and risks for homebrew NROs

**Graphics / Vulkan**

- Host side is wgpu over Vulkan only by default (the log lists the Vulkan adapters, e.g. AMD 880M and
  NVIDIA RTX 4070 on this machine; `gpu_device: null` = Auto prefers a dGPU). Guest frames go straight
  to a Win32 child window (`native-win32`) when possible; otherwise they are uploaded via egui textures.
- Guest GPU is a Maxwell (Tegra X1) command-stream + shader → SPIR-V → Vulkan interpreter/translator
  (`nexium-nvdrv`/`nexium-gpu`/`nexium-shader`/`nexium-spirv`): 3D, compute (`maxwell_compute`,
  `kepler_compute`), DMA, NVDEC/VIC video, NVN/flinger buffer queues, binder. The README explicitly
  credits **deko3d** as the homebrew graphics API used for bring-up. There is **no OpenGL/GLES/EGL**
  guest stack mentioned, and **guest Vulkan (NVK / libvulkan) is not mentioned in the README** — only
  the `nvdrv`/`nvmap` IPC ioctl surface that the Switch user-mode driver exposes is emulated
  (`/dev/nvmap`, `/dev/nvhost-ctrl*`, `/dev/nvhost-as-gpu`, `/dev/nvhost-gpu`, ...). Unknown ioctl
  commands are logged (`nvhost-channel: unknown ioctl device=... cmd=...`) and fail; some ioctls are
  only partially implemented (e.g. `GetSyncPointRoMap → NotImplemented`). If the Stardew NRO reaches
  Vulkan through NVK/MonoGame DesktopVK, test a clear-colour/triangle NRO first; this was
  unverified from the outside at research time. **Correction (verified 2026-12-19):** a raw
  Vulkan NVK `VK_NN_vi_surface` clear-colour NRO (`native/vk-smoke/`) does run to completion in
  NeXium 0.1.0 — instance, NVK GM20B device, `VK_KHR_swapchain` (3 images, 1280×720, FIFO,
  RGBA8), 300 frames presented at 60 Hz and `PASS`; see `docs/research/vk-smoke-nro.md`.
  NeXium has no OpenGL/EGL, but its nvdrv/nvmap emulation is sufficient for this NVK WSI path.
- Features that exist and can help: async shader compilation (`async_shaders` app setting), pipeline
  cache, `NEXIUM_PIPELINE_PREWARM`, GPU accuracy (default High accuracy; "Normal" is opt-in), fast GPU
  time (on by default), ASTC decode mode (GPU default; CPU/CPU Async options) and ASTC→BC1/BC3
  recompression for VRAM saving, FSR/nearest/bilinear/bicubic scaling, integer/letterbox/stretch
  aspect, perf overlay (`Ctrl+O`), `NEXIUM_PRESENT_DUMP`.
- Because the display path is a child Win32 window, some screen-capture/overlay tools may not see the
  game pixels (the GUI window region is still composited on screen). Prefer `NEXIUM_PRESENT_DUMP` or
  `NEXIUM_SNAPSHOT_DIR` for pixel-exact checks.

**CPU and memory**

- Guest CPU: Dynarmic (C++ JIT, default) or Rustarmic (Rust JIT); 4-core guest configuration by default
  (3 user cores + system core on host threads), `NEXIUM_SINGLECORE` for debugging. Rustarmic uses strict
  null-page faults; Dynarmic uses "legacy continue".
- Fastmem reserves a **1 TiB** virtual arena at startup (`fastmem: reserved 1024GB arena`, 40-bit bits)
  and the direct-mapped address window is `min(1 TiB, arena)`. Needs a 64-bit host with room for that
  VA reservation; it is not committed RAM.
- NRO memory map: code region ≥ 256 MiB (RX + RW split), **heap 1.5 GiB** (reported to the guest via
  the `OverrideHeap` env entry), main stack 16 MiB. `svcSetHeapSize` only accepts 2 MiB-aligned sizes
  below 8 GiB and rejects anything **above the 1.5 GiB heap configured at boot** with `LimitReached`
  (`svcSetHeapSize requested 0x... > physical memory limit 0x60000000` warning in the log). There is
  no setting or env var to raise it, so a Mono/.NET GC heap or other runtime that asks for more than
  1.5 GiB will fail to grow (keep the AOT/runtime heap under ~1.5 GiB or allocate in chunks).
- Host RAM/VRAM usage is dominated by GPU translation caches and texture allocations, not by the 1 TiB
  reservation.
- Startup always initialises audio (cpal), SDL3 gamepads, egui/wgpu and the Nextendo background thread;
  none of these are required to succeed for a boot.

**SD card and file system simulation**

- `sdmc:` is a plain host directory `<data_root>\sdmc`; `fs_translate()` strips any leading
  `<letters>:` prefix and leading slashes, then joins under the mounted root (default SD root), rejecting
  `..`/prefix/root components. So `sdmc:/foo`, `sdmc:foo` and `/foo` are all `<root>\sdmc\foo`; there are
  no FAT/exFAT quirks (no 4 GiB limit, no exFAT cluster rules), case sensitivity follows NTFS
  (case-insensitive, unlike FAT tools), and no permissions are enforced.
- `IFileSystem.GetFreeSpaceSize`/`GetTotalSpaceSize` both return a constant **64 GiB**;
  `GetFileTimeStampRaw` returns zeros; unhandled `IFileSystem` commands log
  `IFileSystem.cmd_N UNHANDLED → empty SUCCESS` (silently succeed — a homebrew relying on them may
  misbehave without an error).
- Listing `/switch` merges the real entries with `%APPDATA%\NeXium\NRO` (`homebrew_dir`), so hbmenu-style
  launchers see NROs dropped there.
- Opening an NRO from any other folder copies sibling `.nro` files into `%APPDATA%\NeXium\NRO` (never
  overwrites); the copy is not removed afterwards. Rebuilds are not re-copied if a file with the same
  name exists.
- `sdmc:/switch/<app>/` is created automatically at NRO boot; `argv[0]` points there but the NRO file
  itself is not placed in `sdmc` (opening your own `argv[0]` through `fs` will fail unless you copy it
  there yourself; use the embedded NRO asset RomFS (`romfs:`) for read-only data — the loader exposes
  the NRO's ASET RomFS).
- NAND/save emulation is minimal: directory-per-save mapping (§4.3), synthetic user id, title id 0 for
  NROs, no save-size limits metadata beyond `am` save-data-size stubs, no encryption.

**Kernel/services and format limits**

- Unknown service ports and many unimplemented commands return success with empty data
  (`unknown service: <port> cmd=N (returning success)`, `... UNHANDLED → empty SUCCESS`). A homebrew
  that checks a result code can therefore proceed into broken behaviour rather than failing cleanly.
- Firmware is optional; system archives (fonts, system version) are only present if installed. `pl:u`
  falls back to built-in NotoMono when neither `<root>\system\fonts\*.bfttf` nor firmware fonts exist.
- Mods / RomFS overlays (`mods\<titleid>`, `sdmc\atmosphere`, `NEXIUM_MODS_DIR`) are only applied to
  application containers, not to NRO boot.
- NRO loader accepts `NRO0` at offset 0 or a 16-byte homebrew wrapper; segments must be in bounds,
  no compression is handled for NRO segments (standard NRO is plain). Encrypted containers are rejected
  (§4.6); no `prod.keys`.
- The whole project is explicitly early: "Work in progress and rough... Expect crashes." (README).
- GUI-only: there is no headless mode; every run needs a desktop session with a Vulkan-capable GPU for
  the host window (the log's wgpu adapter list shows what is available).

---

## 9. Evidence trail (commands / files used)

- `C:\Users\DreadLord\Downloads\nexium-windows-x86_64\README.md`, `THIRD_PARTY_NOTICES.txt`,
  `licenses\FFmpeg\*`; `(Get-Item nexium.exe).VersionInfo`, `Get-FileHash -Algorithm SHA256`.
- `strings.exe -n 5 nexium.exe > nexium_ascii.txt` (plus `-e l` for UTF-16) and greps for `--`, `NEXIUM_*`,
  `prod.keys`, `dnsp`, `dxci`, `nand`, `sdmc`, `firmware`, `controller.json`, `app.json`, `logs`, etc.
- `nexium.exe --help` started via `Start-Process` with `NEXIUM_DATA_ROOT=<temp>` and stopped after 7 s:
  no stdout/stderr, window title `NeXium 0.1.0 | --help | Vulkan | NVIDIA GeForce RTX 4070 Laptop GPU`,
  log `Booting NRO: --help` / `Auto-loaded NRO: --help (CPU: Dynarmic (C++))`.
- Live data dir: `%APPDATA%\NeXium\{app.json, logs\nexium-20261219-180014.log, firmware\, NRO\, sdmc\}`.
- Upstream source snapshot `https://codeload.github.com/nexium-emu/nexium/zip/d6eb909303` extracted to
  `%TEMP%\opencode\nexium-src\nexium-d6eb909303`; files read: `nexium-gui\src\{main.rs, app.rs,
  app_settings.rs, controller_config.rs, input.rs, library.rs, playtime.rs, native_game.rs, splash.rs,
  firmware_prompt.rs}`, `nexium-runner\src\boot.rs`, `nexium-kernel\src\{boot.rs, fs_host.rs,
  kernel\svc.rs, kernel\mod.rs, kernel\content.rs, hid_state.rs, services\mod.rs, services\pl\*,
  services\am.rs}`, `nexium-common\src\{paths.rs, file_logger.rs, speed_limit.rs, dumps.rs}`,
  `nexium-loader\src\{lib.rs, application.rs, nro.rs, env.rs, firmware.rs, container\xci.rs, nca.rs}`,
  `nexium-nvdrv\src\lib.rs`, `nexium-gpu\src\{presentation.rs, bundle_cache.rs}`,
  `nexium-gui\src\updater.rs`.
- Repo HEAD check: `https://api.github.com/repos/nexium-emu/nexium/commits?per_page=5` (latest known
  commit `b3cb82e706` 2026-11-08; the binary's date 2026-10-31 matches `d6eb909303`).

No NRO was executed and no file outside this document was changed.
