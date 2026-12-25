[English](README.md) | **Русский** | [Українська](README.uk.md) | [中文](README.zh.md)

<div align="center">

# StardewMAPI-nx

**Офлайн-сборщик homebrew-приложения для Nintendo Switch из вашей собственной настольной копии Stardew Valley и ваших модов SMAPI — всё скомпилировано заранее, без JIT, на открытом стеке Vulkan.**

[![Status](https://img.shields.io/badge/status-early%20preview-F59E0B?style=for-the-badge)](#roadmap)
[![License](https://img.shields.io/badge/license-MIT-22C55E?style=for-the-badge)](LICENSE)
[![Host](https://img.shields.io/badge/host-Windows%20%7C%20Linux%20%7C%20macOS-3B82F6?style=for-the-badge)](#quick-start)
[![Target](https://img.shields.io/badge/target-Switch%20homebrew-E11D48?style=for-the-badge)](#how-it-works)

</div>

StardewMAPI-nx — независимый исследовательский homebrew-проект для личного использования. Он никак не затрагивает официальную версию из eShop и не содержит файлов игры, бинарников модов или консольных ключей: вы предоставляете собственную легально купленную настольную игру, свои моды и свою консоль. Сборки существуют только с SMAPI: игра и поддерживаемый набор модов компилируются вместе в один образ.

<a id="features"></a>

## Что это даёт

### Моды без JIT: запекание и компиляция заранее

В homebrew-приложении для Switch нет JIT и интерпретатора, поэтому игру и моды нужно компилировать заранее. Сборщик статически анализирует каждый мод, применяет поддерживаемые патчи Harmony и API-прокси на этапе сборки, запекает набор модов вместе с SMAPI без JIT в образ и компилирует всё под процессор консоли. Модули компилируются через LLVM для лучшего нативного кода; если LLVM-бэкенд Mono не может собрать конкретный модуль, он автоматически переключается на стандартный бэкенд Mono AOT — модуль всё равно полностью скомпилирован заранее, без JIT. Моды после этого работают с нативной скоростью — плата за это в том, что смена набора модов требует пересборки.

### Графика: Vulkan через Mesa NVK

Настольная игра рисует через MonoGame, чей нативный Vulkan-бэкенд хорошо подходит для статической сборки с компиляцией заранее; homebrew-порт SDL2 предлагает только OpenGL ES, что означало бы замену рендерера. Открытый драйвер NVK из Mesa даёт консоли полноценную реализацию Vulkan с выводом через системную поверхность дисплея, поэтому игра сохраняет свой настольный путь рендеринга на полностью открытых компонентах, без проприетарного графического API.

### Вывод изображения: док, портативный режим и Full HD

Игра рисует интерфейс на фиксированном логическом холсте, а реальный вывод подстраивается под режим консоли: 1080p в доке, 720p в портативном режиме, при этом Full HD можно выбрать и в настройках игры. Переход между доком и портативным режимом определяется во время работы, и вывод следует за ним; окончательное масштабирование при необходимости выполняет системный композитор. В результате — чёткая картинка на телевизоре и согласованное масштабирование интерфейса во всех оконных режимах.

### Сохранения: типизированный формат и импорт официальных сохранений

Оригинальный путь сохранений — XML на рефлексии, который без JIT работает медленно. Вместо него сборщик генерирует типизированный сериализатор для модели сохранения, включая типы из модов, и хранит сохранения как сжатый JSON с поэтапным параллельным декодированием: чтение данных, применение изменений и запись разделены на шаги, а самые тяжёлые части декодируются параллельно. Сохранения читаются и пишутся заметно быстрее и остаются читаемыми. Старые XML-сохранения по-прежнему загружаются, а сводка для меню загрузки остаётся в XML. Официальные сохранения Switch импортируются только для чтения при запуске из данных сохранений консоли или из папки с резервной копией; в консоль ничего не записывается, экспорт обратно не реализован.

### Быстрее загрузка и кадры

Ассеты предзагружаются и распаковываются в фоне, пока открыт титульный экран, декодированные данные кэшируются и переиспользуются, а самые тяжёлые шаги загрузки распределяются по простаивающим ядрам консоли. Обычные файлы контента можно заранее пересжать в LZ4 (по умолчанию выключено): это меняет примерно на 20% больший размер пакета контента на заметно более быстрое декодирование — XNB декодируются примерно на 18% быстрее, первая загрузка — примерно на 8% быстрее, а перезагрузка и геймплей остаются в пределах погрешности. В кадре оптимизированы горячие пути пакетной отрисовки спрайтов и среды рендеринга (кэш дескрипторов и буферов, пакетная загрузка, меньше аллокаций на отрисовку), а встроенные счётчик FPS и профилировщик кадров помогают измерить результат.

### Интеграция со Switch

- **Системная клавиатура:** каждое игровое текстовое поле открывает собственную экранную клавиатуру Switch вместо настольной.
- **Глифы контроллера:** подсказки показывают глифы кнопок Switch с метками, переназначенными под физическую раскладку консоли; сама графика уже есть в настольном контенте, а дополнительный оверлей можно собрать из собственного дампа.
- **Звук и вибрация:** музыка и звуки XACT работают через FAudio на SDL2, а HD-вибрация использует HID-вибрацию консоли.

### GUI и CLI

У одного и того же офлайн-конвейера три интерфейса: кроссплатформенный инструмент командной строки (`stardewmapi-nx`) с проверкой окружения, статическим анализом модов, планом сборки и сборкой одной командой; настольное Windows-приложение-сборщик (WPF); и кроссплатформенный Builder на Avalonia, который поставляется как однофайловые релизные бинарники для Linux x64 и macOS arm64/x64 (тот же бинарник запускает и команды CLI). Оба GUI используют одни и те же параметры, предварительные проверки, автоматическую установку инструментов и живой цветной лог по статусам.

### Раскладка на SD-карте

Все рабочие данные лежат в одной папке рядом с NRO — `/switch/StardewMAPI-nx/`: сохранения и конфигурация в `home/`, моды и данные SMAPI из сборки, логи лаунчера, временные файлы и импортированные официальные сохранения. Больше ничего не разбросано по карте, а данные старых раскладок не переносятся.

<a id="how-it-works"></a>

## Как это работает

1. **Подготовка** — проверка настольной папки игры и модов, затем копирование входных данных в рабочую папку вне репозитория.
2. **Патчинг** — переписывание IL игры под консоль: заглушки настольных сервисов, ввод текста через системную клавиатуру, выбор глифов Switch, регистрация запечённых читателей контента, выбор корня контента и подмена на совместимую сборку MonoGame.
3. **Запекание** — анализ модов, офлайн-применение поддерживаемых патчей Harmony, генерация API-прокси и каталога запечённых модов, сборка no-JIT SMAPI, управляемого декодера контента модов и модов в одну входную сборку.
4. **AOT** — удаление неиспользуемого кода и компиляция игры, среды выполнения, SMAPI и модов заранее под процессор консоли; для горячего кода можно включить бэкенд LLVM и дедупликацию дженериков, чтобы уменьшить результат.
5. **Компоновка** — нативный лаунчер, среда выполнения Mono, графические и звуковые библиотеки и скомпилированные объекты собираются в homebrew NRO. Необязательный этап упаковки собирает неподписанный homebrew NSP со встроенным контентом и иконкой.

Все этапы выполняются офлайн; тяжёлые этапы идут внутри контейнеризованного тулчейна, поэтому на хосте нужны только CLI и Docker. На консоли небольшой нативный лаунчер готовит окружение, при необходимости импортирует официальное сохранение и запускает заранее скомпилированную среду выполнения.

<a id="quick-start"></a>

## Быстрый старт

**Требования:** хост Windows, Linux или macOS (Docker для Linux-тулчейна), .NET SDK, Git с сабмодулями, собственная настольная копия Stardew Valley 1.6.x, ваши моды и `prod.keys` с вашей консоли — только для сборки NSP. Однофайловые сборки для Linux и macOS сами устанавливают нужные инструменты (см. [Linux](#linux) и [macOS](#macos)).

```bash
# One-time: build the toolchain image, then build a modded NSP
# (drop --nsp/--keys for an SD card NRO package)
bash scripts/docker/build_release_sdk_image.sh
dotnet run --project src/StardewMAPI.Nx.Cli -- build \
  --game-dir "/path/to/Stardew Valley" \
  --mods-dir "/path/to/Mods" \
  --workdir "$HOME/.cache/stardewmapi-nx" \
  --out-dir "$HOME/.cache/stardewmapi-nx/out" \
  --nsp --keys "/path/to/prod.keys"
```

- `stardewmapi-nx doctor` проверяет готовность хоста, а `--help` выводит все опции.
- Кроссплатформенный GUI: скачайте `stardewmapi-nx-linux-x64` или `stardewmapi-nx-macos-arm64`/`-x64` и запустите бинарник без аргументов — откроется окно Builder; тот же бинарник с подкомандой (`doctor`, `build ...`, `provision`) запускает CLI.
- GUI для Windows: соберите `src/StardewMAPI.Nx.Gui/StardewMAPI.Nx.Gui.csproj` (или `src/StardewMAPI.Nx.Gui.Avalonia/StardewMAPI.Nx.Gui.Avalonia.csproj` для кроссплатформенного GUI на любой ОС) и запустите `StardewMAPI.nx.Builder.exe` из папки сборки.
- Установка: установите `.nsp` через DBI (MTP) на консоли с CFW или скопируйте `sdcard/` (NRO и папку `/switch/StardewMAPI-nx/`) на SD-карту и запустите NRO из hbmenu в режиме full-memory/title-takeover. Логи пишутся в `/switch/StardewMAPI-nx/logs/`.

<a id="linux"></a>

### Linux

Скачайте однофайловый релизный бинарник `stardewmapi-nx-linux-x64` (отдельные .NET и файлы полезной нагрузки не нужны), сделайте его исполняемым и запустите без аргументов — откроется Builder GUI:

```bash
chmod +x stardewmapi-nx-linux-x64
./stardewmapi-nx-linux-x64            # открывает Builder GUI (окно Avalonia)
```

В GUI те же поля и кнопки, что и в Windows Builder: папка игры, папка модов, папка вывода и рабочая папка, тип вывода (однофайловый NSP или SD-пакет), режим AOT (Fast/Optimized), быстрые JSON-сохранения, опциональная перекодировка XNB LZX -> LZ4 (по умолчанию выключена), генерация ContentReaders, свежая подготовка, режим Docker, метаданные NSP (prod.keys, title ID, название, иконка JPEG 256x256), тема (System/Light/Dark), расширенные переопределения (link inputs, образ Docker, путь к CLI, корень репозитория), **Run preflight**, **Build**, **Cancel build**, **Open output folder**, **Open stage logs**, **Copy output path**, чипы прогресса этапов, список preflight со строками OK/WARN/FAIL/SKIP и подсказками исправлений и живой лог-терминал.

Тот же бинарник является и CLI: передайте подкоманду, и он запустит встроенный CLI с распакованным рантаймом:

```bash
./stardewmapi-nx-linux-x64 doctor
./stardewmapi-nx-linux-x64 provision           # явная установка инструментов (алиас: setup)
./stardewmapi-nx-linux-x64 build \
  --game-dir "/path/to/Stardew Valley" \
  --mods-dir "/path/to/Mods" \
  --workdir "$HOME/.cache/stardewmapi-nx" \
  --out-dir "$HOME/.cache/stardewmapi-nx/out" \
  --nsp --keys "/path/to/prod.keys"
./stardewmapi-nx-linux-x64 --help
```

- Бинарник несёт внутри себя весь конвейер сборки и обычный CLI-бинарник и при первом использовании распаковывает их в `~/.local/share/StardewMAPI-nx/runtime/<hash>/` (`$XDG_DATA_HOME/StardewMAPI-nx/`, если переменная задана); следующие запуски переиспользуют распакованную копию. `--help`, `version` и скрытый ключ `--extract-runtime <dir>` обрабатываются самим бинарником без распаковки.
- **Run preflight** и **Build** в GUI (а также `doctor`/`build`/`provision` в CLI) проверяют хост и автоматически скачивают/настраивают недостающие инструменты в `~/.local/share/StardewMAPI-nx/tools/`: портативные .NET SDK 11.0.101, Python 3, rootless-движок контейнеров (уже установленные Docker/Podman или портативный Podman, если движка нет) и образ `stardewmapi-nx-toolchain:20260219-rel3-sdk-net10` (собирается через `scripts/docker/build_release_sdk_image.sh`). В логе явно написано, чего не хватает (`provision: missing: ...`), что это будет скачано и настроено автоматически, куда устанавливается (портативный каталог пользователя, удалите его для отката), URL источника и контрольная сумма, а также прогресс скачивания/проверки/установки; после этого список preflight обновляется с учётом установленных инструментов. **Build** запускает ту же установку перед сборкой. `STARDEWMAPI_NX_NO_PROVISION=1` (или `--no-provision` в CLI) отключает её; если провижининг CLI не завершился успешно, `doctor` всё равно выводит таблицу проверок, а `build` завершается с его кодом выхода.
- Входные данные по-прежнему ваши: папка Stardew Valley, моды, `prod.keys` для сборки NSP и движок контейнеров, реально запускающий контейнеры, для этапов `aot`/`link`/`nsp` (или `--no-docker` с нативным тулчейном). Если портативный rootless-движок не может запуститься на машине, в лог выводятся точные инструкции по ручной установке — команда не ждёт ввода.

<a id="macos"></a>

### macOS

Однофайловой сборке для macOS не нужны заранее установленные .NET SDK, Python или Docker. Скачайте `stardewmapi-nx-macos-arm64` (Apple Silicon) или `stardewmapi-nx-macos-x64` (Intel) и запустите бинарник без аргументов — откроется Builder GUI:

```bash
chmod +x stardewmapi-nx-macos-arm64
xattr -d com.apple.quarantine stardewmapi-nx-macos-arm64   # только если Gatekeeper блокирует ad-hoc подписанный бинарник
./stardewmapi-nx-macos-arm64                               # открывает Builder GUI
```

В GUI те же поля и кнопки, что в Windows Builder и Linux GUI: папки (игра, моды, вывод, рабочая), тип вывода (однофайловый NSP или SD-пакет), режим AOT (Fast/Optimized), быстрые JSON-сохранения, опциональная перекодировка XNB LZX -> LZ4 (по умолчанию выключена), генерация ContentReaders, свежая подготовка, режим Docker, метаданные NSP (prod.keys, title ID, название, иконка JPEG 256x256), тема (System/Light/Dark), расширенные переопределения, **Run preflight**, **Build**, **Cancel build**, **Open output folder**, **Open stage logs**, **Copy output path**, чипы этапов, строки preflight с OK/WARN/FAIL/SKIP и подсказками и живой лог-терминал. Тот же бинарник запускает CLI, если передать подкоманду:

```bash
./stardewmapi-nx-macos-arm64 doctor
./stardewmapi-nx-macos-arm64 provision
./stardewmapi-nx-macos-arm64 build \
  --game-dir "$HOME/Library/Application Support/Steam/steamapps/common/Stardew Valley" \
  --mods-dir "$HOME/Library/Application Support/Steam/steamapps/common/Stardew Valley/Mods" \
  --workdir "$HOME/.cache/stardewmapi-nx" \
  --out-dir "$HOME/.cache/stardewmapi-nx/out" \
  --nsp --keys "/path/to/prod.keys"
```

- При первом запуске GUI или CLI-команды бинарник распаковывает встроенный рантайм (конвейер сборки + встроенный CLI) в `~/Library/Application Support/StardewMAPI-nx/runtime/<hash>/`; `--help`, `version` и `--extract-runtime <dir>` обрабатываются без распаковки.
- **Run preflight** и **Build** в GUI (и `doctor`/`build`/`provision` в CLI) скачивают и настраивают недостающие портативные инструменты в `~/Library/Application Support/StardewMAPI-nx/tools/` или `~/Library/Application Support/StardewMAPI-nx/downloads/` (удалите эту папку, чтобы откатить): закреплённый .NET 11 SDK, Python 3 (только если `python3` отсутствует), Colima + Docker CLI через Homebrew, если демон Docker недоступен, и образ `stardewmapi-nx-toolchain:20260219-rel3-sdk-net10`. В логе явно написано, чего не хватает, что это будет скачано и настроено автоматически, куда устанавливается и с какой контрольной суммой; после этого список preflight обновляется. **Build** выполняет ту же установку перед сборкой.
- Шаги, требующие прав администратора или GUI (например, нет Homebrew: Docker Desktop `.dmg`), печатают точные команды/URL, а остальные проверки продолжаются. Повторить установку вручную: `./stardewmapi-nx-macos-arm64 provision` (`setup`); отключить автоматическую установку: `STARDEWMAPI_NX_NO_PROVISION=1`.
- Вы сами предоставляете только папку игры, моды и `prod.keys` для NSP; игровые данные в сборку не входят. Собрать бандлы из чекаута: `bash scripts/build_release_macos.sh`; подробности в [`docs/research/release-macos.md`](docs/research/release-macos.md).

<a id="roadmap"></a>

## Планы

- **Загрузка и частота кадров:** дальше распределять загрузку по простаивающим ядрам и оптимизировать горячие пути кадра для больших наборов модов.
- **Моды в масштабе:** десятки кодовых модов, транспайлеры и динамические патчи Harmony.
- **Дисплей и полировка:** проверка дока и портативного режима в работе, полировка GUI, финальные пересборки и релиз.
- **Фундамент среды выполнения:** переход с проверенного поколения .NET на актуальный .NET LTS (в обоих форках уже есть предварительный порт).

<a id="credits"></a>

## Особая благодарность

**Особая благодарность всем оригинальным авторам:**

- **Эрику «ConcernedApe» Барону** и команде Stardew Valley — за создание Stardew Valley.
- **Pathoschild и контрибьюторам SMAPI** — за SMAPI, его тулкит, документацию и экосистему модов.
- **jackson-72811** — за оригинальный проект Switch-Smapi, с которого начался этот порт.
- **Sickhead Games** — за консольные порты MonoGame и BRUTE (официальная сборка для Switch использует BRUTE; этот проект не использует их проприетарные инструменты).
- **Команде MonoGame** — за MonoGame и бэкенд DesktopVK/Vulkan.
- **Atmosphere-NX и UltraNX (redraz)** — за экосистему CFW/homebrew, использованную для проверки на железе.
- **devkitPro, libnx, switch-tools, Mesa / NVK, SDL2 и FAudio** — за открытый homebrew-тулчейн.
- **Andreas Pardeike (pardeike) и контрибьюторам Harmony / MonoMod** — за Harmony и патчинг в рантайме.
- **exelix11 (mono-nx, порт libnx для dotnet_runtime) и JohnUzoka (mono-nx / terrabuilder-nx)** — за доказательство, что .NET-игры могут работать в homebrew на Switch через Mono AOT; наши улучшения фундамента опубликованы как форки их работы ([`DreadLord025/mono-nx`](https://github.com/DreadLord025/mono-nx), [`DreadLord025/dotnet_runtime`](https://github.com/DreadLord025/dotnet_runtime)), см. [`docs/FORKS.md`](docs/FORKS.md).
- **pixelomer и zxkzxx** — за независимую работу по LLVM AOT и релизным сборкам mono-nx и за порт Stardew на Switch.
- **StardewModders, разработчикам эмулятора NeXium, rlaphoenix (hacBrewPack) и SciresM (hactool)** — за reference-сборки, открытый эмулятор Switch в цикле разработки и инструменты упаковки и проверки NSP.
- Всем авторам модов, тестерам и контрибьюторам в сообществах Stardew Valley и Switch homebrew.

**Форк Switch-Smapi** в [`external/Switch-Smapi`](external/Switch-Smapi) встроен как плагин (слой совместимости SMAPI без JIT, фасад `0Harmony`, семантика модов), а не как загрузчик Atmosphere.

<a id="docs"></a>

## Документация

- [Архитектура](docs/ARCHITECTURE.md) — компоненты, конвейер, стек среды выполнения, ограничения.
- [Форки и upstream-проекты](docs/FORKS.md) — опубликованные форки-основы, что изменено, ссылки на upstream.
- [Уведомления о сторонних компонентах](THIRD_PARTY_NOTICES.md) — лицензии и ссылки на upstream.
- [README сборочных скриптов](scripts/README.md) и [README GUI](src/StardewMAPI.Nx.Gui/README.md) — этапы, опции, манифесты и коды выхода; форма сборщика, проверки preflight и настройки.
- [Проектирование системы](docs/superpowers/specs/2026-12-19-stardewmapi-nx-design.md) и [журнал bring-up](docs/plans/2026-12-19-initial-plan.md) — исходное направление и история проверок на железе.
- Исследовательские заметки в [`docs/research/`](docs/research/):
  - **Среда выполнения, сборка и рендеринг:** [`monogame-vulkan.md`](docs/research/monogame-vulkan.md) · [`native-launcher.md`](docs/research/native-launcher.md) · [`mono-llvm-aot.md`](docs/research/mono-llvm-aot.md) · [`nsp-packaging.md`](docs/research/nsp-packaging.md)
  - **Моды и SMAPI:** [`smapi-nojit-implementation.md`](docs/research/smapi-nojit-implementation.md) · [`mod-bake-stage.md`](docs/research/mod-bake-stage.md) · [`transpiler-harmony.md`](docs/research/transpiler-harmony.md) · [`analyzer-gates.md`](docs/research/analyzer-gates.md) · [`mod-content-images.md`](docs/research/mod-content-images.md)
  - **Сохранения, загрузка и производительность:** [`save-format-design.md`](docs/research/save-format-design.md) · [`save-load-performance.md`](docs/research/save-load-performance.md) · [`switch-save-compat.md`](docs/research/switch-save-compat.md) · [`asset-load-perf.md`](docs/research/asset-load-perf.md) · [`multicore-parallelism.md`](docs/research/multicore-parallelism.md) · [`fps-hotpaths.md`](docs/research/fps-hotpaths.md)
  - **Возможности Switch:** [`docked-display.md`](docs/research/docked-display.md) · [`switch-osk.md`](docs/research/switch-osk.md) · [`switch-glyphs-overlay.md`](docs/research/switch-glyphs-overlay.md) · [`fps-counter.md`](docs/research/fps-counter.md)

<a id="license"></a>

## Лицензия и правовая информация

- **Лицензия проекта:** [MIT](LICENSE) (Copyright © 2026 DreadLord025). Сторонние компоненты сохраняют собственные лицензии — см. [`THIRD_PARTY_NOTICES.md`](THIRD_PARTY_NOTICES.md) и [`docs/FORKS.md`](docs/FORKS.md).
- **Без проприетарных материалов:** в этом репозитории и его релизах нет файлов и ассетов Stardew Valley, бинарников модов, Nintendo SDK, Sickhead BRUTE, консольных ключей (`prod.keys`/`title.keys`), прошивок или дампов. Вы должны владеть игрой и предоставить собственные входные данные и ключи; ключи доступны только для чтения и никогда не хранятся в репозитории.
- **Только homebrew:** неподписанным NSP нужна консоль с CFW/homebrew и патчами подписи. Проект предназначен для законного личного использования с принадлежащей вам игрой, а не для пиратства или распространения игрового контента. Stardew Valley и Nintendo Switch — товарные знаки соответствующих правообладателей; проект не связан с ConcernedApe, SMAPI, Sickhead Games, Nintendo или devkitPro и не одобрен ими.
