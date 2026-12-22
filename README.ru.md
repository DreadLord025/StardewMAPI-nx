**English** | [Русский](README.ru.md) | [Українська](README.uk.md) | [中文](README.zh.md)

<div align="center">

# StardewMAPI-nx

**Офлайн-сборщик, превращающий вашу собственную настольную копию Stardew Valley 1.6.15.x и моды SMAPI в homebrew NSP/NRO для Nintendo Switch — Mono AOT, MonoGame Vulkan/NVK, mono-nx.**

[![Status](https://img.shields.io/badge/status-early%20preview-F59E0B?style=for-the-badge)](#status)
[![License](https://img.shields.io/badge/license-MIT-22C55E?style=for-the-badge)](LICENSE)
[![Host](https://img.shields.io/badge/host-Windows%20%7C%20Linux-3B82F6?style=for-the-badge)](#quick-start)
[![Target](https://img.shields.io/badge/target-Switch%20homebrew-E11D48?style=for-the-badge)](#how-it-works)
[![.NET](https://img.shields.io/badge/.NET-11-7C3AED?style=for-the-badge)](#quick-start)
[![Toolchain](https://img.shields.io/badge/toolchain-Docker%20%7C%20WSL2-0EA5E9?style=for-the-badge)](#quick-start)

</div>

StardewMAPI-nx собирает самодостаточное homebrew-приложение для Switch из вашей собственной настольной Stardew Valley и модов SMAPI, сохраняя нативную производительность игры (полный Mono AOT, без JIT и интерпретатора) и добавляя поддержку модов SMAPI. Это независимый исследовательский/homebrew-проект для личного использования: файлы игры, бинарники модов и консольные ключи не распространяются и не коммитятся, а в официальный title из eShop ничего не загружается.

---

<a id="roadmap"></a><a id="status"></a>

## Статус

### Работает / реализовано

- **Хостовый конвейер и инструменты:** CLI `stardewmapi-nx` (`prepare → patch → bake → aot → link → package`, опциональная стадия `nsp`), WPF GUI (`StardewMAPI.nx.Builder`) с проверками preflight и живым логом с цветовой раскраской по статусу.
- **NSP только с SMAPI:** встроенные `Content`, `Mods` и `smapi-internal` в RomFS, официальная иконка Switch, исправления content-root и devoptab `TitleContainer`; SMAPI 4.5.2 no-JIT, запечённые API-прокси, офлайн-план Harmony, managed PNG-декодер контента модов; пропагация ассетов при выходе в меню пропускается, если ни один мод не менял ассет.
- **Моды на железе:** `NPCMapLocations 3.5.2` загружается, а его маркеры карты и PNG-декодирование работают на реальной Switch.
- **Среда выполнения:** звук (XACT/FAudio), дисплей Design C (вывод по умолчанию 720p, Full HD выбирается), вибрация (SDL2 HID), логи лаунчера с датой для каждого запуска в `logs/launcher/`.
- **Сохранения:** генерируемый типизированный JSON-формат внутренних сохранений (`--json-saves`, `SJ01` + zlib; старые XML/zlib-сохранения по-прежнему загружаются, `SaveGameInfo` остаётся XML) и импорт официальных сохранений NAND только для чтения; проверено на железе Switch V2: первая загрузка 15 с / повторная 10.5 с, сохранение ~0.7 с (LLVM + dedup сборка, Release SDK); исправления кэша отображаемого имени питомца/персонажей и JSON-ридера; опциональный устаревший zlib-writer (`--zlib-saves`).
- **Опции AOT/сборки:** тулчейн по умолчанию — mono-nx Release SDK v9.0.23 (`sdk-release-v9023`) со встроенным LLVM 19.1; полная сборка игры с LLVM AOT (`--llvm`) + дедупликацией Mono AOT (`--aot-dedup`) проверена на Switch V2 (AOT `.text` −41 %, NRO 144.7 МБ против 202.1 МБ, запас CALL26 62.5 МиБ; 60 FPS в растительности фермы с `NPCMapLocations`, наблюдаемый диапазон 38.9–67.9); фикс совместимости `Texture2D.CopyFromTexture`; счётчик FPS через SaltyNX `NxFpsSharedBlock` проверен с HorizonOC Status Monitor.
- **Опубликованы форки-основы:** `DreadLord025/mono-nx` (`master`, релизы `sdk-release-v9023` и `sdk-release-net10`) и `DreadLord025/dotnet_runtime` (`libnx`, `libnx-v9.0.23`, `libnx-net10`); см. [Форки и благодарности](#forks).
- **Цикл тестирования:** NeXium 0.1.0 под Windows для быстрых загрузок NRO и проверки на железе Switch V2 (Mariko, HOS 23.6.0, UltraNX 3.1 R4).
- **Глифы контроллера Switch:** настольные `LooseSprites/ControllerMaps*.xnb` уже содержат полосу Switch; GamePatcher `switch-controller-glyphs` переназначает метки A/B и прямой глиф `TooManyFarmsMenu`, а `StardewMAPI.Nx.SwitchAssets.Cli glyphs ...` собирает локальный оверлей для `--user-content` (никогда не коммитится) для SD-payload и NSP.

### В работе / запланировано

- **Оптимизация загрузки и CPU:** сокращение аллокаций в JSON-ридере и параллельный разбор `locations` на ядрах 1–2 (`STARDEWMAPI_JSON_WORKERS=0..8`) влиты; влиты оптимизации горячих путей кадра в MonoGame/mgruntime (кэш дескрипторов/юниформов/биндов, пакетные flush mapped-буферов, общий quad index buffer, guard на смену матрицы) и опциональные `fps-profile`/`MGRUNTIME_PROFILE=1` счётчики (проверено на хосте/NeXium, A/B на железе ожидается); подфазы `save-timing` показывают, что оставшуюся загрузку доминируют `load.newgame.addlocations` и `load.locations.characters`; исследования многопоточности/фаз загрузки и горячих путей продолжаются.
- **Фундамент:** .NET 10 LTS (`sdk-release-net10` / `libnx-net10`) проверен только на hello и ждёт полной сборки игры/SMAPI и проверки на железе; Release SDK v9.0.23 — тулчейн по умолчанию.
- **Моды:** большие наборы модов (40–100 код-модов), транспайлеры и динамический Harmony.
- **Полировка:** полировка GUI, системная экранная клавиатура (OSK), масштабирование в доке/VI, финальные пересборки NSP/модов, релиз.

---

<a id="how-it-works"></a>

## Как это работает

1. **Конвейер (`prepare → patch → bake → aot → link → package/nsp`):** все стадии работают офлайн; `aot`, `link` и `nsp` используют закреплённый образ тулчейна Docker.
2. **Офлайн SMAPI:** запечённая no-JIT сборка SMAPI 4.5.2 плюс гейты совместимости анализатора, офлайн-патчинг Harmony (атрибутные prefix/postfix/finalizer), сгенерированные прокси `GetApi<T>` и единый bootstrap `BakedMods.dll`; без JIT и динамического кода в рантайме. Транспайлеры и динамический Harmony пока не поддерживаются.
3. **Стек рантайма:** mono-nx Mono AOT (без интерпретатора), MonoGame DesktopVK + Mesa NVK (Vulkan), SDL2 + FAudio и нативный лаунчер libnx. Managed PNG-контент модов декодируется `StardewMAPI.Nx.ModContent` вместо SkiaSharp.
4. **RomFS NSP:** встраивает `Content`, `Mods` и `smapi-internal`; лаунчер зеркалирует на SD только `ContentHashes.json` (плюс данные модов) и задаёт `STARDEWMAPI_NX_CONTENT_ROOT=romfs:/Content`.
5. **Раскладка SD:** все runtime-данные находятся в `sdmc:/switch/StardewMAPI-nx/` — `home/` (сохранения, конфиг, `ErrorLogs`), `logs/launcher/`, `home/.cache` (`TMPDIR`), `Content/ContentHashes.json`, `Mods/`, `smapi-internal/`; одноразовые каталоги `tmp/`, `official-save-data/`, `saves-import/` создаются по необходимости и удаляются после импорта сохранения при запуске (остаются только при ошибке импорта или нераспознанных файлах в `saves-import/`) — рядом с `sdmc:/switch/StardewMAPI-nx.nro`. Старые данные `sdmc:/stardew/` не мигрируются.
6. **Сохранения:** официальное сохранение Switch импортируется только для чтения из NAND при загрузке (с распаковкой zlib, если нужно); игра записывает основное сохранение как генерируемый типизированный JSON (`SJ01` + zlib, `--json-saves`) и по-прежнему загружает старые XML/zlib-сохранения; оба используют `home/.config/StardewValley/Saves`.
7. **Сборки только с SMAPI:** пути vanilla-сборки нет. Один образ содержит запечённый набор модов; изменение модов требует пересборки.
8. **Результаты:** `<out>/StardewMAPI-nx-<version>.nsp` с `--nsp`, иначе `<out>/sdcard/` (NRO + payload `/switch/StardewMAPI-nx/`), `build-manifest.json` и логи стадий в `<workdir>/logs/`.
9. **Требования к железу:** Switch с модификацией (CFW с патчами подписи, например UltraNX/sys-patch), DBI или MTP для установки (`tools/mtp-tool`), собственные входные данные игры/модов и предоставленные пользователем `prod.keys` (никогда не хранятся в репозитории).
10. **Ожидания от модов:** статические моды SMAPI без генерации кода в рантайме; гейты анализатора помечают неподдерживаемые API/паттерны, а изменённый набор модов или версия игры требуют пересборки.

---

<a id="quick-start"></a>

## Быстрый старт

**Требования:** хост под Windows или Linux; .NET 11 SDK (`11.0.101`); Docker (образ тулчейна по умолчанию `stardewmapi-nx-toolchain:20260219-rel3-sdk-v9023`, mono-nx Release SDK v9.0.23 + LLVM 19.1); Git с сабмодулями (`--recurse-submodules`); настольная Stardew Valley 1.6.15.x; ваши моды; `prod.keys` только для NSP.

```bash
# Build the default toolchain image once (base image is built when missing)
bash scripts/docker/build_release_sdk_image.sh

# Build a modded NSP (or omit --nsp/--keys for the SD NRO package)
dotnet run --project src/StardewMAPI.Nx.Cli -- build \
  --game-dir "/path/to/Stardew Valley" \
  --mods-dir "/path/to/Mods" \
  --workdir "$HOME/.cache/stardewmapi-nx" \
  --out-dir "$HOME/.cache/stardewmapi-nx/out" \
  --json-saves --nsp --keys "/path/to/prod.keys"
```

- `stardewmapi-nx doctor` проверяет хост, образ тулчейна, скрипты, сабмодуль и входные данные NSP; `build --dry-run` печатает план стадий без сборки.
- GUI (Windows): `dotnet build src\StardewMAPI.Nx.Gui\StardewMAPI.Nx.Gui.csproj -c Release`, затем запустите `StardewMAPI.nx.Builder.exe` из `src\StardewMAPI.Nx.Gui\bin\Release\net11.0-windows\`.
- `--json-saves` генерирует `SaveSerialization.dll` из игры + модов перед патчингом (быстрые `SJ01`-сохранения; старые сохранения по-прежнему загружаются). На уровне скриптов добавьте `--llvm` и/или `--aot-dedup` в `scripts/stage_aot.sh` для проверенной LLVM + dedup AOT сборки (LLVM 19.1 встроен в Release SDK; `scripts/fetch_llvm_aot.sh` нужен только для старого Debug SDK). Через CLI `--aot-mode optimized` передаёт оба флага в `stage_aot.sh` (`--aot-mode fast` по умолчанию — стандартный Mono AOT); в GUI это выбор **AOT mode: Fast / Optimized**.
- Развёртывание: установите `.nsp` через DBI (MTP) на консоль с CFW или скопируйте `sdcard/` (`switch/StardewMAPI-nx.nro` + `switch/StardewMAPI-nx/`) на SD-карту и запустите NRO из hbmenu в режиме full-memory/title-takeover. Runtime-логи пишутся в `/switch/StardewMAPI-nx/logs/launcher/`.
- Полный справочник опций: [`docs/research/cli-build-pipeline.md`](docs/research/cli-build-pipeline.md) и [`scripts/README.md`](scripts/README.md).

---

<a id="versions"></a>

## Версии

| Компонент | Версия |
| --- | --- |
| Настольная игра / формат сохранений Switch | Stardew Valley `1.6.15.24356` (desktop) / `1.6.15.13` (официальные сохранения Switch: `0100E65002BB8000`, Япония `01009DF004CBC000`) |
| SMAPI | `4.5.2` (no-JIT форк Switch-Smapi, закреплён `562add0`) |
| SDK хоста / сборки | .NET SDK `11.0.101` (хост + CLI), .NET `9.0.102` (ILLink внутри образа тулчейна) |
| Среда выполнения игры | .NET 9 BCL, Mono `9.0.23.0` через mono-nx Release SDK `sdk-release-v9023` (`DreadLord025/mono-nx` @ `31c37ea`, рантайм `DreadLord025/dotnet_runtime` `libnx-v9.0.23` @ `4ccf7cb0d`) |
| .NET 10 LTS SDK (предварительно) | `sdk-release-net10` (`mono-nx-sdk-net10-linux-x64-release.tar.gz`), рантайм `libnx-net10` @ `3d5179750` — проверено только на hello |
| LLVM AOT | LLVM `19.1.0` встроен в `sdk-release-v9023` (бэкенд LLVM `mono-aot-cross`) |
| MonoGame | совместимая сборка `3.8.3.1` (собрана из исходников `3.8.6.1`, устаревшая поверхность API `3.8.0.1641`) |
| Графика / аудио | SDL2 `2.28.5` (форк devkitPro, патч Vulkan WSI), FAudio (бэкенд SDL2, статически), Mesa NVK `26.2.3` (`turbo-switch-vulkan` v2.0, `VK_NN_vi_surface`) |
| Тулчейн Switch | libnx `4.12.0`, devkitA64 GCC `15.2.0` (`devkitpro/devkita64:20260219`), hactool `1.4.0` |
| Упаковка NSP | hacBrewPack `3.05` (hacbrewpack) |
| Тестовый мод | `NPCMapLocations 3.5.2` |

---

<a id="credits"></a><a id="forks"></a>

## Форки и благодарности

Наши улучшения фундамента среды выполнения Mono опубликованы в виде форков, сохраняющих историю upstream и атрибуцию:

- [`DreadLord025/mono-nx`](https://github.com/DreadLord025/mono-nx) — форк [exelix11/mono-nx](https://github.com/exelix11/mono-nx), единственная ветка `master` @ `31c37ea`; релизы `sdk-release-v9023` (.NET 9.0.23 Release + LLVM) и `sdk-release-net10` (.NET 10 LTS, проверен на hello).
- [`DreadLord025/dotnet_runtime`](https://github.com/DreadLord025/dotnet_runtime) — форк [exelix11/dotnet_runtime](https://github.com/exelix11/dotnet_runtime), ветка по умолчанию `libnx` @ `4c1e33df9f` (upstream + `FORK_NOTES.md`), `libnx-v9.0.23` @ `4ccf7cb0d`, `libnx-net10` @ `3d5179750`.

Форк `mono-nx` содержит constrained-heap split, небуферизованные файловые логи с датами, шаблоны `file_io_redirect`, исправления INI, сборку `Debug|Release` и `patches/runtime/`; `dotnet_runtime` имеет README форка + `FORK_NOTES.md` и содержит проверенную ветку .NET 9.0.23 и порт .NET 10 LTS.

Спасибо **exelix11** (mono-nx, порт libnx для dotnet_runtime), **JohnUzoka** (terrabuilder-nx), **pixelomer**, **zxkzxx**, **dotnet/Mono**, **MonoGame**, **devkitPro/libnx**, **SDL2/FAudio**, **Mesa/NVK**, **hacBrewPack** и всем контрибьюторам Stardew Valley, SMAPI, Harmony и homebrew. Полные благодарности и ссылки на upstream: [`docs/FORKS.md`](docs/FORKS.md); лицензии сторонних компонентов: [`THIRD_PARTY_NOTICES.md`](THIRD_PARTY_NOTICES.md).

---

<a id="docs"></a>

## Документация

- [Архитектура](docs/ARCHITECTURE.md) — компоненты, конвейер, стек рантайма, ограничения.
- [Форки и upstream-проекты](docs/FORKS.md) — опубликованные форки, что изменилось, благодарности.
- [Уведомления о сторонних компонентах](THIRD_PARTY_NOTICES.md) — лицензии и ссылки на upstream.
- [README скриптов сборки](scripts/README.md) — каждый stage-скрипт, опции, манифесты и коды выхода.
- [README WPF GUI](src/StardewMAPI.Nx.Gui/README.md) — форма сборщика, проверки preflight, запуск и настройки.
- Заметки исследований (`docs/research/`):
  - **Конвейер и сборка:** [`cli-build-pipeline.md`](docs/research/cli-build-pipeline.md) · [`toolchain-layout.md`](docs/research/toolchain-layout.md) · [`mono-nx.md`](docs/research/mono-nx.md) · [`mono-sdk-release.md`](docs/research/mono-sdk-release.md) · [`mono-dotnet10-port.md`](docs/research/mono-dotnet10-port.md) · [`mono-llvm-aot.md`](docs/research/mono-llvm-aot.md) · [`aot-size-budget.md`](docs/research/aot-size-budget.md) · [`native-launcher.md`](docs/research/native-launcher.md)
  - **Моды и SMAPI:** [`smapi-nojit-implementation.md`](docs/research/smapi-nojit-implementation.md) · [`mod-bake-stage.md`](docs/research/mod-bake-stage.md) · [`baked-mod-catalog.md`](docs/research/baked-mod-catalog.md) · [`mod-content-images.md`](docs/research/mod-content-images.md) · [`mods-link-budget.md`](docs/research/mods-link-budget.md) · [`transpiler-harmony.md`](docs/research/transpiler-harmony.md) · [`analyzer-gates.md`](docs/research/analyzer-gates.md) · [`smapi-aot-propagatetexture.md`](docs/research/smapi-aot-propagatetexture.md) · [`return-to-title-freeze.md`](docs/research/return-to-title-freeze.md)
  - **NSP, сохранения и железо:** [`nsp-packaging.md`](docs/research/nsp-packaging.md) · [`nsp-implementation.md`](docs/research/nsp-implementation.md) · [`nsp-romfs-stream-fix.md`](docs/research/nsp-romfs-stream-fix.md) · [`nsp-size-comparison.md`](docs/research/nsp-size-comparison.md) · [`switch-save-compat.md`](docs/research/switch-save-compat.md) · [`xml-save-crash.md`](docs/research/xml-save-crash.md) · [`xml-load-crash.md`](docs/research/xml-load-crash.md) · [`zlib-saves.md`](docs/research/zlib-saves.md) · [`save-load-performance.md`](docs/research/save-load-performance.md) · [`save-format-design.md`](docs/research/save-format-design.md) · [`save-format-implementation.md`](docs/research/save-format-implementation.md) · [`multicore-parallelism.md`](docs/research/multicore-parallelism.md) · [`fps-hotpaths.md`](docs/research/fps-hotpaths.md) В· [`fps-hotpaths-phase2.md`](docs/research/fps-hotpaths-phase2.md) · [`fps-counter.md`](docs/research/fps-counter.md) · [`hw-defect-audio.md`](docs/research/hw-defect-audio.md) · [`hw-defect-ui-scaling.md`](docs/research/hw-defect-ui-scaling.md) · [`hw-defect-rumble.md`](docs/research/hw-defect-rumble.md) · [`switch-glyphs-overlay.md`](docs/research/switch-glyphs-overlay.md) · [`switch-osk.md`](docs/research/switch-osk.md) · [`asset-load-perf.md`](docs/research/asset-load-perf.md) · [`docked-display.md`](docs/research/docked-display.md) · [`harmony-llvm-modscale.md`](docs/research/harmony-llvm-modscale.md)
- [Первоначальный план и журнал bring-up](docs/plans/2026-12-19-initial-plan.md) — исходный чек-лист и журнал проверок на железе.

---

<a id="license"></a>

## Лицензия и правовая информация

- **Лицензия проекта:** [MIT](LICENSE) (Copyright © 2026 DreadLord025). Сторонние компоненты сохраняют собственные лицензии — см. [`THIRD_PARTY_NOTICES.md`](THIRD_PARTY_NOTICES.md) и [`docs/FORKS.md`](docs/FORKS.md).
- **Без проприетарных материалов:** этот репозиторий и его релизы не содержат файлов/ресурсов игры Stardew Valley, бинарников модов, Nintendo SDK, Sickhead BRUTE, консольных ключей (`prod.keys`/`title.keys`), прошивок или дампов. Вы должны владеть игрой и предоставить собственные входные данные и ключи (ключи монтируются только для чтения и никогда не хранятся в репозитории).
- **Только homebrew:** неподписанные NSP требуют консоли с CFW/homebrew и патчами подписи (проверенная база: UltraNX 3.1 R4 / sys-patch); проект предназначен для законного личного использования с принадлежащей вам игрой, а не для пиратства или распространения игрового контента. Он не связан с ConcernedApe, SMAPI, Nintendo или devkitPro и не одобрен ими.
