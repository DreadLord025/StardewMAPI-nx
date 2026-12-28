[English](README.md) | **Русский** | [Українська](README.uk.md) | [中文](README.zh.md)

<div align="center">

# StardewMAPI-nx

**Офлайн-сборщик homebrew-приложений: превращает вашу собственную десктопную копию Stardew Valley и SMAPI-моды в самодостаточное приложение для Nintendo Switch, скомпилированное заранее — без JIT.**

[![Status](https://img.shields.io/badge/status-stable-22C55E?style=for-the-badge)](#roadmap)
[![Version](https://img.shields.io/badge/version-1.1.1-hotfix-3B82F6?style=for-the-badge)](https://github.com/DreadLord025/StardewMAPI-nx/releases/tag/v1.1.1-hotfix)
[![License](https://img.shields.io/badge/license-MIT-22C55E?style=for-the-badge)](LICENSE)
[![Host](https://img.shields.io/badge/host-Windows%20%7C%20Linux%20%7C%20macOS-3B82F6?style=for-the-badge)](#quick-start)
[![Target](https://img.shields.io/badge/target-Switch%20homebrew-E11D48?style=for-the-badge)](#how-it-works)

</div>

StardewMAPI-nx — независимый homebrew-проект для личного использования. Он не трогает официальную eShop-версию и не содержит игровых файлов, бинарников модов или ключей консоли: вы указываете собственную установку Stardew Valley 1.6.x, свои моды и (для NSP) свой `prod.keys`.

> **Статус: stable, версия 1.1.1-hotfix.** Проверено на реальной Switch V2 (HOS 23.6.0, Atmosphère/UltraNX) с набором из 28 модов — включая SMAPI, Content Patcher, Harmony-моды, SVE, FTM, JSON-сохранения и системный FPS-счётчик.

<a id="features"></a>

## Что даёт проект

- **Моды без JIT.** У homebrew-приложений Switch нет JIT и интерпретатора, поэтому игра, рантайм, SMAPI и моды компилируются заранее. Сборщик статически анализирует каждый мод, применяет поддерживаемые Harmony-патчи и транспайлеры офлайн, генерирует API-прокси, запекает каталог модов и встраивает no-JIT слой совместимости SMAPI с фасадом `0Harmony`.
- **Графика Vulkan через Mesa NVK.** Рантайм — MonoGame DesktopVK на статическом драйвере NVK (`turbo-switch-vulkan`), с пропатченными SDL2 и FAudio для звука, ввода и HD-вибрации.
- **Док-станция и портативный режим.** Фиксированный логический холст: 1080p в доке, 720p в портативном режиме, Full HD можно выбрать в настройках игры.
- **Сохранения под консоль.** Сгенерированный типизированный JSON-сериализатор заменяет reflection-XML для основного сохранения (старые XML/zlib-сейвы по-прежнему загружаются), а существующие сохранения Switch можно импортировать с консоли при первом запуске.
- **Быстрая загрузка и плавный FPS.** См. ниже.
- **Интеграция со Switch:** настоящая системная экранная клавиатура для всех текстовых полей, глифы кнопок Switch, системный FPS-счётчик в Status Monitor / Horizon OC (через NX-FPS от SaltyNX) и необязательный файл `managed.env` на SD для настройки без пересборки.
- **GUI и CLI на всех ОС.** Однофайловые сборки для Windows (WPF Builder), Linux и macOS (Avalonia Builder + тот же бинарник как CLI) со встроенным runtime-payload и автодоустановкой недостающих инструментов.

### Оптимизации и ускорение загрузки (1.1.1-hotfix)

- **LLVM AOT + дедупликация generic-кода** на .NET 10 LTS: компактнее и быстрее скомпилированный код.
- **NPC update LOD:** NPC, монстры и другие персонажи в локациях, где вас нет, обновляются реже с масштабированной скоростью движения.
- **Горячие пути SMAPI:** dirty-tracked watchers, инкрементальные снапшоты инвентарей/сундуков, более лёгкое поднятие событий и троттлинг одинаковых повторяющихся ошибок модов — устаревший мод больше не заливает лог и не тормозит кадры.
- **Загрузка:** фоновый prefetch XNB и кэш payload, ленивая проверка существования тайлшитов (без полной загрузки текстур при сборке карт), вытеснение простаивающих ресурсов из кэша контента, опциональная транскодировка LZX→LZ4 и типизированные JSON-сохранения.
- **Рендеринг:** быстрая сортировка/сброс SpriteBatch, отдельный вершинный буфер спрайтов, кэш сэмплеров/матриц, кэши отрисовки и границ тайлов xTile.
- **Результат на наборе из 28 модов (штатные частоты):** игра на ферме ~58–60 FPS (было ~38), загрузка фермы ~24 с (было ~45 с), заметно меньше потребление памяти.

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

## Быстрый старт

**Требования:** Windows, Linux или macOS (Docker для Linux-тулчейна), Git с сабмодулями, своя десктопная копия Stardew Valley 1.6.x, ваши моды и `prod.keys` для NSP (никогда не копируется в репозиторий или логи).

```bash
# Сборка модифицированного NSP (уберите --nsp/--keys для SD-пакета NRO)
bash scripts/docker/build_release_sdk_image.sh
dotnet run --project src/StardewMAPI.Nx.Cli -- build \
  --game-dir "/path/to/Stardew Valley" \
  --mods-dir "/path/to/Mods" \
  --workdir "$HOME/.cache/stardewmapi-nx" \
  --out-dir "$HOME/.cache/stardewmapi-nx/out" \
  --nsp --keys "/path/to/prod.keys"
```

Или скачайте релизный бинарник для вашей ОС и используйте Builder GUI (либо тот же бинарник с аргументами CLI).

- `stardewmapi-nx doctor` проверяет готовность хоста; `--help` перечисляет все опции.
- Установите NSP через DBI over MTP на CFW-консоли или скопируйте `sdcard/` (NRO и `/switch/StardewMAPI-nx/`) на SD и запустите из домашнего меню / hbmenu.
- Релизные бинарники и заметки: <https://github.com/DreadLord025/StardewMAPI-nx/releases>.

<a id="roadmap"></a>

## Планы

Проект стабилен в версии 1.1.1-hotfix. Дальше — постепенные улучшения: большие наборы модов и больше паттернов динамических Harmony/транспайлеров, дальнейшая оптимизация загрузки и времени кадра, общая полировка.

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
