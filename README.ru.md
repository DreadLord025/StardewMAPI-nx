**English** | **Русский** | [Українська](README.uk.md) | [中文](README.zh.md)

<div align="center">

# StardewMAPI-nx

**Офлайн-инструмент AOT-сборки модов и порт среды выполнения, который превращает вашу собственную настольную копию Stardew Valley 1.6.15.x и моды SMAPI в homebrew-приложение NRO для Nintendo Switch.**

[![Status](https://img.shields.io/badge/status-early%20preview-F59E0B?style=for-the-badge)](#status)
[![License](https://img.shields.io/badge/license-MIT-22C55E?style=for-the-badge)](LICENSE)
[![Host](https://img.shields.io/badge/host-Windows%20%7C%20Linux-3B82F6?style=for-the-badge)](#requirements)
[![Target](https://img.shields.io/badge/target-Switch%20homebrew%20NRO-E11D48?style=for-the-badge)](#how-it-works)
[![.NET](https://img.shields.io/badge/.NET-11-7C3AED?style=for-the-badge)](#requirements)
[![Toolchain](https://img.shields.io/badge/toolchain-Docker%20%7C%20WSL2-0EA5E9?style=for-the-badge)](#requirements)

</div>

> [!IMPORTANT]
> **Ранняя предварительная версия — хостовые инструменты реализованы, bring-up рантайма в процессе.** Solution собирается, а библиотеки/CLI (`Core`, `Analyzer`, `Packaging`, `SwitchAssets`, прототип `Patcher`, плагины, `stardewmapi-nx`) реализованы и покрыты 217 проходящими тестами. Конвейер Mono AOT / MonoGame DesktopVK / NVK и генерация реального NRO **ещё не завершены**: команда `build` пока создаёт план сборки и заготовки stage-скриптов, а не играбельный NRO.

---

## Содержание

- [Обзор](#overview)
- [Статус и план развития](#status)
- [Как это работает](#how-it-works)
- [Встроенный плагин Switch-Smapi](#switch-smapi)
- [Требования](#requirements)
- [Планируемый CLI](#planned-cli)
- [Структура репозитория](#layout)
- [Начало работы](#getting-started)
- [Лицензия](#license)
- [Документация](#docs)
- [Благодарности и отказ от ответственности](#credits)

---

<a id="overview"></a>

## Обзор

**StardewMAPI-nx** — открытый набор инструментов, цель которого — взять собственную настольную копию **Stardew Valley 1.6.15.x** (Steam, GOG или любая другая локальная установка) вместе с папкой **модов SMAPI** и собрать самодостаточный **homebrew NRO для Nintendo Switch**, в который моды заранее скомпилированы (AOT).

Игра и моды обрабатываются **офлайн на хосте Windows или Linux**. Специфичные для Switch элементы оформления (например, значки кнопок геймпада) при желании можно наложить из собственного дампа Switch. Файлы игры не распространяются вместе с этим репозиторием.

| Это | Это не |
| --- | --- |
| Офлайн-сборщик AOT для вашей собственной настольной игры и модов SMAPI | Загрузчик модов для официальной игры из eShop на Switch |
| Homebrew NRO на открытых компонентах (`mono-nx`, MonoGame DesktopVK, Mesa NVK, SDL2, FAudio, libnx) | Распространитель Stardew Valley, модов, консольных ключей или дампов игры |
| Конвейер AOT-компиляции (Mono AOT + LLVM) для ARM64 / Horizon OS | Среда выполнения с JIT; чтобы добавить или изменить мод, нужно пересобрать NRO |
| Homebrew-проект, который не использует официальную игру для Switch | Аффилирован с ConcernedApe, SMAPI, Nintendo или devkitPro либо одобрен ими |

> **Весь конвейер в одной строке:** ваша игра + ваши моды → офлайн-перезапись IL для Harmony → Mono AOT + LLVM → NRO с Vulkan → набор для SD-карты.

---

<a id="status"></a>

## Статус и дорожная карта

> **Текущий этап:** Фаза 1 — хостовые инструменты реализованы (ранняя предварительная версия); Фаза 2 — Mono AOT hello-world NRO загружается в NeXium, bring-up рендерера и игры продолжается.

| Фаза | Содержание | Статус |
| --- | --- | --- |
| **0 — Каркас** | Настройка репозитория, submodule `external/Switch-Smapi`, дизайн/план, документация, CI | **Готово** |
| **1 — Host builder MVP** | Валидация игры, граф модов, анализатор, прототип оффлайн-Harmony-патчера, плагины, CLI, упаковка, diff Switch-ассетов, тесты | **Реализовано** (интеграция Core/Analyzer в CLI и полная связка конвейера в процессе) |
| **2 — Bring-up рантайма** | Mono AOT hello-world NRO, рендерер DesktopVK + NVK, запуск vanilla-игры | **В процессе** (libnx smoke NRO и Mono AOT hello-world NRO загружаются в NeXium; DesktopVK/NVK и запуск игры впереди) |
| **3 — Оффлайн-запекание SMAPI** | SMAPI без JIT, оффлайн-применение Harmony-патчей, тестовые моды | Запланировано / есть прототипы |
| **4 — Ассеты и полировка** | Опциональный overlay Switch-глифов, маппинг ввода, упаковка, CI, проверка на железе | Запланировано |

**Что уже есть:** решение .NET 11 с `StardewMAPI.Nx.Core` (98 тестов), `Analyzer` (11), `Packaging` (28), `SwitchAssets` (61), прототипом `Patcher` (19), плагинами и CLI `stardewmapi-nx` (`doctor`, `game inspect`, `mods inspect`, `plugin list|probe`, `plan`, `build`-каркас, `version`), собираемый libnx smoke NRO, Mono AOT hello-world NRO (проверен запуск в NeXium, `native/hello`), исследования в `docs/research/`, CI и submodule `Switch-Smapi`. **Чего ещё нет:** рабочего конвейера Mono AOT/LLVM + MonoGame DesktopVK/NVK и загружаемого Stardew-NRO. См. [начальный план](docs/plans/2026-12-19-initial-plan.md).

---

<a id="how-it-works"></a>
<a id="how-it-works"></a>

## Как это работает

Планируемый сборщик — это хостовое приложение на .NET 11. Оно проверяет входные данные на хосте, выполняет статический анализ, офлайн применяет поддерживаемые патчи Harmony к IL и управляет закреплённым тулчейном devkitA64 (через Docker Desktop или WSL2), чтобы получить NRO и набор файлов для SD-карты.

```mermaid
flowchart LR
    subgraph Inputs["Входные данные (предоставляет пользователь)"]
        G["Настольная игра<br/>Stardew Valley 1.6.15.x"]
        M["Моды SMAPI"]
        S["Опционально: ресурсы из<br/>вашего дампа Switch"]
    end

    subgraph Host["Офлайн-сборка в Windows / Linux (.NET 11)"]
        V["Поиск и<br/>проверка игры"] --> A["Проверка модов и<br/>зависимостей"] --> X["Статический анализ<br/>совместимости"] --> P["Офлайн-перезапись<br/>IL для Harmony"]
        P --> C["Mono AOT + LLVM"] --> L["Линковка NRO<br/>Vulkan / NVK"] --> K["Упаковка для SD"]
    end

    G --> V
    M --> A
    S -.->|опционально| K
    L --> O["Homebrew NRO<br/>StardewMAPI-nx.nro"]
    K --> D["Набор для SD-карты"]
```

| Этап | Что он должен делать | Планируемый результат |
| --- | --- | --- |
| **Поиск и проверка** | Находит настольную установку `Stardew Valley 1.6.15.x` из Steam, GOG или по любому локальному пути; проверяет версию, файлы и управляемые сборки. Проверка DRM или лицензии не выполняется. | Проверенный манифест игры |
| **Проверка модов** | Сканирует моды SMAPI, проверяет `manifest.json`, зависимости, версии и порядок загрузки, выдаёт понятные диагностические сообщения. | Упорядоченный список модов |
| **Анализ** | Статически исследует DLL модов через Mono.Cecil на патчи Harmony, рефлексию, динамический код, P/Invoke и API, доступные только на настольных ОС; сообщает о пригодности для AOT и блокерах. | Отчёт о совместимости |
| **Офлайн-патчинг** | По возможности заменяет заглушками неподдерживаемые настольные API и применяет поддерживаемые патчи Harmony из SMAPI и модов к IL до компиляции. | Пропатченный IL / сборки |
| **AOT-компиляция** | Компилирует игру, MonoGame, слой совместимости SMAPI и моды через **Mono AOT + LLVM** для ARM64. | ARM64-объекты + регистрация AOT |
| **Линковка** | Связывает лаунчер libnx, среду выполнения Mono, MonoGame DesktopVK, Mesa NVK Vulkan, SDL2, FAudio и AOT-модули. | `StardewMAPI-nx.nro` |
| **Упаковка** | Собирает раскладку для SD-карты, метаданные и отчёты сборки. Файлы игры никогда не коммитятся и не попадают в релизные архивы. | Набор для SD + отчёты |

**Целевой рендерер.** Путь по умолчанию — **Vulkan**: бэкенд `DesktopVK` из MonoGame (SDL2 + Vulkan + FAudio) в паре с homebrew-драйвером Vulkan для Switch на базе **Mesa NVK** (статическая `libvulkan.a` с `VK_NN_vi_surface`). Реализация не использует проприетарный NVN, официальную игру для Switch, Sickhead BRUTE или NintendoSDK. В качестве запасного варианта для отладки позже может исследоваться OpenGL/Mesa.

**Ограничение AOT.** В homebrew для Horizon нет практичной JIT-среды выполнения для такой нагрузки, поэтому профиль по умолчанию — статический AOT без интерпретатора. Моды, которые полагаются на генерацию кода во время выполнения (`Reflection.Emit`), произвольные динамические патчи Harmony, нативные библиотеки только для настольных ОС или неподдерживаемые системные API, будут помечены как несовместимые, а не молча скомпилированы неправильно.

---

<a id="switch-smapi"></a>

## Встроенный плагин Switch-Smapi

[`Switch-Smapi`](https://github.com/DreadLord025/Switch-Smapi) подключён как git-сабмодуль в [`external/Switch-Smapi`](external/Switch-Smapi) и рассматривается как **встроенный плагин** конвейера сборки. Он больше не используется как загрузчик Atmosphere `exefs/subsdk9` для официальной игры.

| Используется StardewMAPI-nx | Остаётся неактивным в этом конвейере |
| --- | --- |
| Шим совместимости публичного API SMAPI 4.5.2 (`StardewModdingAPI.dll`, `SMAPI.Toolkit.CoreInterfaces.dll`) | Загрузочный модуль Atmosphere `exefs/subsdk9` |
| Семантика манифестов, семантического версионирования и загрузки модов | Патчинг разрешений `main.npdm` |
| Ресурсы зависимостей Harmony/JSON и вклад в офлайн-патчи | Генерация IPS/exefs-патчей и загрузочный логгер на SD-карту |

Ожидается, что адаптер будет помечать компоненты, относящиеся только к Atmosphere, как неактивные и указывать их замены на стороне хоста (лаунчер libnx, перенаправление логов Mono и т. д.). Автономная упаковка для Atmosphere остаётся в отдельном репозитории форка; сам StardewMAPI-nx не изменяет официальную игру для Switch и не загружается в неё.

---

<a id="requirements"></a>

## Требования

**Целевая конфигурация и тестовый стенд:** Nintendo Switch V2 (Mariko), прошивка **HOS 23.6.0**, CFW **UltraNX 3.1 R4** (на базе Atmosphere 1.12.3), **Stardew Valley 1.6.15.13** (Global `0100E65002BB8000` / Japan `01009DF004CBC000`). Цикл разработки и тестирования использует эмулятор **NeXium** под Windows с собственными дампами пользователя.

Целевые требования для разработки и (в будущем) запуска сборщика:

| Требование | Подробности |
| --- | --- |
| **.NET 11 SDK** | Нужен для планируемого хоста на C#, библиотек и тестов. В `global.json` сейчас закреплён SDK `11.0.101` с переходом вперёд в пределах feature band. |
| **Git** | Нужен для клонирования репозитория и инициализации сабмодуля `external/Switch-Smapi`. |
| **Docker Desktop или WSL2** | Планируемая среда для Linux-контейнера с тулчейном devkitA64 / mono-nx, используемым при сборке полного NRO. |
| **Python 3** | Опционально — для вспомогательных скриптов и утилит, где это удобно. |
| **Своя игра и свои моды** | Легально полученная настольная установка Stardew Valley `1.6.15.x` и моды SMAPI, которые вы хотите встроить. |
| **Опциональные цели тестирования** | Switch с CFW для проверки на реальном железе; запуск в эмуляторе — планируемый цикл разработки. |

---

<a id="planned-cli"></a>

## CLI

CLI `stardewmapi-nx` реализован в `src/StardewMAPI.Nx.Cli` и работает на .NET 11:

```bash
stardewmapi-nx doctor
stardewmapi-nx game inspect --path "<путь-к-Stardew-Valley>" --mods "<путь-к-модам>" --json
stardewmapi-nx mods inspect --mods "<путь-к-модам>"
stardewmapi-nx plugin list
stardewmapi-nx plugin probe switch-smapi --switch-smapi-bin "<папка-с-DLL-совместимости>"
stardewmapi-nx plan --game "<путь-к-Stardew-Valley>" --mods "<путь-к-модам>" --renderer vulkan
stardewmapi-nx build --game "<путь-к-Stardew-Valley>" --mods "<путь-к-модам>" --output ./stardewmapi-workspace --renderer vulkan [--dry-run]
```

| Команда | Назначение | Статус |
| --- | --- | --- |
| `doctor` | Проверка .NET, Docker/WSL2, submodule, опционального пути к игре | Реализовано |
| `game inspect` / `inspect` | Валидация десктопной папки игры, версии и файлов; скан манифестов модов | Реализовано (ядро валидации в `StardewMAPI.Nx.Core`) |
| `mods inspect` | Скан корней модов на `manifest.json`, подсчёт модов/контент-паков | Реализовано (полное разрешение зависимостей — в `Core`) |
| `plugin list` / `plugin probe` | Просмотр и проба встроенного embedded-плагина `Switch-Smapi` | Реализовано |
| `plan` | Read-only план сборки из вкладов плагинов | Реализовано |
| `build` | Генерация `build-plan.json`, stage-скриптов (`prepare/patch/aot/link/package`) и каркаса output; полные AOT/link-стадии подключаются через скрипты в `scripts/` | Каркас реализован; стадии AOT/link в процессе |
| `version`, `help` | Версия и справка | Реализовано |

Моды вшиваются на этапе сборки: изменение набора модов всегда означает сборку нового NRO.

---

<a id="layout"></a>
<a id="layout"></a>

## Структура репозитория

Целевая структура; каталоги пока служат каркасом, а проекты и скрипты появятся по мере выполнения этапов:

```text
StardewMAPI-nx/
├── README.md · README.ru.md · README.uk.md · README.zh.md
├── LICENSE                              # MIT
├── THIRD_PARTY_NOTICES.md
├── global.json                          # фиксация версии .NET 11 SDK
├── src/
│   ├── Directory.Build.props
│   ├── StardewMAPI.Nx.Cli/              # хост CLI (планируется)
│   ├── StardewMAPI.Nx.Core/             # поиск игры, валидация, разрешение модов (планируется)
│   ├── StardewMAPI.Nx.Analyzer/         # статический анализ совместимости IL (планируется)
│   └── StardewMAPI.Nx.Plugins.*/        # хост плагинов + адаптер SwitchSmapi (планируется)
├── tests/                               # модульные и интеграционные тесты (планируется)
├── docs/
│   ├── ARCHITECTURE.md                  # подробная архитектура
│   ├── research/                        # исследования тулчейна и среды выполнения (планируется)
│   ├── plans/
│   └── superpowers/specs/
├── scripts/                             # скрипты-обёртки хоста и сборки (планируется)
├── tools/                               # вспомогательные утилиты тулчейна и упаковки (планируется)
└── external/
    └── Switch-Smapi/                    # git-сабмодуль — встроенный плагин
```

Подробности о зонах ответственности, потоках данных и ограничениях — в [`docs/ARCHITECTURE.md`](docs/ARCHITECTURE.md).

---

<a id="getting-started"></a>

## Начало работы

```bash
# Клонирование с embedded-submodule Switch-Smapi
git clone --recurse-submodules https://github.com/DreadLord025/StardewMAPI-nx.git
cd StardewMAPI-nx
git submodule update --init --recursive

# Сборка и тесты .NET 11 solution
dotnet build StardewMAPI-nx.sln --configuration Release
dotnet test StardewMAPI-nx.sln --configuration Release --no-build

# Запуск CLI
dotnet run --project src/StardewMAPI.Nx.Cli -- doctor
dotnet run --project src/StardewMAPI.Nx.Cli -- game inspect --path "C:\Program Files (x86)\Steam\steamapps\common\Stardew Valley"
```

Smoke NRO из `native/smoke` собирается через Docker и запускается в NeXium:

```bash
bash native/smoke/build.sh
"C:\Users\DreadLord\Downloads\nexium-windows-x86_64\nexium.exe" native/smoke/out/stardewmapi-smoke.nro
```

Mono AOT hello-world NRO в `native/hello` собирается в закреплённом образе тулчейна и загружается в NeXium (проверено; см. `docs/research/hello-aot-nro.md`):

```bash
bash native/hello/build.sh
```

Полная генерация Stardew-NRO (Mono AOT + MonoGame DesktopVK/NVK) ещё в процессе — см. `docs/research/` и `docs/plans/`.

---

<a id="license"></a>

## Лицензия

StardewMAPI-nx распространяется по лицензии **[MIT License](LICENSE)** (Copyright © 2026 DreadLord025).

**Почему MIT?**

- **Простая и разрешительная.** Любой может изучать, изменять и распространять сборщик и патчи среды выполнения при условии сохранения атрибуции и текста лицензии.
- **Подходит для homebrew-стека.** Хорошо сочетается с открытыми компонентами, на которых строится проект (`mono-nx`, MonoGame, Mesa/NVK, SDL2, FAudio, libnx), и с форком Switch-Smapi под MIT.
- **Удобна для участников.** Короткая и понятная лицензия упрощает участие и эксперименты.

Лицензия MIT распространяется **только на оригинальный код и документацию этого репозитория**. Сторонние компоненты сохраняют собственные лицензии; в частности, вендоренные исходники upstream SMAPI в сабмодуле распространяются по LGPL-3.0. Перед распространением собранных бинарников ознакомьтесь с [`THIRD_PARTY_NOTICES.md`](THIRD_PARTY_NOTICES.md). Это не юридическая консультация.

Лицензия **не предоставляет** никаких прав на Stardew Valley, сторонние моды, ПО Nintendo, консольные ключи или дампы игр. Вам необходимо использовать собственную легально полученную копию игры.

---

<a id="docs"></a>

## Документация

- [Архитектура](docs/ARCHITECTURE.md) — конвейер сборки, стек среды выполнения, граница встроенного плагина и риски.
- [Уведомления о сторонних компонентах](THIRD_PARTY_NOTICES.md) — компоненты, статус лицензий и ссылки на исходники.
- [Системный дизайн](docs/superpowers/specs/2026-12-19-stardewmapi-nx-design.md) — цели, что не входит в проект, и ограничения.
- [Первоначальный план](docs/plans/2026-12-19-initial-plan.md) — пошаговый список задач по этапам.
- [Заметки исследований](docs/research/) — планируемые исследования тулчейна, среды выполнения и ресурсов.
- [Switch-Smapi](https://github.com/DreadLord025/Switch-Smapi) — форк со встроенным слоем совместимости.

---

<a id="credits"></a>

## Благодарности, авторы и отказ от ответственности

StardewMAPI-nx существует благодаря труду многих людей и сообществ. **Особая благодарность всем оригинальным авторам:**

- **Эрику «ConcernedApe» Барону** и команде Stardew Valley — за создание Stardew Valley.
- **Pathoschild и контрибьюторам SMAPI** — за оригинальный Stardew Modding API, его тулкит, документацию и экосистему модов.
- **jackson-72811** — за оригинальный проект Switch-Smapi, с которого начался этот порт.
- **Sickhead Games** — за консольные порты MonoGame и BRUTE (официальная Switch-сборка Stardew Valley скомпилирована BRUTE; наш проект не использует их проприетарные инструменты).
- **Команде MonoGame** — за открытый фреймворк и бэкенд DesktopVK/Vulkan.
- **Команде Atmosphere-NX и UltraNX (redraz)** — за кастомную прошивку и homebrew-экосистему, благодаря которым возможно это исследование.
- **devkitPro, libnx, switch-tools, Mesa / NVK, SDL2 и FAudio** — за открытый homebrew-тулчейн.
- **Andreas Pardeike (pardeike) и контрибьюторам Harmony / MonoMod** — за патчинг в рантайме.
- **exelix11 (mono-nx) и JohnUzoka (mono-nx / terrabuilder-nx)** — за доказательство, что .NET-игры можно запускать на Switch homebrew через Mono AOT.
- **StardewModders (mod-reference-assemblies)** — за публичные reference-сборки для сборки проекта.
- **Разработчикам эмулятора NeXium** — за открытый эмулятор Switch, используемый в нашем тестовом цикле.
- Всем авторам модов, тестерам и контрибьюторам в сообществах Stardew Valley и Nintendo Switch homebrew.

**Форк Switch-Smapi**, подключённый здесь как git-submodule, изначально создавался для Nintendo Switch V2 (Mariko) на HOS 23.6.0 / UltraNX 3.1 R4 и был специально переработан для StardewMAPI-nx как встраиваемый плагин (слой совместимости SMAPI 4.5.2 и семантика загрузки модов, а не только Atmosphere-бутстрап).

**Отказ от ответственности:** Stardew Valley — товарный знак соответствующих правообладателей. Nintendo Switch — товарный знак Nintendo. StardewMAPI-nx **не связан, не спонсируется и не одобряется** ConcernedApe, командой SMAPI, Sickhead Games, Nintendo или devkitPro. Инструмент не содержит и не поддерживает проприетарные SDK, утёкшее ПО, файлы игры или обход лицензий. Вы должны использовать собственную легально приобретённую копию игры; распространение файлов игры или пересобранных бинарников запрещено.
