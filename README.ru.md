[English](README.md) | **Русский** | [Українська](README.uk.md) | [中文](README.zh.md)

<div align="center">

# StardewMAPI-nx

**Офлайн-инструмент AOT-запекания модов и порт среды выполнения, превращающий вашу собственную настольную копию Stardew Valley 1.6.15.x и моды SMAPI в homebrew-сборку для Nintendo Switch (NRO с экспериментальным путём упаковки в NSP).**

[![Status](https://img.shields.io/badge/status-early%20preview-F59E0B?style=for-the-badge)](#status)
[![License](https://img.shields.io/badge/license-MIT-22C55E?style=for-the-badge)](LICENSE)
[![Host](https://img.shields.io/badge/host-Windows%20%7C%20Linux-3B82F6?style=for-the-badge)](#requirements)
[![Target](https://img.shields.io/badge/target-Switch%20homebrew-E11D48?style=for-the-badge)](#architecture)
[![.NET](https://img.shields.io/badge/.NET-11-7C3AED?style=for-the-badge)](#requirements)
[![Toolchain](https://img.shields.io/badge/toolchain-Docker%20%7C%20WSL2-0EA5E9?style=for-the-badge)](#requirements)

</div>

> [!IMPORTANT]
> **Ранняя предварительная версия — состояние разработки на 2026-12-21 (`main` @ `64ccc49`).** Хостовый сборщик/CLI, WPF GUI, гейты анализатора и vanilla-рантайм Mono AOT реальны и пригодны к использованию, но порт ещё не завершён.
>
> **Что уже работает:** хостовый CLI `stardewmapi-nx` с оркестратором `build`, команды NSP (`nsp`, `build --nsp`, по умолчанию `--content-root romfs:/Content`), проверки NSP в doctor и встроенный NSP `--zip`; однократное WPF-приложение для Windows (`StardewMAPI.nx.Builder`) на базе протестированной библиотеки Core; единый vanilla AOT NRO, который загружается на реальной Switch V2 до титульного экрана и заходит на новую ферму; звук исправлен и проверен на железе; дисплей Design C v2 (физический вывод по умолчанию 720p с логической раскладкой 1920×1080, Fullscreen HD исправлен, Full HD выбирается) проверен в NeXium; сохранение работает — исправлен баг writer'а `XmlSerializer` с рефлексией в .NET 9/BCL (проход GamePatcher + автоматический `patch-bcl` в `stage_aot.sh`); официальные сохранения Switch импортируются лаунчером только для чтения, а основные файлы сохранений, сжатые zlib, распаковываются; гейты совместимости анализатора и детерминированный отчёт в Markdown/text/JSON; упаковка неподписанного homebrew NSP проверена на хосте; запекание модов, API-прокси и фасад `0Harmony` проверены на хосте, а 82-модульный NRO с модами загружается в NeXium.
>
> **Ещё в работе / известно сломано:** **загрузка** сохранений не работает ни для одного сохранения (исправление в работе); дисплей v2 всё ещё требует визуальной проверки на железе (включая масштабирование VI в доке); вибрация не работает (исправление в работе); новые гейты анализатора помечают NPCMapLocations 3.5.2 как **Fail/Blocked**, потому что PNG-контент модов декодируется через SkiaSharp (исправление с managed-загрузкой PNG/TMX-контента в работе); выполнение модов на устройстве, перелинкованный NSP с content-root и установка/запуск NSP на железе ожидаются; транспайлеры/динамический Harmony спроектированы, но не реализованы; WPF GUI проверен только компиляцией в headless-режиме и отключает опции Full mod AOT, пока CLI их не поддерживает. См. [Статус](#status) и [Дорожную карту](#roadmap).

---

## Содержание

- [Обзор](#overview)
- [Статус](#status)
- [Архитектура](#architecture)
- [Структура репозитория](#layout)
- [Требования](#requirements)
- [Сборка и запуск](#building)
- [Правовая информация и владение](#legal)
- [Дорожная карта и известные ограничения](#roadmap)
- [Документация](#docs)
- [Лицензия](#license)
- [Благодарности и отказ от ответственности](#credits)

---

<a id="overview"></a>

## Обзор

**StardewMAPI-nx** берёт принадлежащую пользователю настольную установку **Stardew Valley 1.6.15.x** (Steam, GOG или эквивалентная локальная копия) и папку с **модами SMAPI** и собирает самодостаточный **homebrew-образ для Nintendo Switch**, в котором игра и поддерживаемые моды заранее скомпилированы (Mono AOT + LLVM) для ARM64 Horizon OS.

Конвейер работает **офлайн на хосте под Windows или Linux**. Файлы игры, бинарники модов, консольные ключи и дампы не распространяются вместе с этим репозиторием; все входные данные остаются на машине пользователя.

| Это | Это не |
| --- | --- |
| Офлайн-сборщик AOT для вашей собственной настольной игры и модов SMAPI | Загрузчик модов для официальной игры Stardew Valley из eShop на Switch |
| Homebrew-сборка на открытых компонентах (`mono-nx`, MonoGame DesktopVK, Mesa NVK, SDL2, FAudio, libnx) | Распространитель Stardew Valley, модов, консольных ключей или дампов игры |
| Конвейер упреждающей компиляции (AOT) для ARM64 Horizon OS (без JIT и без интерпретатора) | Среда выполнения с JIT; изменение набора модов всегда требует пересборки |
| Независимый исследовательский/homebrew-проект | Аффилирован с ConcernedApe, SMAPI, Nintendo или devkitPro либо одобрен ими |

**Конвейер в одной строке:** ваша игра + ваши моды → офлайн-патчинг IL + запекание Harmony → Mono AOT + LLVM → Switch NRO с Vulkan (или неподписанный homebrew NSP) → payload для SD-карты.

---

<a id="status"></a>

## Статус

> **Текущий этап:** активно идут фаза 2 (bring-up рантайма) и фаза 3 (офлайн-запекание SMAPI); vanilla-рантайм прошёл первичный bring-up на железе, а интеграция CLI/doctor/content-root для NSP, WPF GUI и гейты/отчёт анализатора уже влиты, тогда как загрузка сохранений, проверка дисплея v2 на железе, вибрация, загрузка PNG/TMX-контента модов, сквозной путь перелинкованного NSP с content-root/железом и реализация транспайлеров остаются открытыми.

### Что уже работает

| Область | Состояние | Примечания |
| --- | --- | --- |
| **Хостовый сборщик и CLI** | ✅ Работает | Решение .NET 11 (`StardewMAPI-nx.sln`), CLI `stardewmapi-nx`, 13 тестовых проектов. Последние задокументированные счётчики по проектам: CLI **117**, Analyzer **34**, `Gui.Core` **81**, GamePatcher **131**, Baking **77**. `build` выполняет реальную цепочку стадий (с опциональным `--nsp` как стадией 7; `--nsp` по умолчанию задаёт для патча `--content-root romfs:/Content`, переопределяется через `--content-root [ROOT]` / `--no-content-root`); `nsp` запускает упаковку NSP; `doctor` включает проверки NSP + `nsp-content-root`; логи по стадиям, `build-manifest.json` и обёрнутые в Docker `aot`/`link`/`nsp` в Windows/macOS. Workflow GitHub Actions определён в `.github/workflows/ci.yml` (сборка/тесты решения + проверки скриптов); файлов игры и железа в CI нет. |
| **Vanilla AOT NRO на железе** | ✅ Работает | Загружается на реальной **Switch V2 (Mariko, HOS 23.6.0, UltraNX 3.1 R4, портативный режим 1280×720)** до титульного экрана и заходит на новую ферму: работают графика, ввод с геймпада/D-pad, меню и скриптовые диалоги NPC. Единый vanilla NRO (`StardewMAPI-nx-vanilla-unified.nro`, 234 922 704 Б, SHA-256 `f9ad8d51…a27b4c6`) — текущая базовая сборка. |
| **Гейты анализатора и отчёт** | ✅ Реализовано; первый тестовый мод теперь заблокирован | Гейты совместимости (`GateVerdict` Pass/Warn/Fail/Unknown, `ModKind`, `BakeDecision`; гейты `input`, `mod-entry`, `manifest`, `framework`, `dependencies`, `dynamic-code`, `harmony`, `native`, `unsupported-api`, `api-proxy`, `content`, `assets`, `runtime`) с практическими рекомендациями. Детерминированный пользовательский отчёт в Markdown/text/JSON (схема `stardewmapi-nx.analyzer-report/1`; отдельный `stardewmapi-nx-analyzer analyze` или `scan` с `--report` и `--format`, 34 теста). NPCMapLocations 3.5.2 теперь **Fail/Blocked** (`MOD_CONTENT_PNG_UNSUPPORTED`: `IModContentHelper.Load` PNG → `ModContentManager.LoadRawImageData` → SkiaSharp/`libSkiaSharp`, 901 заглушённый P/Invoke, managed PNG-декодера пока нет); исправление с managed-загрузкой PNG/TMX-контента модов в работе. |
| **Звук** | ✅ Исправлено, проверено на железе | Причина была в бэкенде FAudio из MonoGame: `MGA_Buffer_InitializeXact` не заполняла `FAudioBuffer`, поэтому каждый звук из XACT wave-bank микшировался в тишину. `native/mgruntime/patches/monogame-faudio-xact.patch` заполняет её (а также исправляет длительность ADPCM и добавляет диагностику `mg-audio:`); `sdl2-audio.patch` задаёт период аудиоустройства в 1024 кадра и переносит SDL-микшер на ядро 2. Первый ненулевой микс проверен в NeXium; музыка титульного экрана и SFX проверены на железе. |
| **Масштабирование UI/мира и оконные режимы** | ✅ Design C v2 влит; проверено в NeXium, визуальная проверка на железе ожидается | Design C (`577949c`) рендерит Stardew в фиксированной **логической раскладке 1920×1080**, тогда как физический вывод Vulkan независим: вывод по умолчанию теперь **1280×720** (масштабированный вьюпорт 0.6667), а **1920×1080 (Full HD) выбирается** в опциях Fullscreen. Нативные `MGG_GraphicsDevice_SetOutputResolution` + совместимые `SwitchDisplay`/`DisplayModeCollection` (`monogame-switch.patch`, `monogame-stardew-compat.patch`) исправляют ранее сломанную комбинацию **Fullscreen + HD** и сохраняют для Windowed/Borderless вывод 720p. Матрица из 4 комбинаций в NeXium (Windowed, Borderless, Fullscreen HD, Fullscreen Full HD) проходит на 60 Гц с 0 ошибок, плюс `mg-smoke2` PASS; пересоберите `native/mgruntime` + `native/monogame-compat` и перелинкуйте с новыми libs/DLL. Визуальный тест на железе (все четыре режима, живое переключение 1280↔1920, `startup_preferences`) и масштабирование VI в доке всё ещё ожидаются. |
| **Запись сохранений** | ✅ Исправлено в конвейере | Падение при первом сохранении было настоящим багом рефлексии `XmlSerializer` в BCL .NET 9 (`ReflectionXmlSerializationWriter.WriteStructMethod` искал `ShouldSerialize*` с `DeclaredOnly`, а `Item.ShouldSerializeparentSheetIndex` наследуется). Исправлено проходом GamePatcher `add-item-should-serialize-overrides` (46 конкретных типов `Item`) **и** `patch-bcl` для SDK-сборки `System.Private.Xml.dll` (флаги writer'а 62→60, `ResolveAddMethod` у reader'а). `stage_aot.sh` применяет BCL-патч автоматически в своём режиме по умолчанию `auto` и записывает его в `aot-manifest.json` (`bclPatch`). Проба на десктопе: 19/19 предметов сериализуются и проходят round-trip, XML идентичен динамическому сериализатору. |
| **Загрузка сохранений** | ❌ Сломано; исправление в работе | Тест единого NRO на железе показал, что **загрузка сохранений не работает ни для одного сохранения**; причина расследуется (путь загрузки сохранений через рефлексию/`SaveGame` в mono-nx). Патч BCL-ридера от `AmbiguousMatchException` уже в конвейере, но полная загрузка сохранений на железе пока не проверена. |
| **Импорт официальных сохранений Switch** | ✅ Импорт проверен на железе; zlib-дополнение ждёт повторной проверки на железе | Лаунчер открывает данные сохранений официальной игры **только для чтения**, зеркалирует их на SD и копирует `SaveGameInfo` + основное сохранение в папку сохранений игры (побеждает первый импорт; данные консоли никогда не записываются). Прогон на железе подтвердил монтирование только для чтения и импорт. Официальная Switch-версия 1.6.15.13 сжимает основной файл сохранения через zlib (`78 9C`), тогда как `SaveGameInfo` остаётся обычным XML; `switch_saves.c` теперь распознаёт zlib RFC 1950 и распаковывает его (лимит 64 MiB, откат на сырые данные, продвигается только XML-вывод). Проверено на хосте на реальных официальных файлах, проверено линковкой и загрузкой в NeXium; повторная проверка на железе ожидается. Резервная папка: `sdmc:/switch/StardewMAPI-nx/saves-import/`. |
| **Упаковка NSP и CLI** | 🟡 CLI + подключение content-root проверены на хосте; перелинковка + железо ожидаются | `scripts/stage_nsp.sh` собирает неподписанный homebrew NSP со встроенным Content через hacbrewpack v3.05 (`elf2nso` → `npdmtool` → `nacptool` → RomFS → `hacbrewpack` → валидация PFS0/hactool); сквозная сборка на хосте дала NSP 678 531 800 Б с NPDM/IVFC GOOD. Подключение в CLI завершено: `stardewmapi-nx nsp`, `build --nsp` (стадия 7 после `package`), `--from-stage nsp`, проверки `doctor` (`nsp-files`, `nsp-toolchain`, `nsp-hacbrewpack`, `nsp-keys`, `nsp-content`, `nsp-output`, `nsp-content-root`), `--no-content` smoke NSP и встроенный `--zip` (`StardewMAPI-nx-<version>-nsp.zip` с NSP + `nsp-manifest.json`, stdlib `ZipFile`). Цепочка content-root влита (`e1c66f2`, подключение в CLI `c6e1423`): проход `nsp-content-root` в GamePatcher (13-й проход, включается `--content-root`; `GameRunner..ctor` выбирает `STARDEWMAPI_NX_CONTENT_ROOT` или `Content`; `LocalizedContentManager.GetContentRoot()` возвращает `/stardew/Content`), `stage_patch.sh --content-root [ROOT]` (по умолчанию `romfs:/Content`, записывается в `patch.json`), `build --nsp` по умолчанию использует `--content-root romfs:/Content` (с переопределениями `--content-root [ROOT]` / `--no-content-root` и предупреждениями в plan/после запуска), зеркалирование лаунчером `romfs:/Content/ContentHashes.json`, `romfs:/smapi-internal` и `romfs:/Mods` на SD (пользовательские конфиги сохраняются), пути Baking `/stardew/Mods` и `contentRoot` в `nsp-manifest.json`. Тесты CLI: 117; реальные запуски NSP из CLI проверены только dry-run/фейковыми скриптами. Остаётся: перелинковка + e2e NSP с этим проходом (существующий e2e NSP создан до него; запуск без Content на SD), реальная сборка NSP из CLI внутри контейнера, установка/запуск через DBI на железе, опционально `.nsz`. |
| **Запекание модов, прокси, Harmony** | 🟡 Проверено на хосте; запуск на устройстве ожидается | No-JIT форк SMAPI, офлайн-патчер Patcher (prefix/postfix/finalizer), проходы GamePatcher (13; `nsp-content-root` включается `--content-root`), `Baking` (`BakedModCatalog.g.cs`, `BakedMods.csproj`, исполняемый bootstrap), `Proxies` (прокси `GetApi<T>`), `ContentReaders` (333/333 строк XNB-reader'ов; шрифтовые атласы DXT1/3/5) и AOT-безопасный stub-фасад `0Harmony` — всё работает на хосте. NPCMapLocations 3.5.2 запечён end-to-end, а его extras + ContentReaders через AOT линкуются в **82-модульный NRO** (268 237 676 Б, SHA-256 `147a40da…511e`), который загружается в NeXium (бинарник с пропатченной кучей) на 60 Гц с 0 ошибок — но новые гейты Анализатора помечают его как Blocked в рантайме, пока не появится managed-загрузка PNG/TMX-контента модов (см. строку «Анализатор»). Реальная загрузка и работа модов на железе пока не проверены; бюджет линковки напряжённый. |
| **Транспайлеры / динамический Harmony** | 📐 Дизайн готов; реализация ожидается | [`docs/research/transpiler-harmony.md`](docs/research/transpiler-harmony.md) описывает офлайн-хостовый транспайлер времени сборки с настоящим Harmony 2.3.3 (изолированный ALC, захват `CodeInstruction`/`ILGenerator` обратно в Cecil IL), линковую поверхность фасада, EH-осознанную инъекцию, статический оценщик сайтов для динамических вызовов `Harmony.Patch`/`PatchProcessor` и исправления багов plan-контракта. Реализации пока нет; текущий Patcher остаётся только атрибутным prefix/postfix/finalizer. |
| **Вибрация (rumble)** | ❌ Молчит; исправление в работе | Вибрация Switch/SDL2 неактивна (штатный Switch-драйвер SDL2 не сообщает о поддержке вибрации, а SMAPI-хост оставляет хук вибрации незаданным). Сейчас ведётся работа над нативным мостом вибрации. |
| **GUI / единая точка входа** | ✅ Реализовано (Windows WPF); проверено headless | `StardewMAPI.nx.Builder` (`src/StardewMAPI.Nx.Gui`, `net11.0-windows`, только встроенный WPF, без NuGet) + тестируемая `src/StardewMAPI.Nx.Gui.Core` (81 тест). Одноконная форма для игры/модов/`prod.keys`/вывода/title/иконки/версии, пакет NSP или SD, минимальный AOT, `--zip`, режим Docker и расширенные переопределения; 15-проверочный preflight/doctor с подсказками по исправлению; запускает `stardewmapi-nx build`, транслирует живой лог, показывает чипы стадий (`prepare → patch → bake → aot → link → package → nsp`), поддерживает отмену, читает `build-manifest.json` и сохраняет настройки в `%APPDATA%\StardewMAPI-nx\gui-settings.json`. WPF-приложение проверено только компиляцией в headless-режиме (интерактивный UI не запускался). Теперь CLI анонсирует `--content-root`/`--no-content-root`, поэтому поле content-root и проверка возможностей в GUI работают, а NSP-сборки наследуют дефолт CLI `romfs:/Content`; **Full** mod AOT остаётся отключённым, пока CLI не анонсирует полные входные данные AOT. Содержимое ключей никогда не отображается, не логируется, не копируется и не сохраняется. |
| **Экранная клавиатура (OSK)** | ❌ Не реализовано | Ввод текста в игре работает; системная программная клавиатура не подключена (низкий приоритет). |

### Проверенная базовая конфигурация

- **Эталонное железо:** Nintendo Switch V2 (Mariko), HOS 23.6.0, CFW UltraNX 3.1 R4 (на базе Atmosphere), портативный режим 1280×720; официальная Stardew Valley 1.6.15.13 (Global `0100E65002BB8000`, Japan `01009DF004CBC000`).
- **Единый vanilla NRO:** 72 AOT-модуля, 235 603/236 399 методов, AOT `.text` 104 222 256 Б, BCL-патч применён, NRO 234 922 704 Б; загружается в NeXium на 60 Гц с 0 ошибок и проверен на железе на Switch V2.
- **Доказательства по сохранениям/импорту:** `launcher.log` с железа показывает старт `mg-audio:`, монтирование/импорт официального сохранения только для чтения (`switch-saves:`) и цели глубины 1920×1080; загрузка сохранений в том же прогоне всё ещё падает.
- **Цикл разработки:** NeXium 0.1.0 под Windows (только NRO, без ключей/прошивки; удаляйте устаревший `<homebrew_dir>/<name>.nro` перед каждой загрузкой) и реальное железо через MTP (`tools/mtp-tool`).

---

<a id="architecture"></a>

## Архитектура

В StardewMAPI-nx есть **офлайн-сборка на хосте** (`.NET 11` на Windows/Linux) и **homebrew-рантайм**, слинкованный в NRO/NSP.

### Конвейер сборки

```mermaid
flowchart LR
    subgraph Inputs["User-owned inputs"]
        G["Desktop game<br/>Stardew Valley 1.6.15.x"]
        M["SMAPI mods"]
        S["Optional Switch asset overlay"]
        K["prod.keys<br/>(NSP only, never copied)"]
    end

    subgraph Host["Host pipeline — stardewmapi-nx CLI / scripts/stage_*.sh"]
        P0["stage_prepare<br/>validate · stage · prepare.json"]
        P1["stage_patch<br/>GamePatcher IL · compat MonoGame<br/>ContentReaders · mod Harmony · P/Invoke stubs"]
        P2["stage_bake<br/>Harmony plan/apply · BakedMods + proxies + bootstrap<br/>no-JIT SMAPI · 0Harmony · patched Newtonsoft"]
        P3["stage_aot<br/>auto BCL patch · ILLink trim · trampoline pools<br/>mono-aot-cross · RomFS"]
        P4["stage_link<br/>src/native launcher · Mono runtime · mgruntime/SDL2/FAudio<br/>NVK Vulkan · stubs · ELF → NRO"]
        P5["stage_package<br/>sdcard/ layout · smapi-internal · mod data · zip"]
        P6["stage_nsp<br/>via nsp / build --nsp (after package)<br/>elf2nso · npdmtool · nacptool · RomFS+Content<br/>hacbrewpack → unsigned NSP (+ stdlib zip)"]
        P0 --> P1 --> P2 --> P3 --> P4 --> P5
        P5 --> P6
    end

    G --> P0
    M --> P0
    S -.-> P0
    K -.-> P6
    P5 --> O1["SD payload<br/>NRO + Content + mods"]
    P6 --> O2["Homebrew NSP<br/>(+ optional -nsp.zip)"]
```

| Стадия | Что делает | Основные результаты |
| --- | --- | --- |
| **`stage_prepare.sh`** | Проверяет каталог игры (`Content/`, `Stardew Valley.dll`, `MonoGame.Framework.dll`), копирует Content/сборки/моды/overlay в рабочий каталог вне репозитория. | `prepare.json`, подготовленные `game/`, `mods/`, `overlay/` |
| **`stage_patch.sh`** | Запускает офлайн IL-проходы `GamePatcher` для `Stardew Valley.dll` (+ опционально `Newtonsoft.Json.dll`), при необходимости подставляет совместимую DLL MonoGame 3.8.6.1 и `ContentReaders.dll` (`--content-readers`), запускает Harmony-`Patcher` для модов, если есть DLL модов, и генерирует P/Invoke-заглушки (`NativeStubs`). Среди проходов — заглушки настольных сервисов (`stub-sdk`, буфер обмена, завершение процессов, клавиатура, локальный мультиплеер, deep cloner, скриншоты), переключение глифов контроллера, удаление динамического кода LZ4/Newtonsoft, `register-baked-content-readers`, `add-item-should-serialize-overrides` и включаемый проход `nsp-content-root` (`--content-root [ROOT]`, по умолчанию `romfs:/Content`, записывается в `patch.json`). | `patch/game/managed/`, `game-patch-report.json`, `native-stubs/pinvoke_stubs.c`, `patch.json` |
| **`stage_bake.sh`** | На стороне хоста (при наличии модов): планирует/применяет поддерживаемые Harmony-патчи модов, генерирует и компилирует `BakedMods.dll` (каталог + API-прокси + исполняемый bootstrap), раскладывает no-JIT `StardewModdingAPI.dll` + замыкание, фасад `0Harmony` и DLL модов в `aot-inputs/` и по умолчанию патчит динамические делегаты `Newtonsoft.Json.dll`. `--minimal-aot-inputs` уменьшает набор рантайма. | `catalog/`, `BakedMods.dll`, `aot-inputs/`, `bake.json`, `smapi-internal/` |
| **`stage_aot.sh`** | Автоматически патчит SDK-сборку `System.Private.Xml.dll` для net9.0-libnx через `GamePatcher.Cli patch-bcl` (если не отключено), обрезает ILLink, увеличивает пулы трамплинов mono (например, `ntrampolines=65536`, `nimt-trampolines=65536`), компилирует каждый модуль через `mono-aot-cross` (`full,static,direct-icalls,direct-pinvoke`), сверяет MVID/SHA-256 trimmed↔RomFS. Поддерживает дополнительные корни модов и `--extra-library-trim`, чтобы уложиться в бюджет AOT `.text`. | AOT-объекты, `romfs/` (trimmed DLL + `icudt77l.dat`), `mono_aot_modules.h`, `aot-manifest.json` |
| **`stage_link.sh`** | Собирает нативный лаунчер (`src/native`) и статически линкует AOT-объекты, рантайм mono-nx, ICU, libnx, libmgruntime/SDL2/FAudio, NVK `libvulkan.a`, P/Invoke-заглушки, BCL-native-заглушки и линкер-скрипт таблицы методов AOT. | `StardewMAPI-nx.elf`, `StardewMAPI-nx.nro`, `.map`, `.nacp`, `link-manifest.json` |
| **`stage_package.sh`** | Собирает `sdcard/` (`switch/StardewMAPI-nx.nro`, `stardew/Content`, `mods-builtin.json`, опциональный zip; раскладка SD описана ниже). В режиме запечённых модов раскладывает `smapi-internal/`, папки модов только с данными (DLL остаются AOT-скомпилированными в RomFS) и `mods-builtin.json`, полученный из `bake.json`. Для zip-архива SD-пакета (`--zip`) по-прежнему требуется `zip` в PATH хоста. | `sdcard/`, `package-manifest.json`, опциональный `.zip` |
| **`stage_nsp.sh`** | Запускается через `stardewmapi-nx nsp` или `build --nsp` (всегда после `package`, либо через `--from-stage nsp`, либо напрямую): собирает неподписанный homebrew NSP со встроенным `Content/` в RomFS `/Content`, опциональными `smapi-internal/` и данными модов, проверяет парсером PFS0 + `hactool`, записывает `nsp-manifest.json`. Ключи монтируются только для чтения, в лог попадают только имена ключей. CLI добавляет обёртку Docker, preflight, опциональный встроенный NSP zip и отчёт об артефактах. | `StardewMAPI-nx-<version>.nsp`, `nsp-manifest.json`, опциональный `StardewMAPI-nx-<version>-nsp.zip` |

`stardewmapi-nx build` оркестрирует `prepare → patch → [bake] → aot → link → package`; с `--nsp` он добавляет стадию `nsp` с порядком 7 после `package`, а `stardewmapi-nx nsp` запускает только стадию NSP (по умолчанию в Windows/macOS обёрнутую в контейнер тулчейна, с `prod.keys`, смонтированными только для чтения). Хостовые стадии выполняются через bash (в Windows — Git for Windows/MSYS2 bash; WSL-заглушка `System32` пропускается); `aot`, `link` и `nsp` по умолчанию обёрнуты в контейнер закреплённого тулчейна в Windows/macOS. Каждая стадия пишет лог в `<workdir>/logs/<stage>.log`; запуск создаёт `<output>/build-manifest.json` (статусы стадий, длительности, аргументы, логи, SHA-256 артефактов и сводку `Nsp`, если она запрошена). `--zip` передаётся в `stage_package.sh` и для `nsp`/`build --nsp` дополнительно создаёт `<output>/StardewMAPI-nx-<version>-nsp.zip` (NSP + `nsp-manifest.json`) с помощью stdlib-writer'а `ZipFile` — внешний `zip` для NSP-архива не нужен.

### CLI (`stardewmapi-nx`)

| Команда | Назначение |
| --- | --- |
| `doctor` | Проверяет .NET, Docker/WSL, образ тулчейна, stage-скрипты, сабмодуль, NeXium, тестовые NRO, `mtp-tool`, опциональный путь к игре; проверки NSP (`nsp-files`, `nsp-toolchain`, `nsp-hacbrewpack`, `nsp-keys`, `nsp-content`, `nsp-output`, `nsp-content-root`) через `--workdir`, `--keys`, `--content-dir`, `--output`. |
| `game inspect` / `inspect` | Проверяет настольную установку игры и сканирует манифесты модов. |
| `mods inspect`, `mods validate` | Сканирует папки модов, разрешает зависимости/порядок загрузки, анализирует DLL модов. |
| `analyze` | Статический анализ Mono.Cecil с гейтами совместимости (`GateVerdict` Pass/Warn/Fail/Unknown, `ModKind`, `BakeDecision`, 13 гейтов), проверками Harmony/динамического кода/native/API-прокси/контента и рекомендациями. Отдельный `stardewmapi-nx-analyzer` (`analyze` или `scan`, `--report <path-or->`, `--format markdown/text/json`) записывает детерминированный пользовательский отчёт (`stardewmapi-nx.analyzer-report/1`). |
| `plugin list` / `plugin probe` | Просмотр встроенного плагина `Switch-Smapi` и пометка частей, работающих только в Atmosphere, как неактивных. |
| `plan` | План сборки только для чтения (разрешение зависимостей + анализ + вклад плагинов). |
| `build` | Запускает реальный офлайн-конвейер: `--game-dir`, `--mods-dir`, `--workdir`, `--output`, `--overlay`, `--monogame-dll`, `--content-readers`/`--no-content-readers`, `--smapi-dll`/`--smapi-dir`, `--build-harmony`, `--no-bake`, `--fresh`, `--from-stage <stage>` (prepare, patch, bake, aot, link, package или nsp), `--skip`, `--inputs-dir`, `--docker`/`--no-docker`, `--docker-image`, `--zip`, `--dry-run`, `--json`, `--content-root [ROOT]` / `--no-content-root`. С `--nsp`: `--keys`, `--content-dir`/`--no-content`, `--user-content`, `--link-dir`, `--title-id`, `--title`, `--author`, `--icon`, `--key-generation`, `--hacbrewpack`, `--hactool`, `--no-mod-data`. `--nsp` по умолчанию задаёт content-root патча `romfs:/Content`. |
| `nsp` | Запускает только стадию NSP (`scripts/stage_nsp.sh`) на существующих результатах линковки + Content; те же опции NSP плюс `--content-dir`/`--no-content`, `--zip`, `--dry-run`, `--json`. |
| `version`, `help` | Информация о версии и использовании. |

Авто-ContentReaders: когда выполняется стадия патчинга и явно не заданы `--content-readers`/`--no-content-readers`, CLI сначала запускает `stardewmapi-nx-content-readers generate … --compile` и передаёт результат в `stage_patch.sh`.

### Стек рантайма

```mermaid
flowchart TB
    NRO["NRO entry (libnx) — src/native/main.c<br/>romfsInit · AOT modules · mono_jit_exec (MONO_AOT_MODE_FULL)"]
    SAVES["switch_saves.c<br/>read-only official save import + zlib inflate"]
    NRO --> SAVES --> MONO
    MONO["mono-nx Mono runtime — static AOT, no JIT"]
    MONO --> GAME["Stardew Valley.dll (AOT, GamePatcher-patched)<br/>+ ContentReaders.dll + BCL System.Private.Xml patched"]
    MONO --> HOST["No-JIT SMAPI host (mod builds)<br/>BakedModBootstrap.Main → SwitchPlatformHost → EmbeddedEntry.Run → SCore.RunEmbedded"]
    HOST --> MODS["Baked mods (AOT): BakedMods, mod DLLs, 0Harmony facade, patched Newtonsoft"]
    GAME --> MG["MonoGame DesktopVK — libmgruntime.a + patched SDL2 + FAudio"]
    MG --> NVK["Mesa NVK — static libvulkan.a, VK_NN_vi_surface"]
    NVK --> GPU["Tegra X1 GPU via Horizon OS"]
    GAME --> SD["sdmc: storage — Content, saves, logs, mods"]
    HOST --> SD
```

- **Лаунчер (`src/native/`)**: точка входа NRO на libnx. Создаёт каталоги на SD, задаёт POSIX-корневые `HOME`/`XDG_*`/`TMPDIR`, инициализирует RomFS и mono-nx (`aot_config.ini`, ICU, небуферизованный `sdmc:/stardew/logs/launcher.log`, разделение ограниченной кучи в `shared/heap.c`), регистрирует AOT-модули (CoreLib первым), опционально зеркалирует `romfs:/Content/ContentHashes.json` и задаёт `STARDEWMAPI_NX_CONTENT_ROOT` для NSP-сборок, выполняет импорт сохранений только для чтения, открывает настроенную входную сборку (`/Stardew Valley.dll` или `/BakedMods.dll` для запечённых модов) в режиме `MONO_AOT_MODE_FULL`, а затем корректно выходит в hbmenu.
- **Нативные патчи рантайма (`native/mgruntime/patches/`)**:

  | Патч | Назначение |
  | --- | --- |
  | `sdl2-vulkan.patch` | Драйвер SDL2 для Switch: поддержка окна Vulkan WSI, фиксированный виртуальный дисплей 1920×1080, хук `SetWindowResizable`, отсутствие сброса на 1280×720 при отстыковке. |
  | `sdl2-audio.patch` | Период аудиоустройства в 1024 кадра, SDL-микшер на ядре 2, изменение аудиопараметров с ограниченным ожиданием. |
  | `monogame-switch.patch` | Адаптация MonoGame DesktopVK Native/SDL для Switch (dlshim `"mgruntime"`, маппинг контроллера Switch, `SDL_GetDesktopDisplayMode` как `CurrentDisplayMode`). |
  | `monogame-buffer-sync.patch` | VMA flush для некогерентных буферов CPU→GPU и безопасный discard буферов «в полёте» (исправляет рваные/мерцающие спрайты на NVK). |
  | `monogame-vma-errors.patch` | Проверки/диагностика ошибок VMA, очистка staging, меньше утечек памяти. |
  | `monogame-faudio-xact.patch` | Заполняет `FAudioBuffer` в `MGA_Buffer_InitializeXact` (музыка/SFX XACT), корректная длительность ADPCM, диагностика `mg-audio:`. |

- **Managed-совместимость MonoGame (`native/monogame-compat/`)**: собирает `MonoGame.Framework.dll` на базе MonoGame 3.8.6.1 с устаревшей поверхностью API 3.8.0.1641, на которую ссылается Stardew 1.6.15 (96 типов / 454 члена), плюс исправление дисплея в `patches/monogame-stardew-compat.patch`.
- **No-JIT SMAPI (`external/Switch-Smapi`, встроенный плагин)**: форк SMAPI 4.5.2 с режимом сборки `SMAPI_NO_JIT`, `IPlatformHost`/`IBakedModCatalog`/`EmbeddedEntry.Run`, `HarmonyPlanRegistry` и AOT-безопасным stub-фасадом `0Harmony`. Хостовый адаптер (`src/StardewMAPI.Nx.Host`) реализует POSIX-корневые пути на SD и оставляет опциональные хуки геймпада/вибрации незаданными. Atmosphere `exefs/subsdk9`, патчинг `main.npdm`, генерация IPS и загрузочный SD-логгер здесь неактивны.
- **Офлайн-конвейер модов**: гейты совместимости анализатора + отчёт (fail/warn/pass по каждому гейту, решения о запекании) → `Patcher` (атрибутные prefix/postfix/finalizer, `__state`, ref/out-аргументы, `__instance`/`__result`/`__N`/`___field`; транспайлеры, динамические вызовы `Harmony.Patch`, instance-патчи и цели с EH не поддерживаются) → каталог/прокси/bootstrap `Baking` → фасад `0Harmony` + `HarmonyPlanRegistry` + патченый `Newtonsoft.Json` → AOT. `ContentReaders` отображает все 333 строки XNB-reader'ов (323 регистрации + 10 предрегистрированных) и декодирует шрифтовые атласы DXT1/3/5. Анализатор теперь блокирует NPCMapLocations 3.5.2 по `MOD_CONTENT_PNG_UNSUPPORTED`, пока не добавлена managed-загрузка PNG/TMX-контента модов; у транспайлеров/динамического Harmony есть дизайн (`docs/research/transpiler-harmony.md`), но реализации пока нет.
- **Инструменты XNB/контента (`StardewMAPI.Nx.Xnb`, `StardewMAPI.Nx.SwitchAssets`)**: парсер XNB v5 (LZX/LZ4), аудит reader'ов/эффектов, diff Content PC-vs-Switch и планировщик опционального overlay.

### Раскладка SD-карты и сохранений

Managed-пути POSIX-корневые и находятся под `/stardew/...`; после загрузки сборок из RomFS лаунчер меняет текущий каталог на `sdmc:/stardew`, поэтому они разрешаются на SD-карте:

```text
sd root (sdmc:)
├── switch/
│   ├── StardewMAPI-nx.nro          # packaged layout (stage_package.sh: sdcard/switch/StardewMAPI-nx.nro)
│   └── StardewMAPI-nx/
│       ├── StardewMAPI-nx.nro      # NRO deployment path used in hardware tests
│       └── saves-import/           # optional fallback folder for official saves (e.g. DBI/JKSV backups)
└── stardew/
    ├── Content/                    # game Content (NRO/SD mode; NSP mode also mirrors ContentHashes.json here)
    ├── Mods/<folder>/              # mod data files (manifest, assets, i18n); DLLs are AOT-compiled
    ├── smapi-internal/             # SMAPI config/metadata/blacklist/i18n for baked-mod builds
    ├── logs/launcher.log           # launcher/runtime log (hardware config)
    ├── official-save-data/         # read-only mirror of the official title's save data
    └── home/
        ├── .config/StardewValley/
        │   ├── Saves/              # game saves: <farm>_<id>/{SaveGameInfo, <farm>_<id>}
        │   └── startup_preferences
        └── .local/share/StardewValley/ErrorLogs/
```

**Импорт официальных сохранений Switch.** До запуска Mono `src/native/switch_saves.c` перечисляет пользовательские данные сохранений Stardew на консоли (`0100E65002BB8000` Global, `01009DF004CBC000` Japan), открывает их только для чтения, зеркалирует в `sdmc:/stardew/official-save-data/` и импортирует папки, содержащие `SaveGameInfo`. Основной файл сохранения официальной Switch-версии 1.6.15.13 сжат zlib (`78 9C`); импортёр распознаёт zlib RFC 1950, потоково считывает его в буфер с лимитом 64 MiB, продвигает только прошедший проверку XML (`SaveGameInfo` + основное сохранение) и при любой ошибке распаковки/формата откатывается на сырую копию. Существующие сохранения сохраняются (побеждает первый импорт); данные сохранений консоли никогда не записываются, а экспорт обратно на консоль не реализован.

**Работы по content-root для NSP.** Цепочка content-root влита (`e1c66f2`, подключение в CLI `c6e1423`): проход `nsp-content-root` в GamePatcher переписывает `GameRunner..ctor`, чтобы выбирать корень контента из `STARDEWMAPI_NX_CONTENT_ROOT` (иначе `Content`), и заставляет `LocalizedContentManager.GetContentRoot()` возвращать `/stardew/Content`; `stage_patch.sh --content-root [ROOT]` (по умолчанию `romfs:/Content`) включает проход и записывает `contentRoot` в `patch.json`; `stage_nsp.sh` встраивает `Content/` в `romfs:/Content` и записывает `contentRoot` в `nsp-manifest.json`. `build --nsp` по умолчанию задаёт стадии патча `--content-root romfs:/Content` (переопределяется через `--content-root [ROOT]` или отключается через `--no-content-root`), а `doctor` добавляет проверку `nsp-content-root`. Лаунчер обнаруживает `romfs:/Content/ContentHashes.json`, задаёт `STARDEWMAPI_NX_CONTENT_ROOT=romfs:/Content` и зеркалирует `ContentHashes.json`, `romfs:/smapi-internal` и `romfs:/Mods` на SD (сохраняя существующие пользовательские конфиги, например `config.json`; файлы, существующие только на SD, не трогаются), а Baking теперь генерирует пути `/stardew/Mods/<folder>`. Пути SMAPI-хоста POSIX-корневые и проверяют RomFS на наличие Content. Остаётся: перелинковать NSP с этим проходом, выполнить реальную сборку NSP из CLI внутри контейнера без Content на SD и установить/запустить через DBI на железе.

---

<a id="layout"></a>

## Структура репозитория

```text
StardewMAPI-nx/
├── README.md · README.ru.md · README.uk.md · README.zh.md
├── LICENSE · THIRD_PARTY_NOTICES.md · global.json · StardewMAPI-nx.sln
├── src/
│   ├── StardewMAPI.Nx.Cli/              # `stardewmapi-nx` CLI + real build orchestrator
│   ├── StardewMAPI.Nx.Core/             # game discovery/validation, mod graph, manifest parsing
│   ├── StardewMAPI.Nx.Analyzer/ (+ .Cli) # Cecil static analysis, compatibility gates + report
│   ├── StardewMAPI.Nx.Patcher/ (+ .Cli)  # offline Harmony scanner/plan/IL applier
│   ├── StardewMAPI.Nx.GamePatcher/ (+ .Cli) # game/Newtonsoft IL passes + BCL patch-bcl
│   ├── StardewMAPI.Nx.Baking/ (+ .Cli)  # BakedMods catalog, proxies integration, bootstrap, host sources
│   ├── StardewMAPI.Nx.Proxies/ (+ .Cli) # GetApi<T> scanner + reflection proxy generator
│   ├── StardewMAPI.Nx.ContentReaders/ (+ .Cli) # XNB reader activation + DXT decoders (ContentReaders.dll)
│   ├── StardewMAPI.Nx.Xnb/ (+ .Cli)     # XNB v5/LZX/LZ4 parser, content/effect audit
│   ├── StardewMAPI.Nx.NativeStubs/ (+ .Cli) # P/Invoke scanner + C stub generator
│   ├── StardewMAPI.Nx.Packaging/        # SD payload / NRO packaging helpers
│   ├── StardewMAPI.Nx.SwitchAssets/ (+ .Cli) # PC-vs-Switch Content diff + overlay planning
│   ├── StardewMAPI.Nx.Gui/              # WPF single-entry builder app (StardewMAPI.nx.Builder, Windows)
│   ├── StardewMAPI.Nx.Gui.Core/         # testable GUI logic: preflight, args, log/stage parsing, settings
│   ├── StardewMAPI.Nx.Plugins.Abstractions/ · StardewMAPI.Nx.Plugins.SwitchSmapi/ # plugin host + adapter
│   ├── StardewMAPI.Nx.Host/             # Switch AOT platform host (not in .sln; needs real no-JIT SMAPI)
│   └── native/                          # native launcher: main.c, switch_saves.c, Makefile, aot_config.ini, shared/, stubs/
├── tests/                               # 13 xUnit test projects (+ fixtures/StubSmapi, no game files)
├── scripts/                             # stage_{prepare,patch,bake,aot,link,package,nsp}.sh, build_hacbrewpack.sh,
│                                        # common.sh, aot-trim/, docker/Containerfile.toolchain, nsp/
├── native/                              # mgruntime (DesktopVK+SDL2+FAudio), monogame-compat, smoke, vk-smoke, hello, xml-probe
├── external/Switch-Smapi/               # git submodule — SMAPI 4.5.2 no-JIT fork + 0Harmony facade (pinned c3eaa12)
├── tools/                               # stardewmapi-nx.{sh,ps1} wrappers, mtp-tool (Windows Switch MTP helper)
├── docs/
│   ├── ARCHITECTURE.md                  # architecture and component responsibilities
│   ├── research/                        # research notes and evidence (indexed in README Documentation)
│   ├── plans/2026-12-19-initial-plan.md # implementation checklist and bring-up log
│   └── superpowers/specs/               # design specification
└── .github/workflows/ci.yml             # Linux build/test, script syntax and --help smoke, submodule check
```

| Путь | Содержимое |
| --- | --- |
| `src/` | Хостовые библиотеки и CLI .NET 11: `Cli`, `Core`, `Analyzer`, `Patcher`, `GamePatcher`, `Baking`, `Proxies`, `ContentReaders`, `Xnb`, `NativeStubs`, `Packaging`, `SwitchAssets`, `Plugins.*`, `Host`, `Gui` / `Gui.Core` (WPF-сборщик + тестируемое ядро), а также `src/native/` (лаунчер для Switch). |
| `tests/` | 13 тестовых проектов xUnit для библиотек/CLI, GUI Core, сгенерированного кода и проб рантайма, и фикстуры (без файлов игры). |
| `scripts/` | Канонические stage-скрипты (`stage_prepare`, `stage_patch`, `stage_bake`, `stage_aot`, `stage_link`, `stage_package`, `stage_nsp`), `common.sh`, `build_hacbrewpack.sh`, `aot-trim/`, `docker/Containerfile.toolchain`, `nsp/`. |
| `native/` | Нативные компоненты bring-up рантайма: `mgruntime` (DesktopVK + патченый SDL2 + FAudio), `monogame-compat`, `hello`, `smoke`, `vk-smoke`, `xml-probe`. |
| `external/` | Git-сабмодуль `Switch-Smapi` (no-JIT форк SMAPI 4.5.2 + фасад `0Harmony`, закреплён `c3eaa12`). |
| `tools/` | Обёртки запуска CLI (`stardewmapi-nx.sh`/`.ps1`) и `mtp-tool` (хелпер копирования/удаления по MTP для Switch в Windows). |
| `docs/` | `ARCHITECTURE.md`, заметки и доказательства в `research/`, чек-лист/журнал bring-up в `plans/`, дизайн-спецификация в `superpowers/specs/`. |

---

<a id="requirements"></a>

## Требования

**Эталонное железо:** Nintendo Switch V2 (Mariko), прошивка HOS 23.6.0, CFW UltraNX 3.1 R4 (на базе Atmosphere 1.12.3), портативный режим 1280×720; Stardew Valley 1.6.15.13 (Global `0100E65002BB8000` / Japan `01009DF004CBC000`). В разработке и тестировании также используется эмулятор **NeXium** под Windows с собственными дампами пользователя.

| Требование | Подробности |
| --- | --- |
| **.NET 11 SDK** | `11.0.101` согласно `global.json` (`rollForward: latestFeature`). Используется для CLI, библиотек, тестов и хостовых CLI. .NET 9 SDK (`9.0.102`) есть только внутри образа тулчейна для ILLink из mono-nx. |
| **Windows GUI (опционально)** | WPF-сборщик `StardewMAPI.nx.Builder` нацелен на `net11.0-windows` и требует Windows + .NET 11 SDK; CLI и тулчейн работают в Windows и Linux. |
| **Git + сабмодуль** | Клонируйте с `--recurse-submodules` или выполните `git submodule update --init --recursive` внутри `external/Switch-Smapi`. |
| **Bash на хосте** | Хостовые стадии (`prepare`, `patch`, `bake`, `package`) — это bash-скрипты. В Windows используйте Git for Windows/MSYS2 (CLI пропускает WSL-заглушку `System32`) или задайте `STARDEWMAPI_NX_BASH`. Для `stage_bake.sh` / запечённого `mods-builtin.json` нужен Python 3. |
| **Тулчейн в Docker** | Docker Desktop/Engine с контейнерами `linux/amd64`. Соберите `stardewmapi-nx-toolchain:20260219-rel3` из `scripts/docker/Containerfile.toolchain`: devkitA64 20260219 + тулчейн devkitPro, .NET SDK 11.0.101 + 9.0.102, закреплённый по SHA-256 mono-nx SDK `rel-3`, hacbrewpack v3.05. Используется для `aot`, `link`, `nsp` (и опционально `bake`). |
| **Своя игра и свои моды** | Легально полученная настольная установка Stardew Valley `1.6.15.x` (`Stardew Valley.dll`, `MonoGame.Framework.dll`, `Content/`) и моды, которые вы хотите запечь. Проверок DRM/лицензий нет. |
| **Входные данные для линковки (developer bring-up)** | Раскладка `--inputs-dir`: `mgruntime/{libmgruntime.a,libSDL2.a,libFAudio.a,include/}` (собирается `native/mgruntime/build.sh`), `turbo/{lib/libvulkan.a,stubs/switch_elf_stubs.c}` (Mesa NVK Switch WSI из turbo-switch-vulkan v2.0) и `vulkan-headers/`. Эти собранные артефакты локальные и не коммитятся. |
| **`prod.keys` (только NSP)** | Предоставленные пользователем консольные `prod.keys` Switch (монтирование только для чтения) вне репозитория; проверяются/логируются только имена ключей. Никогда не коммитятся, не копируются и не печатаются. |
| **Опциональное железо / эмулятор** | Switch с CFW (title takeover в hbmenu, DBI для установки NSP) для проверки на железе; NeXium 0.1.0 под Windows для быстрого NRO-цикла разработки (без ключей/прошивки). `tools/mtp-tool` (Windows) копирует/удаляет файлы через MTP-устройство Switch без участия пользователя. |

---

<a id="building"></a>

## Сборка и запуск

> **Экспериментально.** Хостовые инструменты, WPF GUI и путь vanilla NRO работают, но порт всё ещё ранняя предварительная версия: вы собираете хостовые CLI/библиотеки, собираете образ тулчейна, предоставляете локальные входные данные для линковки и запускаете Docker в Windows/macOS. Ожидаемые исправления (загрузка сохранений, Fullscreen HD + 720p по умолчанию, вибрация, managed-загрузка PNG/TMX-контента модов, NSP content-root) остаются.

### 1. Сборка хоста и тесты

```bash
git clone --recurse-submodules https://github.com/DreadLord025/StardewMAPI-nx.git
cd StardewMAPI-nx
git submodule update --init --recursive

dotnet build StardewMAPI-nx.sln --configuration Release
dotnet test StardewMAPI-nx.sln --configuration Release --no-build

# Probe your machine, game install and tools
dotnet run --project src/StardewMAPI.Nx.Cli -- doctor
dotnet run --project src/StardewMAPI.Nx.Cli -- game inspect \
  --path "C:\Program Files (x86)\Steam\steamapps\common\Stardew Valley"
```

`src/StardewMAPI.Nx.Host` намеренно исключён из решения; собирайте его явно, только когда есть настоящая no-JIT `StardewModdingAPI.dll`:

```bash
dotnet build src/StardewMAPI.Nx.Host/StardewMAPI.Nx.Host.csproj -c Release
```

Решение теперь включает WPF-приложение `StardewMAPI.Nx.Gui` (только Windows) и `StardewMAPI.Nx.Gui.Core` (+ его 81 тест). На не-Windows хостах собирайте/тестируйте проект GUI Core явно, если WPF-приложение там не восстанавливается/не собирается.

### 2. Сборка и запуск WPF GUI (Windows; опционально)

`StardewMAPI.nx.Builder` — одноконное .NET 11 WPF-приложение (`src/StardewMAPI.Nx.Gui`, только встроенный WPF, без пакетов NuGet) поверх `src/StardewMAPI.Nx.Gui.Core`. Сначала соберите решение/CLI, чтобы существовали DLL CLI и вспомогательные CLI-инструменты:

```powershell
dotnet build src\StardewMAPI.Nx.Gui\StardewMAPI.Nx.Gui.csproj -c Release --nologo
dotnet test tests\StardewMAPI.Nx.Gui.Core.Tests -c Release --nologo
.\src\StardewMAPI.Nx.Gui\bin\Release\net11.0-windows\StardewMAPI.nx.Builder.exe
```

Что оно делает:

- **Форма/опции:** папка игры, опциональная папка модов, путь к `prod.keys` (содержимое проверяется только на наличие обязательных имён ключей; никогда не отображается, не логируется, не копируется и не сохраняется), папки вывода и работы, пакет NSP или SD/NRO, title ID/имя/автор, версия, иконка (по умолчанию `scripts/nsp/icon-256.jpg`), запекание модов, ContentReaders, `--zip`, `--fresh`, начальная стадия (`--from-stage prepare|patch|bake|aot|link|package|nsp`), минимальный AOT модов, Docker Auto/Force/Disable, расширенные переопределения `--inputs-dir`/образа/CLI DLL/репозитория.
- **Preflight («Doctor»):** 15 проверок только для чтения с OK/WARN/FAIL/SKIP и конкретными подсказками по исправлению — корень репозитория + stage-скрипты, .NET 11, DLL CLI + определение возможностей через `build --help`, поддержка NSP, поддержка content-root, Docker + закреплённый образ тулчейна, собранные вспомогательные CLI patch/bake, совместимая DLL MonoGame, DLL no-JIT SMAPI, папка игры, папка модов, `prod.keys` (только имена, вне репозитория), иконка + `npdm.json`, доступные для записи папки вывода/работы, `zip` в PATH, когда он запрошен.
- **Запуск сборки:** запускает `dotnet <stardewmapi-nx.dll> build ...` с установленной `STARDEWMAPI_NX_ROOT`, транслирует stdout/stderr вживую, разбирает строки `info: stage '<name>':` / ошибок в чипы стадий (`prepare → patch → bake → aot → link → package → nsp`), отключает кнопку Build во время выполнения, **Cancel** убивает дерево процессов, читает `<output>/build-manifest.json` при успехе и перечисляет артефакты / включает **Open output folder**.
- **Настройки:** сохраняются в `%APPDATA%\StardewMAPI-nx\gui-settings.json` (только значения формы).
- **Статус/ограничения:** WPF-приложение компилируется, а у `Gui.Core` 81 юнит-тест (headless); интерактивный запуск/прокликивание UI в этом headless-окружении не проверялись. Теперь CLI анонсирует `--content-root`/`--no-content-root` (поле content-root в GUI и дефолт для NSP работают), тогда как опции **Full** mod AOT остаются отключёнными, пока CLI не анонсирует полные входные данные AOT (текущий CLI использует минимальные входные данные AOT).

### 3. Сборка образа закреплённого тулчейна

```bash
docker build --platform linux/amd64 \
  -f scripts/docker/Containerfile.toolchain \
  -t stardewmapi-nx-toolchain:20260219-rel3 scripts/docker
```

У образа нет entrypoint; стадии вызываются как `/bin/bash /repo/scripts/stage_<name>.sh --workdir /workdir`. `hacbrewpack` собирается из закреплённых исходников v3.05 внутри образа; если используется старый образ, `bash scripts/build_hacbrewpack.sh --workdir "$WORKDIR"` соберёт его в `<workdir>/toolchain/hacbrewpack`.

### 4. Сборка vanilla- или модифицированного NRO через оркестратор CLI

Пример (bash в Windows/WSL/Linux; `$WORKDIR` находится вне репозитория):

```bash
REPO="$PWD"
WORKDIR="${XDG_CACHE_HOME:-$HOME/.cache}/stardewmapi-nx"
VERSION="0.1.0-dev"

# Read-only plan first: validates tools/game/mods and prints stage commands
dotnet run --project src/StardewMAPI.Nx.Cli -- build \
  --game-dir "/path/to/Stardew Valley" \
  --mods-dir "/path/to/Mods" \
  --inputs-dir "$WORKDIR/link-inputs" \
  --workdir "$WORKDIR" \
  --output "$WORKDIR/out" \
  --version "$VERSION" \
  --dry-run

# Real run: prepare -> patch -> [bake] -> aot -> link -> package
dotnet run --project src/StardewMAPI.Nx.Cli -- build \
  --game-dir "/path/to/Stardew Valley" \
  --mods-dir "/path/to/Mods" \
  --inputs-dir "$WORKDIR/link-inputs" \
  --workdir "$WORKDIR" \
  --output "$WORKDIR/out" \
  --version "$VERSION" \
  --zip
```

Ключевые моменты:

- Собранные вспомогательные CLI автоматически находятся в `src/*/Cli/bin/{Release,Debug}/` (сначала соберите решение). Совместимая DLL MonoGame по умолчанию берётся из `native/monogame-compat/out/MonoGame.Framework.dll` (если её нет, выполните `native/monogame-compat/build.sh`); `ContentReaders.dll` генерируется автоматически, если не передан `--content-readers` или `--no-content-readers`.
- В Windows/macOS `aot`, `link` и `nsp` выполняются в Docker (`--docker-image stardewmapi-nx-toolchain:20260219-rel3`); в Linux — на хосте, если тулчейн установлен (переопределяется `--docker`/`--no-docker`). `stage_aot.sh` автоматически применяет BCL-исправление `patch-bcl` (`--bcl-patch`/`--no-bcl-patch` в скрипте; `bclPatch` в `aot-manifest.json`).
- `stage_bake.sh` требует no-JIT `StardewModdingAPI.dll` (собирается из `external/Switch-Smapi` с `-p:SMAPI_NO_JIT=true`; `--build-harmony` собирает фасад `0Harmony`) и включается автоматически при указании `--mods-dir`.
- Результаты: NRO в `<workdir>/build/link/StardewMAPI-nx.nro`, SD-payload в `<output>/sdcard/`, `build-manifest.json`/`package-manifest.json` в `<output>`, логи стадий в `<workdir>/logs/`. Добавьте `--nsp --keys <prod.keys>`, чтобы запустить `stage_nsp.sh` как стадию 7 после `package` (см. ниже).
- Для ручного запуска по стадиям, точных опций и переменных окружения см. [`scripts/README.md`](scripts/README.md) и [`docs/research/cli-build-pipeline.md`](docs/research/cli-build-pipeline.md) (включая §6 про NSP CLI).

### 5. Сборка неподписанного homebrew NSP (экспериментально)

`stardewmapi-nx nsp` упаковывает слинкованные результаты (`<workdir>/build/link`: `StardewMAPI-nx.elf`, `romfs/`, `StardewMAPI.nx.nacp`) и `Content/` через `scripts/stage_nsp.sh`. `build --nsp` добавляет ту же стадию после `package`; `--from-stage nsp` запускает только стадию NSP на существующем рабочем каталоге.

```bash
# Full build + NSP in one command (add --zip for SD and NSP zips)
dotnet run --project src/StardewMAPI.Nx.Cli -- build \
  --game-dir "/path/to/Stardew Valley" \
  --workdir "$WORKDIR" --output "$WORKDIR/out" --version "$VERSION" \
  --nsp --keys "/path/to/prod.keys" --zip

# NSP only, from an existing link stage; --dry-run prints the Docker-wrapped command
dotnet run --project src/StardewMAPI.Nx.Cli -- nsp \
  --workdir "$WORKDIR" --output "$WORKDIR/out" --keys "/path/to/prod.keys" \
  --version "$VERSION" --zip

# Structure-only smoke NSP (no game Content; --no-content)
dotnet run --project src/StardewMAPI.Nx.Cli -- nsp \
  --workdir "$WORKDIR" --output "$WORKDIR/out" --keys "/path/to/prod.keys" \
  --no-content --dry-run --json -
```

- **Результаты:** `<output>/StardewMAPI-nx-<version>.nsp` + `nsp-manifest.json` (title id по умолчанию `0100535444570000`, иконка по умолчанию `scripts/nsp/icon-256.jpg`, Content по умолчанию `<workdir>/build/prepare/game/Content`; лог `<workdir>/logs/nsp.log`). `--zip` дополнительно записывает `<output>/StardewMAPI-nx-<version>-nsp.zip`, содержащий NSP + `nsp-manifest.json`, с помощью stdlib-writer'а `ZipFile`; для zip-архива SD-пакета (`stage_package.sh --zip`) по-прежнему нужен `zip` в PATH хоста.
- **Ключи:** `--keys` (или `STARDEWMAPI_NX_PROD_KEYS` / `STARDEWMAPI_NX_KEYS` / `~/.switch/prod.keys`) должен находиться вне репозитория; путь монтируется только для чтения (`/keys/prod.keys:ro` в Docker), содержимое никогда не читается CLI и не хранится в манифестах, проверяются/логируются только имена ключей.
- **Корень контента:** `build --nsp` по умолчанию передаёт `stage_patch.sh` флаг `--content-root romfs:/Content`, чтобы игра читала Content из RomFS NSP; переопределяется через `--content-root [ROOT]` (пользовательские корни дают предупреждение, когда встроенный Content ожидает `romfs`) или отключается через `--no-content-root` (предупреждение `[NSP_CONTENT_ROOT_DISABLED]`). `--content-root` также доступен в обычных NRO-сборках; `--content-root` и `--no-content-root` взаимоисключающи. `build-manifest.json` записывает `ContentRoot`; `plan --nsp` записывает значение по умолчанию.
- **Проверки NSP в doctor:** `stardewmapi-nx doctor --workdir "$WORKDIR" --keys "/path/to/prod.keys" [--content-dir <dir>] [--output <dir>]` сообщает о `nsp-files`, `nsp-toolchain`, `nsp-hacbrewpack`, `nsp-keys`, `nsp-content`, `nsp-output` и `nsp-content-root` (читает `<workdir>/build/patch/patch.json`: OK, когда `contentRoot.mode=romfs`, иначе WARN; только чтение, OK/WARN/SKIP, никогда не фатально).
- **Docker:** в Windows/macOS `nsp` по умолчанию оборачивает `stage_nsp.sh` в `stardewmapi-nx-toolchain:20260219-rel3` (`--no-docker` для хоста). Образ, собранный из `Containerfile.toolchain`, включает hacbrewpack v3.05; со старым образом один раз выполните `bash scripts/build_hacbrewpack.sh --workdir "$WORKDIR"`, чтобы появился `<workdir>/toolchain/hacbrewpack`.
- **Текущее ограничение:** цепочка CLI/content-root подключена (`--nsp` по умолчанию использует `--content-root romfs:/Content`; `stage_patch.sh`, манифесты `stage_nsp.sh` и зеркала лаунчера на месте), но существующий e2e NSP создан до этого прохода, и ещё не сделаны перелинкованный NSP с content-root, реальная сборка NSP из CLI внутри контейнера без Content на SD и установка/запуск через DBI на железе. Опции CLI проверены dry-run/тестами с фейковыми скриптами и проверками doctor (117 тестов CLI); сама стадия упаковки была проверена end-to-end 2026-12-20 (NSP 678 531 800 Б, hactool NPDM/IVFC GOOD). Прямое использование `docker run ... stage_nsp.sh` по-прежнему описано в [`scripts/README.md`](scripts/README.md).

### 6. Развёртывание и запуск

**NRO (текущий проверенный путь):**

1. Скопируйте SD-payload (`<output>/sdcard/` → корень SD) с помощью `tools/mtp-tool` или кардридера. Упакованная раскладка кладёт NRO в `/switch/StardewMAPI-nx.nro`, а данные — в `/stardew/...`; тестовые сборки для железа также запускались из **`/switch/StardewMAPI-nx/StardewMAPI-nx.nro`**. Держите `stardew/Content/` (3 561 файл, ~561 МБ) на SD-карте.
2. На Switch запускайте из **hbmenu в режиме title-takeover / full-memory** (удерживайте **R**, выбирая hbmenu / пункт title takeover). NRO нужен полный профиль памяти приложения; режима applet недостаточно.
3. Умеренный первый запуск: Content загружается с SD, лаунчер создаёт `/stardew/home`, выполняется импорт сохранений, и игра стартует с титульного экрана. Логи: `sdmc:/stardew/logs/launcher.log`; ошибки игры: `sdmc:/stardew/home/.local/share/StardewValley/ErrorLogs/`.
4. По завершении удалите тестовые сборки/логи с SD-карты. Для цикла разработки в NeXium перед каждой загрузкой удаляйте устаревший кэшированный `<homebrew_dir>/<name>.nro` (`<NEXIUM_DATA_ROOT>/NRO/<name>.nro` для патченого бинарника, `%APPDATA%\NeXium\NRO\<name>.nro` для стокового 0.1.0), иначе будет подставлена старая копия RomFS.

**NSP (экспериментально):**

1. На Switch с CFW откройте **DBI** и используйте его MTP-responder: `5: SD Card install` или `6: NAND install`, затем перетащите `.nsp` в окно DBI Explorer (или скопируйте его на SD-карту и установите через DBI → Browse SD Card). UltraNX 3.1 R4 поставляется с патчами подписи (`sys-patch`); для запуска неподписанного homebrew NSP нужны патчи подписи. Не устанавливайте на консоль без CFW.
2. Установленный title запускается из главного меню как полноценное Application. Когда появится проход content-root, проверьте в `launcher.log` строку о Content из RomFS; сохранения/логи остаются на SD в `/stardew/home/...` и `/stardew/logs/`.

**Короткие примеры CLI:**

```bash
# Read-only inspection
stardewmapi-nx doctor --game "<path-to-Stardew-Valley>"
stardewmapi-nx game inspect --path "<path-to-Stardew-Valley>" --mods "<path-to-Mods>" --json
stardewmapi-nx mods validate --mods "<path-to-Mods>"
stardewmapi-nx analyze --mods "<path-to-Mods>" --assembly "<mod.dll>" --json
stardewmapi-nx plugin probe switch-smapi --switch-smapi-bin "<dir-with-compat-dlls>"
stardewmapi-nx plan --game "<path-to-Stardew-Valley>" --mods "<path-to-Mods>" --renderer vulkan --json

# Standalone analyzer report (Markdown/text/JSON: stardewmapi-nx.analyzer-report/1)
dotnet run --project src/StardewMAPI.Nx.Analyzer.Cli -- analyze "<mod.dll>" --report "<out>/mod-report.md" --format markdown
```

---

<a id="legal"></a>

## Правовая информация и владение

- **В репозитории нет проприетарных материалов.** StardewMAPI-nx не включает и не распространяет файлы/ресурсы игры Stardew Valley, бинарники модов, Nintendo SDK, Sickhead BRUTE, NVN, консольные ключи (`prod.keys`/`title.keys`), прошивку или дампы игры/NSP. `.gitignore` блокирует дампы, ключи, NSP, NRO и результаты сборки.
- **Только предоставленные пользователем входные данные.** Вы должны предоставить собственную легально полученную настольную копию Stardew Valley 1.6.15.x, собственные моды, любой overlay ресурсов Switch из собственного дампа и — для упаковки NSP — собственные `prod.keys` (хранятся вне репозитория и монтируются только для чтения). Инструмент не выполняет проверок DRM или лицензий.
- **Личное использование.** Собранные NRO/NSP содержат контент вашей игры и остаются вашей ответственностью; не распространяйте их. Проект предназначен для законного личного использования с принадлежащей вам игрой.
- **Для NSP требуется homebrew-окружение.** Неподписанные NSP запускаются только на консоли с CFW/homebrew (проверенная база: UltraNX 3.1 R4 с патчами подписи); `prod.keys` используются только для сборки/проверки контейнера NSP и никогда не копируются и не печатаются.
- **Лицензии.** Оригинальный код и документация распространяются по MIT (см. [`LICENSE`](LICENSE)). Сторонние компоненты сохраняют свои лицензии: вендоренный снимок upstream SMAPI в сабмодуле — LGPL-3.0, `0Harmony`/Harmony — MIT, хелперы mono-nx — MIT, inih — BSD-3-Clause, hacbrewpack — GPL-2.0, остальные перечислены в [`THIRD_PARTY_NOTICES.md`](THIRD_PARTY_NOTICES.md). Это не юридическая консультация.
- **Без модификации официальной игры.** Проект собирает отдельный homebrew-исполняемый файл из настольной игры; он не изменяет официальную игру для Switch, не внедряется в неё и не загружает в неё моды.

---

<a id="roadmap"></a>

## Дорожная карта и известные ограничения

**В работе / далее:**

1. **Загрузка сохранений** — сейчас загрузка сохранений не работает ни для одного сохранения на едином NRO (подтверждено на железе). Найдите и исправьте оставшийся сбой пути загрузки через рефлексию `XmlSerializer`/`SaveGame`, затем проверьте на железе цепочку новая игра → сохранение → выход → загрузка → повторное сохранение, включая полный граф `Farmer`/`GameLocation`. Также: вывод сохранений, сжатых zlib, и ускорение сохранения.
2. **Проверка дисплея v2 на железе** — Design C (`577949c`) влит и проверен в NeXium (матрица из 4 комбинаций: Windowed/Borderless/Fullscreen HD/Fullscreen Full HD на 60 Гц, 0 ошибок; `mg-smoke2` PASS): фиксированная логическая раскладка 1920×1080, **физический вывод по умолчанию 720p**, Fullscreen+HD исправлен, Full HD выбирается через `MGG_GraphicsDevice_SetOutputResolution` + совместимые `SwitchDisplay`/`DisplayModeCollection`; пересоберите библиотеки `native/mgruntime` и DLL `native/monogame-compat` и перелинкуйте. Остаётся: визуальный тест на железе для всех четырёх режимов, живое переключение вывода 1280↔1920, автоисправление `startup_preferences` и масштабирование VI в доке/портативном режиме.
3. **Вибрация** — реализуйте мост вибрации Switch HID/SDL (и хук SMAPI-хоста); сейчас вибрация не работает. Проверьте поведение ввода/вибрации Joy-Con.
4. **Изображения/ресурсы контента модов (блокер для NPCMapLocations)** — реализуйте managed-загрузку PNG/TMX-контента модов (шим SkiaSharp или перенаправление GamePatcher на managed-декодер / путь текстур MonoGame) и обновите гейт Анализатора/ContentReaders. Сейчас Анализатор помечает NPCMapLocations 3.5.2 как **Fail/Blocked** по `MOD_CONTENT_PNG_UNSUPPORTED` (`IModContentHelper.Load<Texture2D>("assets/buildings.png")` → `ModContentManager.LoadRawImageData` → SkiaSharp/`libSkiaSharp`, чьи 901 P/Invoke заглушены; managed PNG-декодера пока нет); его 2 запроса `GetApi<T>` разрешены.
5. **Моды на устройстве** — 82-модульный extras NRO загружается в NeXium, но загрузка/работа модов на железе не проверена (пути SMAPI-хоста, `smapi-internal`, данные модов на SD, вход `BakedMods.dll`). После блокера загрузки PNG/TMX проверьте NPCMapLocations 3.5.2 на устройстве, затем мод, использующий Harmony. Бюджет линковки напряжённый (запас CALL26 1,31 МиБ, на 0,19 МиБ ниже лимита загрузчика NeXium в 256 МиБ для 82-модульного NRO), поэтому большему числу модов потребуется обрезка или работа с бюджетом.
6. **Транспайлеры / динамический Harmony / EH-цели** — дизайн готов в [`docs/research/transpiler-harmony.md`](docs/research/transpiler-harmony.md): офлайн-хостовый транспайлер времени сборки с настоящим Harmony 2.3.3 (изолированный ALC, захват `CodeInstruction`/`ILGenerator` обратно в Cecil IL), линковая поверхность фасада, EH-осознанный инжектор и статический оценщик сайтов для динамических вызовов `Harmony.Patch`/`PatchProcessor`, плюс исправления выявленных багов plan-контракта (scan-only план, встраиваемый `stage_bake`, ID владельцев, вложенные типы `/` vs `+`; 9,9% методов игры имеют EH). Этапы реализации M0–M5 ожидаются; текущий Patcher остаётся только атрибутным prefix/postfix/finalizer.
7. **NSP end-to-end** — `nsp`, `build --nsp`, `--from-stage nsp`, проверки NSP в doctor, встроенный NSP `--zip`, проход `nsp-content-root` в GamePatcher, `stage_patch.sh --content-root [ROOT]`, зеркалирование лаунчером `romfs:/Content/ContentHashes.json`/`smapi-internal`/`Mods`, выравнивание на `/stardew/Mods` и подключение content-root в CLI (`build --nsp` по умолчанию использует `--content-root romfs:/Content`, `--content-root`/`--no-content-root`, проверка `nsp-content-root` в doctor) уже влиты. Остаётся: перелинковать NSP с этим проходом, выполнить реальную сборку NSP из CLI внутри контейнера без Content на SD, затем установка через DBI + запуск из главного меню на железе. Опционально `.nsz`.
8. **Полировка GUI** — WPF-сборщик (`StardewMAPI.nx.Builder`) и Core уже в `main`; проверьте интерактивный UI на рабочем столе Windows, опционально подставляйте `ContentRoot` = `romfs:/Content` для вывода NSP / добавьте переключатель `--no-content-root` и включите опции **Full** mod AOT, когда CLI их анонсирует.
9. **Оставшееся укрепление рантайма** — аудит делегатов/рефлексии завершён ([`docs/research/aot-delegate-sites.md`](docs/research/aot-delegate-sites.md)): исправления IL игры/BCL не требуется для пяти реестров делегатов (`TokenParser`, `GameStateQuery`, `Event`, `ItemQueryResolver`, `TriggerActionManager`), `StaticDelegateBuilder` или BmFont; остаточные риски — обрезанные члены `TMXTile` на пути модов (TMX-моды), латентный generic-метод `GeneratedApiProxyRuntime.InvokeMethod`, экзотические generic-типы Newtonsoft, generic-типы `NetRefTypes` только для сетевого кода/мультиплеера и 23 пропущенных generic-обёртки. Оставшаяся работа: **системная экранная клавиатура** (ввод текста в игре работает); визуальная проверка в NeXium ограничена (NVK compute texture upload там не поддерживается), поэтому проверки графики/FPS требуют железа; проверки масштабирования VI в доке; контрольная точка релиза/артефакты, пересборка Containerfile и финальный проход по документации после ожидаемых исправлений.

**Известные ограничения по дизайну:**

- Нет JIT/интерпретатора: моды, полагающиеся на `Reflection.Emit`, динамические Harmony-патчи, неподдерживаемые настольные API или нативные настольные библиотеки, помечаются/отклоняются; изменение модов требует пересборки.
- Поддерживается только тщательно отобранное подмножество паттернов SMAPI/Harmony: статические атрибутные prefix/postfix/finalizer через `Patcher` (транспайлеры, динамический `Harmony.Patch` и instance/EH-цели спроектированы или отсечены гейтами, но не реализованы). NPCMapLocations 3.5.2 (чистый SMAPI, без Harmony) — первый реальный испытуемый мод, и сейчас он отсечён как Blocked из-за загрузки PNG-контента модов.
- Гейты анализатора — статические IL-эвристики (без анализа потока данных/обнаружения рефлексии); прошедший мод всё ещё может упасть позже на запекании/компиляции/в рантайме, а код выхода CLI анализатора остаётся 0 при Fail/Warn — смотрите отчёт/вердикт.
- WPF GUI работает только в Windows и сейчас проверен только компиляцией в headless-режиме (без автоматизации интерактивного UI); `--content-root` поддерживается CLI (опционально; `--nsp` по умолчанию использует `romfs:/Content`), тогда как входные данные Full mod AOT остаются отключёнными, пока не появятся флаги CLI.
- Файлы NSP содержат игровой контент, собранный из копии пользователя, и не являются релизными артефактами; проход content-root и подключение в CLI существуют, но e2e NSP всё ещё требует перелинковки с этим проходом и теста установки/запуска на железе.
- Аудит делегатов/рефлексии AOT не находит необходимости в исправлениях для пути одиночной игры по умолчанию; остаточные риски на пути модов (обрезанные члены модели `TMXTile` для TMX-модов, вызовы generic API-прокси, экзотические generic-типы Newtonsoft) и generic-типы сетевого кода мультиплеера остаются задокументированными рисками.
- Официальная сборка для Switch использует sgen XML-сериализаторы; наш порт идёт по пути рефлексионного сериализатора и поэтому нуждается в исправлении BCL `System.Private.Xml.dll` для полной поддержки сохранения/загрузки.

---

<a id="docs"></a>

## Документация

**Документация проекта**

- [Архитектура](docs/ARCHITECTURE.md) — компоненты, конвейер, стек рантайма, ограничения.
- [Первоначальный план и журнал bring-up](docs/plans/2026-12-19-initial-plan.md) — чек-лист по фазам и последние проверенные результаты на железе.
- [Системный дизайн](docs/superpowers/specs/2026-12-19-stardewmapi-nx-design.md) — цели, не-цели, ограничения.
- [Уведомления о сторонних компонентах](THIRD_PARTY_NOTICES.md) — лицензии и ссылки на upstream.
- [README скриптов сборки](scripts/README.md) — каждый stage-скрипт, опции, манифесты и коды выхода.
- [README WPF GUI](src/StardewMAPI.Nx.Gui/README.md) — форма `StardewMAPI.nx.Builder`, проверки preflight, запуск сборки и настройки.
- [README нативного лаунчера](src/native/README.md) · [README mgruntime](native/mgruntime/README.md) · [README monogame-compat](native/monogame-compat/README.md) · [README mtp-tool](tools/mtp-tool/README.md)

**Заметки исследований (`docs/research/`) — ключевые документы**

- **Bring-up рантайма:** [`vanilla-nro-bringup-v5.md`](docs/research/vanilla-nro-bringup-v5.md) (цикл рендера титульного экрана, ContentReaders, шрифты DXT) · [`vanilla-nro-bringup-v4.md`](docs/research/vanilla-nro-bringup-v4.md) · [`aot-trampolines.md`](docs/research/aot-trampolines.md) · [`aot-stage-hardening.md`](docs/research/aot-stage-hardening.md) · [`stardew-aot-spike.md`](docs/research/stardew-aot-spike.md)
- **Дефекты на железе:** [`hw-defect-audio.md`](docs/research/hw-defect-audio.md) · [`hw-defect-ui-scaling.md`](docs/research/hw-defect-ui-scaling.md) · [`aot-runtime-hazards.md`](docs/research/aot-runtime-hazards.md) · [`aot-delegate-sites.md`](docs/research/aot-delegate-sites.md) (аудит делегатов/рефлексии: путь одиночной игры по умолчанию не требует исправлений; остаточные риски на пути модов — TMX/прокси)
- **Сохранения:** [`xml-save-crash.md`](docs/research/xml-save-crash.md) (NRE в writer'е + AmbiguousMatch в reader'е + BCL-патч + автоматический `patch-bcl`) · [`switch-save-compat.md`](docs/research/switch-save-compat.md) (раскладка официальных сохранений, импорт только для чтения, дополнение о zlib-распаковке) · [`xmlserializer-aot.md`](docs/research/xmlserializer-aot.md)
- **Анализатор, моды и SMAPI:** [`analyzer-gates.md`](docs/research/analyzer-gates.md) (гейты, решения о запекании, отчёт Markdown/text/JSON, NPCMapLocations Fail/Blocked из-за PNG-контента модов) · [`transpiler-harmony.md`](docs/research/transpiler-harmony.md) (дизайн офлайн-транспайлеров, динамического Harmony, EH-целей) · [`mod-bake-stage.md`](docs/research/mod-bake-stage.md) · [`baked-mod-catalog.md`](docs/research/baked-mod-catalog.md) · [`mods-link-budget.md`](docs/research/mods-link-budget.md) · [`getapi-proxies.md`](docs/research/getapi-proxies.md) · [`harmony-stub-facade.md`](docs/research/harmony-stub-facade.md) · [`smapi-nojit-implementation.md`](docs/research/smapi-nojit-implementation.md) · [`smapi-bootstrap.md`](docs/research/smapi-bootstrap.md) · [`real-mod-test-subject.md`](docs/research/real-mod-test-subject.md)
- **Патчинг и контент:** [`game-patcher-v2.md`](docs/research/game-patcher-v2.md) · [`content-readers.md`](docs/research/content-readers.md) · [`native-stubs.md`](docs/research/native-stubs.md) · [`xnb-effects-audit.md`](docs/research/xnb-effects-audit.md) · [`switch-assets-input.md`](docs/research/switch-assets-input.md)
- **Рендеринг и платформа:** [`monogame-mgruntime-build.md`](docs/research/monogame-mgruntime-build.md) · [`monogame-managed-compat.md`](docs/research/monogame-managed-compat.md) · [`monogame-smoke-ladder.md`](docs/research/monogame-smoke-ladder.md) · [`monogame-vulkan.md`](docs/research/monogame-vulkan.md) · [`vk-smoke-nro.md`](docs/research/vk-smoke-nro.md) · [`hello-aot-nro.md`](docs/research/hello-aot-nro.md) · [`native-launcher.md`](docs/research/native-launcher.md) · [`mono-nx.md`](docs/research/mono-nx.md) · [`nexium.md`](docs/research/nexium.md) · [`nexium-memory.md`](docs/research/nexium-memory.md)
- **Упаковка и конвейер:** [`nsp-packaging.md`](docs/research/nsp-packaging.md) · [`nsp-implementation.md`](docs/research/nsp-implementation.md) · [`cli-build-pipeline.md`](docs/research/cli-build-pipeline.md) (оркестратор сборки; §6 NSP CLI, `build --nsp`, проверки NSP в doctor, `--zip`) · [`toolchain-layout.md`](docs/research/toolchain-layout.md) · [`ci.md`](docs/research/ci.md)

---

<a id="license"></a>

## Лицензия

StardewMAPI-nx распространяется по **[MIT License](LICENSE)** (Copyright © 2026 DreadLord025).

Лицензия MIT распространяется **только на оригинальный код и документацию этого репозитория**. Сторонние компоненты сохраняют собственные лицензии — в частности, вендоренные исходники upstream SMAPI в сабмодуле распространяются по LGPL-3.0. Перед распространением собранных бинарников см. [`THIRD_PARTY_NOTICES.md`](THIRD_PARTY_NOTICES.md). Это не юридическая консультация.

Лицензия **не предоставляет** никаких прав на Stardew Valley, сторонние моды, ПО Nintendo, консольные ключи или дампы игр. Вы должны предоставить собственную легально полученную копию игры.

---

<a id="credits"></a>

## Благодарности и отказ от ответственности

**Особая благодарность всем оригинальным авторам:**

- **Эрику «ConcernedApe» Барону** и команде Stardew Valley — за создание Stardew Valley.
- **Pathoschild и контрибьюторам SMAPI** — за SMAPI, его тулкит, документацию и экосистему модов.
- **jackson-72811** — за оригинальный проект Switch-Smapi, с которого начался этот порт.
- **Sickhead Games** — за консольные порты MonoGame и BRUTE (официальная сборка для Switch использует BRUTE; этот проект не использует их проприетарные инструменты).
- **Команде MonoGame** — за MonoGame и бэкенд DesktopVK/Vulkan.
- **Atmosphere-NX и UltraNX (redraz)** — за экосистему CFW/homebrew, использованную для проверки на железе.
- **devkitPro, libnx, switch-tools, Mesa / NVK, SDL2 и FAudio** — за открытый homebrew-тулчейн.
- **Andreas Pardeike (pardeike) и контрибьюторам Harmony / MonoMod** — за Harmony и патчинг в рантайме.
- **exelix11 (mono-nx) и JohnUzoka (mono-nx / terrabuilder-nx)** — за доказательство, что .NET-игры могут работать в homebrew на Switch через Mono AOT.
- **StardewModders (mod-reference-assemblies)** — за публикуемые reference-сборки.
- **Разработчикам эмулятора NeXium** — за open-source эмулятор Switch, используемый в цикле разработки.
- **rlaphoenix (hacBrewPack)** и **SciresM (hactool)** — за инструменты упаковки и проверки NSP.
- Всем авторам модов, тестерам и контрибьюторам в сообществах Stardew Valley и Switch homebrew.

**Форк Switch-Smapi** в [`external/Switch-Smapi`](external/Switch-Smapi) закреплён на [`DreadLord025/Switch-Smapi`](https://github.com/DreadLord025/Switch-Smapi) (`c3eaa12`) и используется как встроенный плагин (слой совместимости SMAPI 4.5.2 без JIT, фасад `0Harmony`, семантика модов), а не как загрузчик Atmosphere.

**Отказ от ответственности:** Stardew Valley — товарный знак соответствующих правообладателей. Nintendo Switch — товарный знак Nintendo. StardewMAPI-nx **не связан, не спонсируется и не одобряется** ConcernedApe, командой SMAPI, Sickhead Games, Nintendo или devkitPro. Инструмент не содержит и не поддерживает проприетарные SDK, утёкшее ПО, файлы игры или обход лицензий. Вы должны предоставить собственную легально полученную копию игры; распространение файлов игры или пересобранных бинарников игры запрещено.
