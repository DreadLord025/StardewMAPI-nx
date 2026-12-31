[English](README.md) | **Русский** | [Українська](README.uk.md) | [中文](README.zh.md)

<div align="center">

# StardewMAPI-nx

**Офлайн-сборщик homebrew-приложений: превращает вашу собственную десктопную копию Stardew Valley и SMAPI-моды в самодостаточное приложение для Nintendo Switch, скомпилированное заранее — без JIT.**

[![Status](https://img.shields.io/badge/status-stable-22C55E?style=for-the-badge)](#roadmap)
[![License](https://img.shields.io/badge/license-MIT-22C55E?style=for-the-badge)](LICENSE)
[![Host](https://img.shields.io/badge/host-Windows%20%7C%20Linux%20%7C%20macOS-3B82F6?style=for-the-badge)](#quick-start)
[![Target](https://img.shields.io/badge/target-Switch%20homebrew-E11D48?style=for-the-badge)](#how-it-works)

</div>

StardewMAPI-nx — независимый homebrew-проект для личного использования. Он не трогает официальную eShop-версию и не содержит игровых файлов, бинарников модов или ключей консоли: вы указываете собственную установку Stardew Valley 1.6.x, свои моды и (для NSP) свой `prod.keys`.

> **Статус: stable, версия 1.1.3-hotfix.** Проверено на реальной Switch V2 (HOS 23.6.0, Atmosphère/UltraNX) с SMAPI, Content Patcher, Harmony-модами, SVE, FTM, JSON-сохранениями и системным FPS-счётчиком.

<a id="features"></a>

## Что даёт проект

- **Моды без JIT.** У homebrew-приложений Switch нет JIT и интерпретатора, поэтому игра, рантайм, SMAPI и моды компилируются заранее. Сборщик статически анализирует каждый мод, применяет поддерживаемые Harmony-патчи и транспайлеры офлайн, генерирует API-прокси, запекает каталог модов и встраивает no-JIT слой совместимости SMAPI с фасадом `0Harmony`.
- **Графика Vulkan через Mesa NVK.** Рантайм — MonoGame DesktopVK на статическом драйвере NVK (`turbo-switch-vulkan`), с пропатченными SDL2 и FAudio для звука, ввода и HD-вибрации.
- **Док-станция и портативный режим.** Фиксированный логический холст: 1080p в доке, 720p в портативном режиме, Full HD можно выбрать в настройках игры.
- **Сохранения под консоль.** Сгенерированный типизированный JSON-сериализатор заменяет reflection-XML для основного сохранения (старые XML/zlib-сейвы по-прежнему загружаются), а существующие сохранения Switch можно импортировать с консоли при первом запуске.
- **Быстрая загрузка и плавный FPS.** См. ниже.
- **Интеграция со Switch:** настоящая системная экранная клавиатура для всех текстовых полей, глифы кнопок Switch, системный FPS-счётчик в Status Monitor / Horizon OC (через NX-FPS от SaltyNX) и необязательный файл `managed.env` на SD для настройки без пересборки.
- **GUI и CLI на всех ОС.** Однофайловые сборки для Windows (WPF Builder), Linux и macOS (Avalonia Builder + тот же бинарник как CLI) со встроенным runtime-payload и автодоустановкой недостающих инструментов.

### Оптимизации и ускорение загрузки (1.1.3-hotfix)

- **LLVM AOT + дедупликация generic-кода** на .NET 10 LTS: компактнее и быстрее скомпилированный код.
- **NPC update LOD:** NPC, монстры и другие персонажи в локациях, где вас нет, обновляются реже с масштабированной скоростью движения.
- **Горячие пути SMAPI:** dirty-tracked watchers, инкрементальные снапшоты инвентарей/сундуков, более лёгкое поднятие событий и троттлинг одинаковых повторяющихся ошибок модов — устаревший мод больше не заливает лог и не тормозит кадры.
- **Загрузка:** фоновый prefetch XNB и кэш payload, ленивая проверка существования тайлшитов (без полной загрузки текстур при сборке карт), вытеснение простаивающих ресурсов из кэша контента, опциональная транскодировка LZX→LZ4 и типизированные JSON-сохранения.
- **Рендеринг:** быстрая сортировка/сброс SpriteBatch, отдельный вершинный буфер спрайтов, кэш сэмплеров/матриц, кэши отрисовки и границ тайлов xTile.

### GUI и CLI

- **Windows:** `StardewMAPI.nx.Builder.exe` — однофайловый WPF Builder.
- **Linux:** `stardewmapi-nx-linux-x64` — однофайловый Avalonia Builder; команды CLI (`doctor`, `build`, `provision`, `plan`, `--help`, `--version`) работают через тот же бинарник.
- **macOS:** `stardewmapi-nx-macos-arm64` / `stardewmapi-nx-macos-x64` — тот же GUI/CLI бинарник с ad-hoc подписью.
- При первом запуске бинарник распаковывает runtime-payload в пользовательскую папку данных; **Run Preflight / Build** (или `provision`) скачивает и настраивает недостающие портативные инструменты (.NET SDK, Python, container runtime, где возможно) и собирает образ `stardewmapi-nx-toolchain:20260219-rel3-sdk-net10`.
- Диагностика производительности (строки `fps-profile` + `save-timing` в логе) **по умолчанию выключена в GUI-сборках** (галочка «Performance logging»); в CLI есть `--perf-logging` / `--no-perf-logging`.

### Структура SD-карты

Все runtime-данные лежат в `/switch/StardewMAPI-nx/` на SD: `home/` (сохранения и конфиг), `Mods/` и `smapi-internal/` (данные модов, зеркалируются из NSP при первом запуске), `logs/` (логи лаунчера и SMAPI), `save-backups/` и опциональный `managed.env`. Сам NSP устанавливается как обычное homebrew-приложение (нужны signature-патчи).

<a id="how-it-works"></a>

## Как это работает

1. **Prepare** — проверка десктопной папки игры и модов, копирование входов в рабочую папку вне репозитория.
2. **Patch** — переписывание IL игры под консоль: заглушки десктопных сервисов, системная клавиатура и глифы, регистрация встроенных content readers, настройка кэша контента, JSON-сохранения.
3. **Bake** — анализ модов, офлайн-применение поддерживаемых Harmony-патчей/транспайлеров, генерация API-прокси и запечённого каталога модов, сборка no-JIT SMAPI и managed-хелперов контента.
4. **AOT** — обрезка неиспользуемого кода и компиляция игры, рантайма, SMAPI и модов заранее под CPU консоли; для горячего кода доступны LLVM и дедупликация generic-инстансов.
5. **Link** — линковка нативного лаунчера, рантайма Mono, графических/аудио-библиотек и скомпилированных объектов в homebrew NRO.
6. **Package** — сборка SD-пакета (NRO + данные) или неподписанного homebrew NSP со встроенным контентом и модами.

Тяжёлые стадии идут в контейнеризованном тулчейне, поэтому на хосте нужны только CLI и Docker. На консоли небольшой нативный лаунчер готовит окружение, зеркалирует встроенные данные на SD и запускает управляемую игру.

<a id="quick-start"></a>

## Быстрый старт: по шагам

### Что нужно на всех платформах

- **ОС хоста:** Windows 10/11 x64, Linux x64 или macOS arm64 (Apple Silicon) / x64 (Intel).
- **Своя десктопная копия Stardew Valley 1.6.x:** папка установки с `Stardew Valley.dll`, `MonoGame.Framework.dll` и `Content/` (в полной установке Windows есть и `Stardew Valley.exe`; если его нет, preflight только предупреждает). Игровые файлы никуда не встраиваются и не скачиваются.
- **SMAPI-моды (опционально):** папка, подпапки которой — моды с `manifest.json` (можно указать и одну папку мода). Оставьте папку Mods пустой, чтобы собрать сборку без модов. Поддерживается: **SMAPI, Content Patcher, Harmony-моды, SVE, FTM, JSON-сохранения и системный FPS-счётчик**.
- **`prod.keys` (только для NSP):** ваши собственные ключи консоли, храните их вне репозитория. Запоминается только путь; файл читается только на чтение, а его содержимое никогда не показывается, не логируется, не копируется и не сохраняется.
- **Инструменты хоста:** `bash` (Git Bash в Windows), container runtime (Docker или Podman) с образом тулчейна `stardewmapi-nx-toolchain:20260219-rel3-sdk-net10`, Python 3.12 и .NET SDK 11.0.101. **Run preflight** в GUI или `provision` в CLI сами скачивают и настраивают недостающие портативные инструменты (.NET SDK, Python, container runtime где возможно и образ тулчейна через `scripts/docker/build_release_sdk_image.sh`). В Windows Git Bash — единственный инструмент хоста, который `provision` установить не может; он пишет в лог, как установить Git for Windows.
- **Релизные бинарники:** <https://github.com/DreadLord025/StardewMAPI-nx/releases>.
- **Первый запуск:** бинарник распаковывает встроенный runtime-payload в пользовательскую папку данных и дальше переиспользует его: `%LOCALAPPDATA%\StardewMAPI-nx\runtime\<hash>` в Windows, `$XDG_DATA_HOME/StardewMAPI-nx/runtime/<hash>` (учитывается только абсолютный `XDG_DATA_HOME`) или `~/.local/share/StardewMAPI-nx/runtime/<hash>` в Linux, `~/Library/Application Support/StardewMAPI-nx/runtime/<hash>` в macOS. Удалите эту папку, чтобы откатить изменения; старые папки с другими хешами автоматически не чистятся.

### Windows

#### Windows — GUI (рекомендуется)

1. **Скачайте** `StardewMAPI.nx.Builder.exe` со [страницы релизов](https://github.com/DreadLord025/StardewMAPI-nx/releases) в любую папку.
2. **Запустите** двойным щелчком. Exe не подписан, поэтому при первом запуске SmartScreen может показать предупреждение. Без аргументов открывается окно Builder, а встроенный runtime распаковывается в `%LOCALAPPDATA%\StardewMAPI-nx\runtime\<hash>`.
3. **Заполните левую панель настроек:**
   - **Folders:** *Stardew Valley game folder* — десктопная установка с `Stardew Valley.exe`, `Stardew Valley.dll`, `MonoGame.Framework.dll` и `Content/`; *Mods folder (optional)* — подпапки это SMAPI-моды с `manifest.json`; выбор папки запускает сканирование модов и пишет результат в лог сборки, оставьте поле пустым для сборки без модов; *Output folder* и *Work / cache folder* — держите обе вне репозитория (рабочая папка переиспользуется между сборками, если не отмечен *Fresh prepare*).
   - **Output:** *Output type* — `Single-file NSP (install from the home menu)` или `SD package (NRO + sdcard/ layout)`; *Version string* — по умолчанию `1.00`, попадает в манифесты, имя файла и NACP.
   - **Build profile:** *AOT mode* — `Fast` (по умолчанию, стандартный Mono AOT, сборка быстрее) или `Optimized` (LLVM AOT + дедупликация generic-кода: стадия AOT идёт заметно дольше, код меньше и быстрее); *Fast JSON saves* (`--json-saves`) — **включено по умолчанию** (типизированное JSON-сохранение `SJ01` + zlib; старые XML/zlib-сохранения по-прежнему загружаются, `SaveGameInfo` остаётся XML).
   - **Mods** (активируется после выбора папки Mods): *Mod AOT inputs* — `Full` (по умолчанию, все сборки модов) или `Minimal` (урезанный набор).
   - **Build options:** *Generate ContentReaders.dll automatically*; *Fresh prepare* (перезапуск prepare с нуля, `--fresh`); *Transcode XNB LZX → LZ4* (по умолчанию выключено; быстрее декодирование ассетов на Switch, NSP больше); *Performance logging* (по умолчанию выключено; включает строки `--fps-profile` и `--save-timing` в логе лаунчера); *Docker (aot / link / nsp stages)* — `Auto`, `Force Docker`, `Disable Docker`; *Content root* (опционально, например `romfs:/Content`; NSP-сборки уже используют его по умолчанию).
   - **NSP metadata** (только для NSP): *prod.keys* — только путь, содержимое никогда не показывается, не логируется, не копируется и не хранится; *Title ID* — по умолчанию `0100535444570000` (диапазон homebrew); *Title name*; *Icon* — JPEG 256×256 (по умолчанию встроенный `scripts/nsp/icon-256.jpg`). Автор всегда `DreadLord025` (поля автора нет).
   - **Advanced** (под *Show advanced options*): *Link inputs folder*, *Docker image*, *CLI DLL override*, *Repository root override*.
4. **Нажмите Run preflight.** Если инструментов не хватает, сначала запускается автодоустановка, затем проверки выводят строки OK / WARN / FAIL / SKIP с подсказками `Fix:`; исправьте FAIL-строки и повторите запуск. В Windows:
   - .NET SDK 11.0.101 и Python 3.12.16 портативно ставятся в `%LOCALAPPDATA%\StardewMAPI-nx\tools`.
   - Если Docker нет, установщик Docker Desktop скачивается в `%LOCALAPPDATA%\StardewMAPI-nx\downloads` и запускается с `install --quiet --accept-license` — для этого нужны права администратора. После установки запустите Docker Desktop (иногда требуется выйти из сеанса или перезагрузиться). Без прав администратора в лог выводятся путь к установщику и ручные шаги.
   - Когда Docker доступен, а образа нет, `bash scripts/docker/build_release_sdk_image.sh` собирает `stardewmapi-nx-toolchain:20260219-rel3-sdk-net10` (нужен `bash` из Git Bash в `PATH`).
5. **Нажмите Build.** Справа видны чипы стадий (`prepare → patch → [bake] → aot → link → package [→ nsp]`; `bake` появляется, когда выбрана папка Mods) и живой лог. Кнопки: **Cancel build**, **Open output folder**, **Open stage logs**, **Copy output path**.
6. **Заберите результат:** NSP-сборка пишет `<output>\StardewMAPI-nx-<version>.nsp` и `nsp-manifest.json`; SD-сборка — `<output>\sdcard\`; в обоих случаях создаётся `<output>\build-manifest.json` (и остаётся `build-plan.json`). Логи стадий лежат в `<workdir>\logs\<stage>.log`.
7. **Установка на Switch** — см. [Установка на Switch](#install-switch).

#### Windows — CLI

`StardewMAPI.nx.Builder.exe` — это GUI; CLI-бинарник `stardewmapi-nx.exe` лежит внутри его встроенного runtime-payload. Распакуйте его один раз и вызывайте из PowerShell:

```powershell
# Распаковать runtime-payload; runtime окажется в <dir>\<hash12>\
.\StardewMAPI.nx.Builder.exe --extract-runtime "$env:LOCALAPPDATA\StardewMAPI-nx\runtime-manual"

# Найти встроенный CLI: <dir>\<hash12>\bin\stardewmapi-nx.exe
$cli = Get-ChildItem "$env:LOCALAPPDATA\StardewMAPI-nx\runtime-manual" -Directory |
  ForEach-Object { Join-Path $_.FullName "bin\stardewmapi-nx.exe" } |
  Select-Object -First 1
& $cli --version
```

Дальше запускайте CLI через `& $cli ...`. Команда `provision` работает напрямую; задайте `STARDEWMAPI_NX_PROVISION=1`, если хотите, чтобы `doctor`/`build` тоже автоматически доустанавливали инструменты, как GUI:

```powershell
$env:STARDEWMAPI_NX_PROVISION = "1"   # опционально: автодоустановка перед doctor/build
& $cli provision --dry-run            # показать, чего не хватает / что будет установлено, ничего не меняя
& $cli provision                      # скачать и настроить недостающие инструменты + собрать образ тулчейна

& $cli doctor --game "C:\Program Files (x86)\Steam\steamapps\common\Stardew Valley" --mods "C:\Mods"
& $cli game inspect --path "C:\Program Files (x86)\Steam\steamapps\common\Stardew Valley" --mods "C:\Mods"
& $cli mods validate --mods "C:\Mods" --json -

# Сборка модифицированного NSP (уберите --nsp --keys для SD-пакета)
& $cli build `
  --game-dir "C:\Program Files (x86)\Steam\steamapps\common\Stardew Valley" `
  --mods-dir "C:\Mods" `
  --workdir "$env:USERPROFILE\.cache\stardewmapi-nx" `
  --out-dir "$env:USERPROFILE\.cache\stardewmapi-nx\out" `
  --json-saves --nsp --keys "$env:USERPROFILE\.switch\prod.keys" --aot-mode optimized
```

Из исходников вместо этого используйте PowerShell-обёртку или `dotnet run`:

```powershell
.\tools\stardewmapi-nx.ps1 build --game-dir "..." --mods-dir "..." --workdir "..." --out-dir "..." --json-saves --dry-run
dotnet run --project src\StardewMAPI.Nx.Cli -- build --game-dir "..." --mods-dir "..." --workdir "..." --out-dir "..."
```

Для запуска из исходников нужны .NET 11 SDK и инструменты хоста (`bash`, Python, Docker + образ тулчейна); автодоустановка включена в релизных бинарниках и может быть включена для исходников через `STARDEWMAPI_NX_PROVISION=1`.

### Linux

#### Linux — GUI

1. **Скачайте** `stardewmapi-nx-linux-x64` со [страницы релизов](https://github.com/DreadLord025/StardewMAPI-nx/releases).
2. **Сделайте файл исполняемым и запустите:**
   ```bash
   chmod +x stardewmapi-nx-linux-x64
   ./stardewmapi-nx-linux-x64
   ```
   Без аргументов открывается окно Builder (Avalonia), а встроенный runtime распаковывается в `$XDG_DATA_HOME/StardewMAPI-nx/runtime/<hash>` (учитывается только абсолютный `XDG_DATA_HOME`) или `~/.local/share/StardewMAPI-nx/runtime/<hash>`.
3. **Заполните левую панель настроек:**
   - **Folders:** *Stardew Valley game folder* — десктопная установка с `Stardew Valley.dll`, `MonoGame.Framework.dll` и `Content/`; *Mods folder (optional)* — подпапки это SMAPI-моды с `manifest.json`; выбор папки запускает сканирование модов и пишет результат в лог сборки, оставьте поле пустым для сборки без модов; *Output folder* и *Work / cache folder* — держите обе вне репозитория (рабочая папка переиспользуется между сборками, если не отмечен *Fresh prepare*).
   - **Output:** *Output type* — `Single-file NSP (install from the home menu)` или `SD package (NRO + sdcard/ layout)`; *Version string* — по умолчанию `1.00`, попадает в манифесты, имя файла и NACP.
   - **Build profile:** *AOT mode* — `Fast` (по умолчанию, стандартный Mono AOT, сборка быстрее) или `Optimized` (LLVM AOT + дедупликация generic-кода: стадия AOT идёт заметно дольше, код меньше и быстрее); *Fast JSON saves* (`--json-saves`) — **включено по умолчанию** (типизированное JSON-сохранение `SJ01` + zlib; старые XML/zlib-сохранения по-прежнему загружаются, `SaveGameInfo` остаётся XML).
   - **Mods** (активируется после выбора папки Mods): *Mod AOT inputs* — `Full` (по умолчанию, все сборки модов) или `Minimal` (урезанный набор).
   - **Build options:** *Generate ContentReaders.dll automatically*; *Fresh prepare* (перезапуск prepare с нуля, `--fresh`); *Transcode XNB LZX → LZ4* (по умолчанию выключено; быстрее декодирование ассетов на Switch, NSP больше); *Performance logging* (по умолчанию выключено; включает строки `--fps-profile` и `--save-timing` в логе лаунчера); *Docker (aot / link / nsp stages)* — `Auto`, `Force Docker`, `Disable Docker`; *Content root* (опционально, например `romfs:/Content`; NSP-сборки уже используют его по умолчанию).
   - **NSP metadata** (только для NSP): *prod.keys* — только путь, содержимое никогда не показывается, не логируется, не копируется и не хранится; *Title ID* — по умолчанию `0100535444570000` (диапазон homebrew); *Title name*; *Icon* — JPEG 256×256 (по умолчанию встроенный `scripts/nsp/icon-256.jpg`). Автор всегда `DreadLord025` (поля автора нет).
   - **Advanced** (под *Show advanced options*): *Link inputs folder*, *Docker image*, *CLI DLL override*, *Repository root override*.
4. **Нажмите Run preflight.** Если инструментов не хватает, сначала запускается автодоустановка, затем проверки выводят строки OK / WARN / FAIL / SKIP с подсказками `Fix:`; исправьте FAIL-строки и повторите запуск. В Linux:
   - .NET SDK 11.0.101 и Python 3.12.16 портативно ставятся в `$XDG_DATA_HOME/StardewMAPI-nx/tools` (или `~/.local/share/StardewMAPI-nx/tools`).
   - Используется существующий Docker или Podman; если нет ни того, ни другого, портативный rootless Podman 6.2.1 ставится в `<data>/tools/podman` без sudo. Если он не может работать на машине, в лог выводятся ручные шаги, а preflight показывает ошибку.
   - Образ тулчейна `stardewmapi-nx-toolchain:20260219-rel3-sdk-net10` при отсутствии собирается через `scripts/docker/build_release_sdk_image.sh`.
5. **Нажмите Build.** Справа видны чипы стадий (`prepare → patch → [bake] → aot → link → package [→ nsp]`; `bake` появляется, когда выбрана папка Mods) и живой лог. Кнопки: **Cancel build**, **Open output folder**, **Open stage logs**, **Copy output path**.
6. **Заберите результат:** NSP-сборка пишет `<output>/StardewMAPI-nx-<version>.nsp` и `nsp-manifest.json`; SD-сборка — `<output>/sdcard/`; в обоих случаях создаётся `<output>/build-manifest.json` (и остаётся `build-plan.json`). Логи стадий лежат в `<workdir>/logs/<stage>.log`.
7. **Установка на Switch** — см. [Установка на Switch](#install-switch).

#### Linux — CLI

Тот же бинарник — и GUI, и CLI: без аргументов открывается Builder, с аргументами запускается CLI (делегируется встроенному `bin/stardewmapi-nx`). `--help` и `--version` обрабатываются на месте, без распаковки runtime.

```bash
chmod +x stardewmapi-nx-linux-x64
./stardewmapi-nx-linux-x64 --version
./stardewmapi-nx-linux-x64 provision --dry-run     # показать, чего не хватает / что будет установлено
./stardewmapi-nx-linux-x64 provision               # скачать/настроить инструменты + собрать образ тулчейна

./stardewmapi-nx-linux-x64 doctor --game "$HOME/Stardew Valley" --mods "$HOME/Stardew Mods"
./stardewmapi-nx-linux-x64 game inspect --path "$HOME/Stardew Valley" --mods "$HOME/Stardew Mods"
./stardewmapi-nx-linux-x64 mods validate --mods "$HOME/Stardew Mods" --json -

# Модифицированный NSP
./stardewmapi-nx-linux-x64 build \
  --game-dir "$HOME/Stardew Valley" \
  --mods-dir "$HOME/Stardew Mods" \
  --workdir "$HOME/.cache/stardewmapi-nx" \
  --out-dir "$HOME/.cache/stardewmapi-nx/out" \
  --json-saves --nsp --keys "$HOME/.switch/prod.keys" --aot-mode optimized

# SD-пакет: та же команда без --nsp --keys
./stardewmapi-nx-linux-x64 build \
  --game-dir "$HOME/Stardew Valley" \
  --mods-dir "$HOME/Stardew Mods" \
  --workdir "$HOME/.cache/stardewmapi-nx" \
  --out-dir "$HOME/.cache/stardewmapi-nx/out" \
  --json-saves --aot-mode optimized
```

Добавьте `--dry-run`, чтобы напечатать план стадий без записи файлов; `--help` или `build --help` перечисляет все опции. Из исходников используйте `tools/stardewmapi-nx.sh` или `dotnet run --project src/StardewMAPI.Nx.Cli -- ...`.

### macOS

#### macOS — GUI

1. **Скачайте** `stardewmapi-nx-macos-arm64` (Apple Silicon) или `stardewmapi-nx-macos-x64` (Intel) со [страницы релизов](https://github.com/DreadLord025/StardewMAPI-nx/releases).
2. **Сделайте файл исполняемым и запустите:**
   ```bash
   chmod +x stardewmapi-nx-macos-arm64
   ./stardewmapi-nx-macos-arm64
   ```
   Релиз подписан ad-hoc. Если Gatekeeper его блокирует, щёлкните по бинарнику правой кнопкой → **Open** (подтвердите один раз) или снимите атрибут карантина: `xattr -dr com.apple.quarantine stardewmapi-nx-macos-arm64`. Без аргументов открывается окно Builder (Avalonia), а встроенный runtime распаковывается в `~/Library/Application Support/StardewMAPI-nx/runtime/<hash>`.
3. **Заполните левую панель настроек:**
   - **Folders:** *Stardew Valley game folder* — десктопная установка с `Stardew Valley.dll`, `MonoGame.Framework.dll` и `Content/`; *Mods folder (optional)* — подпапки это SMAPI-моды с `manifest.json`; выбор папки запускает сканирование модов и пишет результат в лог сборки, оставьте поле пустым для сборки без модов; *Output folder* и *Work / cache folder* — держите обе вне репозитория и внутри `/Users`, чтобы Docker Desktop / Colima могли их монтировать (рабочая папка переиспользуется между сборками, если не отмечен *Fresh prepare*).
   - **Output:** *Output type* — `Single-file NSP (install from the home menu)` или `SD package (NRO + sdcard/ layout)`; *Version string* — по умолчанию `1.00`, попадает в манифесты, имя файла и NACP.
   - **Build profile:** *AOT mode* — `Fast` (по умолчанию, стандартный Mono AOT, сборка быстрее) или `Optimized` (LLVM AOT + дедупликация generic-кода: стадия AOT идёт заметно дольше, код меньше и быстрее); *Fast JSON saves* (`--json-saves`) — **включено по умолчанию** (типизированное JSON-сохранение `SJ01` + zlib; старые XML/zlib-сохранения по-прежнему загружаются, `SaveGameInfo` остаётся XML).
   - **Mods** (активируется после выбора папки Mods): *Mod AOT inputs* — `Full` (по умолчанию, все сборки модов) или `Minimal` (урезанный набор).
   - **Build options:** *Generate ContentReaders.dll automatically*; *Fresh prepare* (перезапуск prepare с нуля, `--fresh`); *Transcode XNB LZX → LZ4* (по умолчанию выключено; быстрее декодирование ассетов на Switch, NSP больше); *Performance logging* (по умолчанию выключено; включает строки `--fps-profile` и `--save-timing` в логе лаунчера); *Docker (aot / link / nsp stages)* — `Auto`, `Force Docker`, `Disable Docker`; *Content root* (опционально, например `romfs:/Content`; NSP-сборки уже используют его по умолчанию).
   - **NSP metadata** (только для NSP): *prod.keys* — только путь, содержимое никогда не показывается, не логируется, не копируется и не хранится; *Title ID* — по умолчанию `0100535444570000` (диапазон homebrew); *Title name*; *Icon* — JPEG 256×256 (по умолчанию встроенный `scripts/nsp/icon-256.jpg`). Автор всегда `DreadLord025` (поля автора нет).
   - **Advanced** (под *Show advanced options*): *Link inputs folder*, *Docker image*, *CLI DLL override*, *Repository root override*.
4. **Нажмите Run preflight.** Если инструментов не хватает, сначала запускается автодоустановка, затем проверки выводят строки OK / WARN / FAIL / SKIP с подсказками `Fix:`; исправьте FAIL-строки и повторите запуск. В macOS:
   - .NET SDK 11.0.101 и Python 3.12.16 портативно ставятся в `~/Library/Application Support/StardewMAPI-nx/tools`.
   - Используется существующий `docker`, `podman` или `colima`. Если есть Homebrew, недостающие `docker`/`colima` ставятся через `brew install docker colima` и запускаются через `colima start --cpu 4 --memory 8`. Без Homebrew в лог выводятся команда Homebrew и ссылка на `.dmg` Docker Desktop (автоматической установки с правами администратора нет). Перед сборкой запустите container runtime.
   - Образ тулчейна `stardewmapi-nx-toolchain:20260219-rel3-sdk-net10` при отсутствии собирается через `scripts/docker/build_release_sdk_image.sh`.
5. **Нажмите Build.** Справа видны чипы стадий (`prepare → patch → [bake] → aot → link → package [→ nsp]`; `bake` появляется, когда выбрана папка Mods) и живой лог. Кнопки: **Cancel build**, **Open output folder**, **Open stage logs**, **Copy output path**.
6. **Заберите результат:** NSP-сборка пишет `<output>/StardewMAPI-nx-<version>.nsp` и `nsp-manifest.json`; SD-сборка — `<output>/sdcard/`; в обоих случаях создаётся `<output>/build-manifest.json` (и остаётся `build-plan.json`). Логи стадий лежат в `<workdir>/logs/<stage>.log`.
7. **Установка на Switch** — см. [Установка на Switch](#install-switch).

#### macOS — CLI

Тот же бинарник — и GUI, и CLI: без аргументов открывается Builder, с аргументами запускается CLI (делегируется встроенному `bin/stardewmapi-nx`). Используйте `stardewmapi-nx-macos-arm64` на Apple Silicon или `stardewmapi-nx-macos-x64` на Intel; `--help` и `--version` обрабатываются на месте, без распаковки runtime.

```bash
chmod +x stardewmapi-nx-macos-arm64
./stardewmapi-nx-macos-arm64 --version
./stardewmapi-nx-macos-arm64 provision --dry-run     # показать, чего не хватает / что будет установлено
./stardewmapi-nx-macos-arm64 provision               # скачать/настроить инструменты + собрать образ тулчейна

./stardewmapi-nx-macos-arm64 doctor --game "$HOME/Stardew Valley" --mods "$HOME/Stardew Mods"
./stardewmapi-nx-macos-arm64 game inspect --path "$HOME/Stardew Valley" --mods "$HOME/Stardew Mods"
./stardewmapi-nx-macos-arm64 mods validate --mods "$HOME/Stardew Mods" --json -

# Модифицированный NSP
./stardewmapi-nx-macos-arm64 build \
  --game-dir "$HOME/Stardew Valley" \
  --mods-dir "$HOME/Stardew Mods" \
  --workdir "$HOME/.cache/stardewmapi-nx" \
  --out-dir "$HOME/.cache/stardewmapi-nx/out" \
  --json-saves --nsp --keys "$HOME/.switch/prod.keys" --aot-mode optimized

# SD-пакет: та же команда без --nsp --keys
./stardewmapi-nx-macos-arm64 build \
  --game-dir "$HOME/Stardew Valley" \
  --mods-dir "$HOME/Stardew Mods" \
  --workdir "$HOME/.cache/stardewmapi-nx" \
  --out-dir "$HOME/.cache/stardewmapi-nx/out" \
  --json-saves --aot-mode optimized
```

Добавьте `--dry-run`, чтобы напечатать план стадий без записи файлов; `--help` или `build --help` перечисляет все опции. Из исходников используйте `tools/stardewmapi-nx.sh` или `dotnet run --project src/StardewMAPI.Nx.Cli -- ...`.

### Опции CLI, результаты и коды выхода (все платформы)

Полный справочник — справка CLI (`--help`, `build --help`, `provision --help`, ...). Основные опции:

| Опция | Назначение |
| --- | --- |
| `--game-dir <dir>` (алиасы `--game`, `--path`) | Папка установки Stardew Valley. |
| `--mods-dir <dir>` (алиас `--mods`) | Mod root folder; `build`/`plan` accept one root (multiple roots fail with `MULTIPLE_MODS_ROOTS`); baked when present. |
| `--workdir <dir>` | Рабочая/кэш-папка стадий (по умолчанию `~/.cache/stardewmapi-nx`). |
| `--out-dir <dir>` (алиасы `--output`, `-o`) | Output directory for `build-manifest.json`, `nsp-manifest.json`, the `.nsp` or `sdcard/` (default: `STARDEWMAPI_NX_OUT_DIR` or `<workdir>/dist`). |
| `--nsp` / `--keys <path>` | Запустить стадию упаковки NSP; путь к `prod.keys` (только чтение, никогда не копируется и не печатается). |
| `--json-saves` | Сгенерировать `SaveSerialization.dll` и перевести основное сохранение на типизированный JSON (`SJ01` + zlib). |
| `--no-bake` | Пропустить стадию bake, даже если моды есть. |
| `--aot-mode fast\|optimized` | Профиль AOT: `fast` (по умолчанию) или `optimized` (LLVM AOT + дедупликация generic-кода; сборка дольше, код меньше и быстрее). |
| `--lz4-xnb` | Транскодировать XNB LZX → чистый LZ4 на стадии package/NSP (по умолчанию выключено). |
| `--perf-logging` / `--no-perf-logging` | Принудительно включить или выключить диагностику производительности stage_patch (`--fps-profile` + `--save-timing`); в справке CLI указано, что для прямых CLI-сборок они включены по умолчанию, а GUI-сборки передают `--no-perf-logging`, если не включена галочка *Performance logging*. |
| `--docker` / `--no-docker` | Force or disable Docker wrapping of the aot/link/nsp stages (default: auto - Docker on Windows/macOS, and on Linux without both devkitPro and mono-nx SDK). |
| `--fresh` | Перезапустить prepare с нуля (`stage_prepare.sh --clean`). |
| `--json`, `--dry-run`, `--help`, `--version` | JSON-вывод, печать плана без записи файлов, справка, версия. |

**Результаты:** `<output>/StardewMAPI-nx-<version>.nsp` + `nsp-manifest.json` или `<output>/sdcard/`; `<output>/build-manifest.json` и `build-plan.json`; логи стадий в `<workdir>/logs/<stage>.log`.

**Коды выхода:** `0` успех; `1` ошибка / неверный ввод (включая ошибку скачивания, проверки контрольной суммы, распаковки или сборки образа и провал валидации); `2` ошибка использования (неверные аргументы или неизвестная команда); `3` отсутствующая предпосылка или требуется ручное действие (например, Docker-демон не запущен); упавшая стадия сборки передаёт свой ненулевой код выхода.

<a id="install-switch"></a>

### Установка на Switch (все платформы)

**Вариант A — однофайловый NSP.** На CFW-консоли с signature-патчами (sys-patch/sigpatches) установите `<output>/StardewMAPI-nx-<version>.nsp` через DBI over MTP и запустите новое homebrew-приложение из домашнего меню. NSP устанавливается как обычное homebrew-приложение и содержит Content, Mods и `smapi-internal` в своём RomFS.

**Вариант B — SD-пакет.** Скопируйте содержимое `<output>/sdcard/` в корень SD-карты, чтобы получились `/switch/StardewMAPI-nx.nro` и `/switch/StardewMAPI-nx/...`, затем запустите `/switch/StardewMAPI-nx.nro` из hbmenu.

**Первый запуск и runtime-данные (оба варианта):**

- При первом запуске лаунчер зеркалирует встроенные данные в `/switch/StardewMAPI-nx/` по мере необходимости: для NSP-сборок встроенные `Mods/` и `smapi-internal/` копируются из RomFS NSP на SD-карту (при следующих запусках копирование пропускается, если встроенное дерево не изменилось), а `Content/ContentHashes.json` зеркалируется в `/switch/StardewMAPI-nx/Content/`, тогда как сам Content читается из RomFS. SD-пакеты уже содержат `Content/`, `Mods/` и `smapi-internal/` в `/switch/StardewMAPI-nx/`.
- Существующие Switch-сохранения из официальных данных сохранений консоли импортируются при первом запуске.
- Данные и сохранения лежат в `/switch/StardewMAPI-nx/home/`; логи — в `/switch/StardewMAPI-nx/logs/`, по одному логу лаунчера на запуск в `logs/launcher/launcher-*.log`; бэкапы сохранений SMAPI — в `/switch/StardewMAPI-nx/save-backups/`.
- Опциональный `/switch/StardewMAPI-nx/managed.env` (по одной строке `KEY=VALUE`) переопределяет параметры рантайма без пересборки.

<a id="roadmap"></a>

## Планы

Проект стабилен в версии 1.1.3-hotfix. Дальше — постепенные улучшения: большие коллекции модов и больше паттернов динамических Harmony/транспайлеров, дальнейшая оптимизация загрузки и времени кадра, общая полировка.

<a id="credits"></a>

## Благодарности

Особая благодарность авторам оригинальных проектов:

- **Eric "ConcernedApe" Barone** и команде Stardew Valley — за игру.
- **Pathoschild и участникам SMAPI** — за SMAPI, тулкит и моддинг-экосистему.
- **jackson-72811** — за оригинальный Switch-Smapi, с которого начался этот порт.
- **Sickhead Games** и **команде MonoGame** — за MonoGame и консольные/Vulkan-бэкенды.
- **Atmosphere-NX и UltraNX (redraz)** — за CFW/homebrew-экосистему для проверки на железе.
- **devkitPro, libnx, switch-tools, Mesa / NVK, SDL2 и FAudio** — за открытый homebrew-тулчейн.
- **Andreas Pardeike и участникам Harmony / MonoMod** — за Harmony и runtime-патчинг.
- **exelix11 и JohnUzoka** — за mono-nx / dotnet_runtime; **pixelomer и zxkzxx** — за независимые работы по LLVM AOT в mono-nx и исследования Stardew на Switch.
- **masagrator** — за SaltyNX и протокол NX-FPS shared block.
- **StardewModders, разработчикам NeXium, rlaphoenix (hacBrewPack) и SciresM (hactool)** — за reference-сборки, эмулятор и упаковку NSP.
- Всем авторам модов, тестерам и участникам сообществ Stardew Valley и Switch homebrew.

Форк Switch-Smapi в `external/Switch-Smapi` встроен как плагин (no-JIT слой совместимости SMAPI, фасад `0Harmony`, семантика модов), а не как системный модуль Atmosphère.

<a id="docs"></a>

## Документация

- [Архитектура](docs/ARCHITECTURE.md) — компоненты, пайплайн, рантайм, ограничения.
- [Форки и апстримы](docs/FORKS.md) — опубликованные форки фундамента, изменения, ссылки.
- [Third-party notices](THIRD_PARTY_NOTICES.md) — лицензии и ссылки на апстримы.
- [README скриптов сборки](scripts/README.md) и [README GUI](src/StardewMAPI.Nx.Gui/README.md) — стадии, опции, манифесты и коды выхода.
- [Дизайн системы](docs/superpowers/specs/2026-12-19-stardewmapi-nx-design.md) и [журнал bring-up](docs/plans/2026-12-19-initial-plan.md).
- Исследования и заметки по производительности в [`docs/research/`](docs/research/).

<a id="license"></a>

## Лицензия и правовая информация

- **Лицензия проекта:** [MIT](LICENSE) (Copyright © 2026 DreadLord025). Сторонние компоненты сохраняют свои лицензии — см. [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md) и [docs/FORKS.md](docs/FORKS.md).
- **Никаких проприетарных материалов:** репозиторий и релизы не содержат игровых файлов и ассетов Stardew Valley, бинарников модов, Nintendo SDK, Sickhead BRUTE, ключей консоли (`prod.keys`) и title keys.
- **Только homebrew:** неподписанным NSP нужны CFW/homebrew-консоль с signature-патчами. Проект для законного личного использования с купленной вами игрой, не для пиратства или распространения игрового контента.
