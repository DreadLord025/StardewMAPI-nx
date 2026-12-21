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
- **NSP только с SMAPI:** встроенные `Content`, `Mods` и `smapi-internal` в RomFS, официальная иконка Switch, исправления content-root и devoptab `TitleContainer`; SMAPI 4.5.2 no-JIT, запечённые API-прокси, офлайн-план Harmony, managed PNG-декодер контента модов.
- **Моды на железе:** `NPCMapLocations 3.5.2` загружается, а его маркеры карты и PNG-декодирование работают на реальной Switch.
- **Среда выполнения:** звук (XACT/FAudio), дисплей Design C (вывод по умолчанию 720p, Full HD выбирается), вибрация (SDL2 HID), логи лаунчера с датой для каждого запуска в `logs/launcher/`.
- **Сохранения:** исправления загрузки/записи и импорт официальных сохранений NAND только для чтения с распаковкой zlib; кэши метаданных BCL для производительности сохранения/загрузки (на железе: первая загрузка ~34 s → перезагрузка ~27 s, сохранение ~6.5 s; всё ещё улучшаем); совместимость с официальными сохранениями Switch; опциональный zlib-writer сохранений (`--zlib-saves`).
- **Опции AOT/сборки:** опциональный LLVM AOT (`--llvm`) и дедупликация Mono AOT + `nodebug` (проверено на фикстуре); совместимое исправление `Texture2D.CopyFromTexture` для SMAPI; writer счётчика FPS через `NxFpsSharedBlock` SaltyNX влит (проверка на железе ожидается).
- **Опубликованы форки-основы:** `DreadLord025/mono-nx` и `DreadLord025/dotnet_runtime` (см. [Форки и благодарности](#forks)).
- **Цикл тестирования:** NeXium 0.1.0 под Windows для быстрых загрузок NRO и проверки на железе Switch V2 (Mariko, HOS 23.6.0, UltraNX 3.1 R4).

### В работе / запланировано

- **Генерируемый типизированный JSON-формат внутренних сохранений** для более быстрых сохранения/загрузки (импорт официального XML и существующие XML/zlib-сохранения остаются читаемыми); стадия проектирования/прототипа.
- **Проверка счётчика FPS на железе** (HorizonOC Status Monitor); **проверка LLVM + дедупликации на полной игре**.
- **Фундамент рантайма:** Release-сборка mono-nx SDK + обслуживание .NET 9.0.23, затем порт на .NET 10 LTS (см. `DreadLord025/dotnet_runtime` `FORK_NOTES.md`).
- **Моды:** больше тестов модов на устройстве, большие наборы модов, транспайлеры и динамический Harmony.
- **Полировка:** полировка GUI, системная экранная клавиатура (OSK), масштабирование в доке/VI, финальные пересборки NSP/модов, релиз. Пункты, ещё не проверенные на железе, помечены как таковые выше.

---

<a id="how-it-works"></a>

## Как это работает

1. **Конвейер (`prepare → patch → bake → aot → link → package/nsp`):** все стадии работают офлайн; `aot`, `link` и `nsp` используют закреплённый образ тулчейна Docker.
2. **Офлайн SMAPI:** запечённая no-JIT сборка SMAPI 4.5.2 плюс гейты совместимости анализатора, офлайн-патчинг Harmony (атрибутные prefix/postfix/finalizer), сгенерированные прокси `GetApi<T>` и единый bootstrap `BakedMods.dll`; без JIT и динамического кода в рантайме. Транспайлеры и динамический Harmony пока не поддерживаются.
3. **Стек рантайма:** mono-nx Mono AOT (без интерпретатора), MonoGame DesktopVK + Mesa NVK (Vulkan), SDL2 + FAudio и нативный лаунчер libnx. Managed PNG-контент модов декодируется `StardewMAPI.Nx.ModContent` вместо SkiaSharp.
4. **RomFS NSP:** встраивает `Content`, `Mods` и `smapi-internal`; лаунчер зеркалирует на SD только `ContentHashes.json` (плюс данные модов) и задаёт `STARDEWMAPI_NX_CONTENT_ROOT=romfs:/Content`.
5. **Раскладка SD:** все runtime-данные находятся в `sdmc:/switch/StardewMAPI-nx/` — `home/` (сохранения, конфиг, `ErrorLogs`), `logs/launcher/`, `tmp/`, `Content/ContentHashes.json`, `Mods/`, `smapi-internal/`, `official-save-data/`, `saves-import/` — рядом с `sdmc:/switch/StardewMAPI-nx.nro`. Старые данные `sdmc:/stardew/` не мигрируются.
6. **Сохранения:** официальное сохранение Switch импортируется только для чтения из NAND при загрузке (с распаковкой zlib, если нужно); собственные сохранения игры используют ту же папку `home/.config/StardewValley/Saves`.
7. **Сборки только с SMAPI:** пути vanilla-сборки нет. Один образ содержит запечённый набор модов; изменение модов требует пересборки.
8. **Результаты:** `<out>/StardewMAPI-nx-<version>.nsp` с `--nsp`, иначе `<out>/sdcard/` (NRO + payload `/switch/StardewMAPI-nx/`), `build-manifest.json` и логи стадий в `<workdir>/logs/`.
9. **Требования к железу:** Switch с модификацией (CFW с патчами подписи, например UltraNX/sys-patch), DBI или MTP для установки (`tools/mtp-tool`), собственные входные данные игры/модов и предоставленные пользователем `prod.keys` (никогда не хранятся в репозитории).
10. **Ожидания от модов:** статические моды SMAPI без генерации кода в рантайме; гейты анализатора помечают неподдерживаемые API/паттерны, а изменённый набор модов или версия игры требуют пересборки.

---

<a id="quick-start"></a>

## Быстрый старт

**Требования:** хост под Windows или Linux; .NET 11 SDK (`11.0.101`); Docker (образ тулчейна `stardewmapi-nx-toolchain:20260219-rel3`); Git с сабмодулями (`--recurse-submodules`); настольная Stardew Valley 1.6.15.x; ваши моды; `prod.keys` только для NSP.

```bash
# Build the pinned toolchain image (once)
docker build --platform linux/amd64 \
  -f scripts/docker/Containerfile.toolchain \
  -t stardewmapi-nx-toolchain:20260219-rel3 scripts/docker

# Build a modded NSP (or omit --nsp/--keys for the SD NRO package)
dotnet run --project src/StardewMAPI.Nx.Cli -- build \
  --game-dir "/path/to/Stardew Valley" \
  --mods-dir "/path/to/Mods" \
  --workdir "$HOME/.cache/stardewmapi-nx" \
  --out-dir "$HOME/.cache/stardewmapi-nx/out" \
  --nsp --keys "/path/to/prod.keys"
```

- `stardewmapi-nx doctor` проверяет хост, образ тулчейна, скрипты, сабмодуль и входные данные NSP; `build --dry-run` печатает план стадий без сборки.
- GUI (Windows): `dotnet build src\StardewMAPI.Nx.Gui\StardewMAPI.Nx.Gui.csproj -c Release`, затем запустите `StardewMAPI.nx.Builder.exe` из `src\StardewMAPI.Nx.Gui\bin\Release\net11.0-windows\`.
- Опциональный меньший/более быстрый AOT (на уровне скриптов): `scripts/fetch_llvm_aot.sh --workdir <work>`, затем добавьте `--llvm` и/или `--aot-dedup` в `scripts/stage_aot.sh`.
- Развёртывание: установите `.nsp` через DBI (MTP) на консоль с CFW или скопируйте `sdcard/` (`switch/StardewMAPI-nx.nro` + `switch/StardewMAPI-nx/`) на SD-карту и запустите NRO из hbmenu в режиме full-memory/title-takeover. Runtime-логи пишутся в `/switch/StardewMAPI-nx/logs/launcher/`.
- Полный справочник опций: [`docs/research/cli-build-pipeline.md`](docs/research/cli-build-pipeline.md) и [`scripts/README.md`](scripts/README.md).

---

<a id="versions"></a>

## Версии

| Компонент | Версия |
| --- | --- |
| Настольная игра / формат сохранений Switch | Stardew Valley `1.6.15.24356` (desktop) / `1.6.15.13` (официальные сохранения Switch: `0100E65002BB8000`, Япония `01009DF004CBC000`) |
| SMAPI | `4.5.2` (no-JIT форк Switch-Smapi, закреплён `c3eaa12`) |
| SDK хоста / сборки | .NET SDK `11.0.101` (хост + CLI), .NET `9.0.102` (ILLink внутри образа тулчейна) |
| Среда выполнения игры | .NET 9 BCL, Mono `9.0.3.0` через mono-nx SDK `rel-3` + `DreadLord025/mono-nx` @ `18b0df1` |
| Опциональный LLVM AOT | LLVM `19.1.0` (бэкенд LLVM `mono-aot-cross`, закреплённый бандл terrabuilder) |
| MonoGame | совместимая сборка `3.8.3.1` (собрана из исходников `3.8.6.1`, устаревшая поверхность API `3.8.0.1641`) |
| Графика / аудио | SDL2 `2.28.5` (форк devkitPro, патч Vulkan WSI), FAudio (бэкенд SDL2, статически), Mesa NVK `26.2.3` (`turbo-switch-vulkan` v2.0, `VK_NN_vi_surface`) |
| Тулчейн Switch | libnx `4.12.0`, devkitA64 GCC `15.2.0` (`devkitpro/devkita64:20260219`), hactool `1.4.0` |
| Упаковка NSP | hacBrewPack `3.05` (hacbrewpack) |
| Тестовый мод | `NPCMapLocations 3.5.2` |

---

<a id="credits"></a><a id="forks"></a>

## Форки и благодарности

Наши улучшения фундамента среды выполнения Mono опубликованы в виде форков, сохраняющих историю upstream и атрибуцию:

- [`DreadLord025/mono-nx`](https://github.com/DreadLord025/mono-nx) — форк [exelix11/mono-nx](https://github.com/exelix11/mono-nx), ветка `switch-improvements` @ `18b0df1` (также `master`).
- [`DreadLord025/dotnet_runtime`](https://github.com/DreadLord025/dotnet_runtime) — форк [exelix11/dotnet_runtime](https://github.com/exelix11/dotnet_runtime), `FORK_NOTES.md` в `fork-docs` @ `3c10796a7` (`libnx` без изменений).

Форк `mono-nx` содержит constrained-heap split, небуферизованные файловые логи с датами, шаблоны `file_io_redirect`, исправления INI, сборку `Debug|Release` и `patches/runtime/`; `dotnet_runtime` документирует исправления рантайма и планы для .NET 9.0.23 / .NET 10 LTS.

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
  - **Конвейер и сборка:** [`cli-build-pipeline.md`](docs/research/cli-build-pipeline.md) · [`toolchain-layout.md`](docs/research/toolchain-layout.md) · [`mono-nx.md`](docs/research/mono-nx.md) · [`mono-llvm-aot.md`](docs/research/mono-llvm-aot.md) · [`aot-size-budget.md`](docs/research/aot-size-budget.md) · [`native-launcher.md`](docs/research/native-launcher.md)
  - **Моды и SMAPI:** [`smapi-nojit-implementation.md`](docs/research/smapi-nojit-implementation.md) · [`mod-bake-stage.md`](docs/research/mod-bake-stage.md) · [`baked-mod-catalog.md`](docs/research/baked-mod-catalog.md) · [`mod-content-images.md`](docs/research/mod-content-images.md) · [`mods-link-budget.md`](docs/research/mods-link-budget.md) · [`transpiler-harmony.md`](docs/research/transpiler-harmony.md) · [`analyzer-gates.md`](docs/research/analyzer-gates.md) · [`smapi-aot-propagatetexture.md`](docs/research/smapi-aot-propagatetexture.md)
  - **NSP, сохранения и железо:** [`nsp-packaging.md`](docs/research/nsp-packaging.md) · [`nsp-implementation.md`](docs/research/nsp-implementation.md) · [`nsp-romfs-stream-fix.md`](docs/research/nsp-romfs-stream-fix.md) · [`switch-save-compat.md`](docs/research/switch-save-compat.md) · [`xml-save-crash.md`](docs/research/xml-save-crash.md) · [`xml-load-crash.md`](docs/research/xml-load-crash.md) · [`zlib-saves.md`](docs/research/zlib-saves.md) · [`save-load-performance.md`](docs/research/save-load-performance.md) · [`save-format-design.md`](docs/research/save-format-design.md) · [`fps-counter.md`](docs/research/fps-counter.md) · [`hw-defect-audio.md`](docs/research/hw-defect-audio.md) · [`hw-defect-ui-scaling.md`](docs/research/hw-defect-ui-scaling.md) · [`hw-defect-rumble.md`](docs/research/hw-defect-rumble.md)
- [Первоначальный план и журнал bring-up](docs/plans/2026-12-19-initial-plan.md) — исходный чек-лист и журнал проверок на железе.

---

<a id="license"></a>

## Лицензия и правовая информация

- **Лицензия проекта:** [MIT](LICENSE) (Copyright © 2026 DreadLord025). Сторонние компоненты сохраняют собственные лицензии — см. [`THIRD_PARTY_NOTICES.md`](THIRD_PARTY_NOTICES.md) и [`docs/FORKS.md`](docs/FORKS.md).
- **Без проприетарных материалов:** этот репозиторий и его релизы не содержат файлов/ресурсов игры Stardew Valley, бинарников модов, Nintendo SDK, Sickhead BRUTE, консольных ключей (`prod.keys`/`title.keys`), прошивок или дампов. Вы должны владеть игрой и предоставить собственные входные данные и ключи (ключи монтируются только для чтения и никогда не хранятся в репозитории).
- **Только homebrew:** неподписанные NSP требуют консоли с CFW/homebrew и патчами подписи (проверенная база: UltraNX 3.1 R4 / sys-patch); проект предназначен для законного личного использования с принадлежащей вам игрой, а не для пиратства или распространения игрового контента. Он не связан с ConcernedApe, SMAPI, Nintendo или devkitPro и не одобрен ими.
