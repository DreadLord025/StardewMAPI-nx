[English](README.md) | [Русский](README.ru.md) | **Українська** | [中文](README.zh.md)

<div align="center">

# StardewMAPI-nx

**Офлайн-збирач homebrew-застосунку для Nintendo Switch з вашої власної настільної копії Stardew Valley та ваших модів SMAPI — усе скомпільовано наперед, без JIT, на відкритому стеку Vulkan.**

[![Status](https://img.shields.io/badge/status-early%20preview-F59E0B?style=for-the-badge)](#roadmap)
[![License](https://img.shields.io/badge/license-MIT-22C55E?style=for-the-badge)](LICENSE)
[![Host](https://img.shields.io/badge/host-Windows%20%7C%20Linux%20%7C%20macOS-3B82F6?style=for-the-badge)](#quick-start)
[![Target](https://img.shields.io/badge/target-Switch%20homebrew-E11D48?style=for-the-badge)](#how-it-works)

</div>

StardewMAPI-nx — незалежний дослідницький homebrew-проєкт для особистого використання. Він жодним чином не зачіпає офіційну версію з eShop і не містить файлів гри, бінарників модів чи консольних ключів: ви надаєте власну легально куплену настільну гру, свої моди та свою консоль. Збірки існують лише з SMAPI: гра й підтримуваний набір модів компілюються разом в один образ.

<a id="features"></a>

## Що це дає

### Моди без JIT: запікання та компіляція наперед

У homebrew-застосунку для Switch немає JIT та інтерпретатора, тому гру й моди потрібно компілювати наперед. Збирач статично аналізує кожен мод, застосовує підтримувані патчі Harmony та API-проксі на етапі збирання, запікає набір модів разом із SMAPI без JIT в образ і компілює все під процесор консолі. Модулі компілюються через LLVM для кращого нативного коду; якщо LLVM-бекенд Mono не може зібрати конкретний модуль, він автоматично переходить на стандартний бекенд Mono AOT — модуль усе одно повністю скомпільований наперед, без JIT. Моди після цього працюють із нативною швидкістю — платня за це в тому, що зміна набору модів потребує перезбирання.

### Графіка: Vulkan через Mesa NVK

Настільна гра малює через MonoGame, чий нативний Vulkan-бекенд добре пасує статичній збірці з компіляцією наперед; homebrew-порт SDL2 пропонує лише OpenGL ES, що означало б заміну рендерера. Відкритий драйвер NVK із Mesa дає консолі повноцінну реалізацію Vulkan із виводом через системну поверхню дисплея, тож гра зберігає свій настільний шлях рендерингу на цілком відкритих компонентах, без пропрієтарного графічного API.

### Вивід зображення: док, портативний режим і Full HD

Гра малює інтерфейс на фіксованому логічному полотні, а реальний вивід підлаштовується під режим консолі: 1080p у доці, 720p у портативному режимі, при цьому Full HD можна вибрати й у налаштуваннях гри. Перехід між доком і портативним режимом визначається під час роботи, і вивід іде за ним; остаточне масштабування за потреби виконує системний композитор. У результаті — чітка картинка на телевізорі та узгоджене масштабування інтерфейсу в усіх віконних режимах.

### Збереження: типізований формат та імпорт офіційних збережень

Оригінальний шлях збережень — XML на рефлексії, який без JIT працює повільно. Замість нього збирач генерує типізований серіалізатор для моделі збереження, включно з типами з модів, і зберігає збереження як стиснутий JSON із поетапним паралельним декодуванням: читання даних, застосування змін і запис розділені на кроки, а найважчі частини декодуються паралельно. Збереження читаються й пишуться помітно швидше та лишаються читабельними. Старі XML-збереження досі завантажуються, а зведення для меню завантаження лишається в XML. Офіційні збереження Switch імпортуються лише для читання під час запуску з даних збережень консолі або з папки з резервною копією; у консоль нічого не записується, експорт назад не реалізовано.

### Швидше завантаження та кадри

Ассети попередньо завантажуються й розпаковуються у фоні, поки відкритий титульний екран, декодовані дані кешуються й перевикористовуються, а найважчі кроки завантаження розподіляються по простоюючих ядрах консолі. Звичайні файли контенту можна заздалегідь перестиснути в LZ4 (типово вимкнено): це змінює приблизно на 20% більший розмір пакета контенту на помітно швидше декодування — XNB декодуються приблизно на 18% швидше, перше завантаження — приблизно на 8% швидше, а перезавантаження й геймплей залишаються в межах похибки. У кадрі оптимізовано гарячі шляхи пакетного малювання спрайтів і середовища рендерингу (кеш дескрипторів і буферів, пакетне завантаження, менше алокацій на малювання), а вбудовані лічильник FPS і профілювальник кадрів допомагають виміряти результат.

### Інтеграція зі Switch

- **Системна клавіатура:** кожне ігрове текстове поле відкриває власну екранну клавіатуру Switch замість настільної.
- **Гліфи контролера:** підказки показують гліфи кнопок Switch із мітками, перепризначеними під фізичне розташування консолі; сама графіка вже є в настільному контенті, а додатковий оверлей можна зібрати з власного дампу.
- **Звук і вібрація:** музика та звуки XACT працюють через FAudio на SDL2, а HD-вібрація використовує HID-вібрацію консолі.

### GUI та CLI

В одного й того самого офлайн-конвеєра три інтерфейси: кросплатформний інструмент командного рядка (`stardewmapi-nx`) з перевіркою оточення, статичним аналізом модів, планом збирання та збиранням однією командою; настільний Windows-застосунок-збирач (WPF); і кросплатформний Builder на Avalonia, який постачається як однофайлові релізні бінарники для Linux x64 та macOS arm64/x64 (той самий бінарник запускає й команди CLI). Обидва GUI використовують ті самі параметри, попередні перевірки, автоматичне встановлення інструментів і живий кольоровий лог за статусами.

### Розкладка на SD-картці

Усі робочі дані лежать в одній папці поруч із NRO — `/switch/StardewMAPI-nx/`: збереження та конфігурація в `home/`, моди й дані SMAPI зі збирання, логи лаунчера, тимчасові файли та імпортовані офіційні збереження. Більше нічого не розкидано по картці, а дані старих розкладок не переносяться.

<a id="how-it-works"></a>

## Як це працює

1. **Підготовка** — перевірка настільної папки гри та модів, потім копіювання вхідних даних у робочу папку поза репозиторієм.
2. **Патчинг** — переписування IL гри під консоль: заглушки настільних сервісів, введення тексту через системну клавіатуру, вибір гліфів Switch, реєстрація запечених читачів контенту, вибір кореня контенту та підміна на сумісне збирання MonoGame.
3. **Запікання** — аналіз модів, офлайн-застосування підтримуваних патчів Harmony, генерація API-проксі та каталогу запечених модів, збирання no-JIT SMAPI, керованого декодера контенту модів і модів в одну вхідну збірку.
4. **AOT** — видалення невикористовуваного коду й компіляція гри, середовища виконання, SMAPI та модів наперед під процесор консолі; для гарячого коду можна увімкнути бекенд LLVM і дедуплікацію дженериків, щоб зменшити результат.
5. **Компонування** — нативний лаунчер, середовище виконання Mono, графічні та звукові бібліотеки й скомпільовані об'єкти збираються в homebrew NRO. Необов'язковий етап пакування збирає непідписаний homebrew NSP із вбудованим контентом та іконкою.

Усі етапи виконуються офлайн; важкі етапи йдуть усередині контейнеризованого тулчейну, тож на хості потрібні лише CLI та Docker. На консолі невеликий нативний лаунчер готує оточення, за потреби імпортує офіційне збереження та запускає скомпільоване наперед середовище виконання.

<a id="quick-start"></a>

## Швидкий старт

**Вимоги:** хост Windows, Linux або macOS (Docker для Linux-тулчейну), .NET SDK, Git із сабмодулями, власна настільна копія Stardew Valley 1.6.x, ваші моди та `prod.keys` з вашої консолі — лише для збирання NSP. Однофайлові збірки для Linux і macOS самі встановлюють потрібні інструменти (див. [Linux](#linux) і [macOS](#macos)).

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

- `stardewmapi-nx doctor` перевіряє готовність хоста, а `--help` виводить усі опції.
- Кросплатформний GUI: завантажте `stardewmapi-nx-linux-x64` або `stardewmapi-nx-macos-arm64`/`-x64` і запустіть бінарник без аргументів — відкриється вікно Builder; той самий бінарник із підкомандою (`doctor`, `build ...`, `provision`) запускає CLI.
- GUI для Windows: зберіть `src/StardewMAPI.Nx.Gui/StardewMAPI.Nx.Gui.csproj` (або `src/StardewMAPI.Nx.Gui.Avalonia/StardewMAPI.Nx.Gui.Avalonia.csproj` для кросплатформного GUI на будь-якій ОС) і запустіть `StardewMAPI.nx.Builder.exe` із папки збирання.
- Встановлення: встановіть `.nsp` через DBI (MTP) на консолі з CFW або скопіюйте `sdcard/` (NRO та папку `/switch/StardewMAPI-nx/`) на SD-картку й запустіть NRO із hbmenu у режимі full-memory/title-takeover. Логи пишуться в `/switch/StardewMAPI-nx/logs/`.

<a id="linux"></a>

### Linux

Завантажте однофайловий релізний бінарник `stardewmapi-nx-linux-x64` (окремі .NET і файли корисного навантаження не потрібні), зробіть його виконуваним і запустіть без аргументів — відкриється Builder GUI:

```bash
chmod +x stardewmapi-nx-linux-x64
./stardewmapi-nx-linux-x64            # відкриває Builder GUI (вікно Avalonia)
```

У GUI ті самі поля й кнопки, що у Windows Builder: тека гри, тека модів, тека виводу й робоча тека, тип виводу (однофайловий NSP або SD-пакет), режим AOT (Fast/Optimized), швидкі JSON-збереження, опційна перекодировка XNB LZX -> LZ4 (типово вимкнена), генерація ContentReaders, свіжа підготовка, режим Docker, метадані NSP (prod.keys, title ID, назва, іконка JPEG 256x256), тема (System/Light/Dark), розширені перевизначення (link inputs, образ Docker, шлях до CLI, корінь репозиторію), **Run preflight**, **Build**, **Cancel build**, **Open output folder**, **Open stage logs**, **Copy output path**, чипи прогресу етапів, список preflight зі рядками OK/WARN/FAIL/SKIP і підказками виправлень та живий лог-термінал.

Той самий бінарник є й CLI: передайте підкоманду, і він запустить вбудований CLI з розпакованим рантаймом:

```bash
./stardewmapi-nx-linux-x64 doctor
./stardewmapi-nx-linux-x64 provision           # явне встановлення інструментів (аліас: setup)
./stardewmapi-nx-linux-x64 build \
  --game-dir "/path/to/Stardew Valley" \
  --mods-dir "/path/to/Mods" \
  --workdir "$HOME/.cache/stardewmapi-nx" \
  --out-dir "$HOME/.cache/stardewmapi-nx/out" \
  --nsp --keys "/path/to/prod.keys"
./stardewmapi-nx-linux-x64 --help
```

- Бінарник містить увесь конвеєр збирання та звичайний CLI-бінарник і при першому використанні розпаковує їх у `~/.local/share/StardewMAPI-nx/runtime/<hash>/` (`$XDG_DATA_HOME/StardewMAPI-nx/`, якщо змінна задана); наступні запуски повторно використовують розпаковану копію. `--help`, `version` і прихований ключ `--extract-runtime <dir>` обробляються самим бінарником без розпакування.
- **Run preflight** і **Build** у GUI (а також `doctor`/`build`/`provision` у CLI) перевіряють хост і автоматично завантажують/налаштовують відсутні інструменти в `~/.local/share/StardewMAPI-nx/tools/`: портативні .NET SDK 11.0.101, Python 3, rootless-рушій контейнерів (наявні Docker/Podman або портативний Podman, якщо рушія немає) та образ `stardewmapi-nx-toolchain:20260219-rel3-sdk-net10` (збирається через `scripts/docker/build_release_sdk_image.sh`). У лозі явно написано, чого бракує (`provision: missing: ...`), що це буде завантажено й налаштовано автоматично, куди встановлюється (портативний каталог користувача, видаліть його для відкату), URL джерела й контрольна сума, а також прогрес завантаження/перевірки/встановлення; після цього список preflight оновлюється з урахуванням встановлених інструментів. **Build** запускає те саме встановлення перед збиранням. `STARDEWMAPI_NX_NO_PROVISION=1` (або `--no-provision` у CLI) вимикає її; якщо провіжинінг CLI не завершився успішно, `doctor` все одно друкує таблицю перевірок, а `build` завершується з його кодом виходу.
- Вхідні дані й далі ваші: тека Stardew Valley, моди, `prod.keys` для збирання NSP і рушій контейнерів, який реально запускає контейнери, для етапів `aot`/`link`/`nsp` (або `--no-docker` із нативним тулчейном). Якщо портативний rootless-рушій не може запуститися на машині, у лог виводяться точні інструкції з ручного встановлення — команда не чекає на введення.

<a id="macos"></a>

### macOS

Однофайловій збірці для macOS не потрібні заздалегідь встановлені .NET SDK, Python чи Docker. Завантажте `stardewmapi-nx-macos-arm64` (Apple Silicon) або `stardewmapi-nx-macos-x64` (Intel) і запустіть бінарник без аргументів — відкриється Builder GUI:

```bash
chmod +x stardewmapi-nx-macos-arm64
xattr -d com.apple.quarantine stardewmapi-nx-macos-arm64   # лише якщо Gatekeeper блокує ad-hoc підписаний бінарник
./stardewmapi-nx-macos-arm64                               # відкриває Builder GUI
```

У GUI ті самі поля й кнопки, що у Windows Builder і Linux GUI: теки (гра, моди, вивід, робоча), тип виводу (однофайловий NSP або SD-пакет), режим AOT (Fast/Optimized), швидкі JSON-збереження, опційна перекодировка XNB LZX -> LZ4 (типово вимкнена), генерація ContentReaders, свіжа підготовка, режим Docker, метадані NSP (prod.keys, title ID, назва, іконка JPEG 256x256), тема (System/Light/Dark), розширені перевизначення, **Run preflight**, **Build**, **Cancel build**, **Open output folder**, **Open stage logs**, **Copy output path**, чипи етапів, рядки preflight з OK/WARN/FAIL/SKIP і підказками та живий лог-термінал. Той самий бінарник запускає CLI, якщо передати підкоманду:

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

- Під час першого запуску GUI або CLI-команди бінарник розпаковує вбудований рантайм (конвеєр збирання + вбудований CLI) у `~/Library/Application Support/StardewMAPI-nx/runtime/<hash>/`; `--help`, `version` і `--extract-runtime <dir>` обробляються без розпакування.
- **Run preflight** і **Build** у GUI (і `doctor`/`build`/`provision` у CLI) завантажують і налаштовують відсутні портативні інструменти в `~/Library/Application Support/StardewMAPI-nx/tools/` або `~/Library/Application Support/StardewMAPI-nx/downloads/` (видаліть цю папку, щоб відкотити): закріплений .NET 11 SDK, Python 3 (лише якщо `python3` відсутній), Colima + Docker CLI через Homebrew, якщо демон Docker недоступний, і образ `stardewmapi-nx-toolchain:20260219-rel3-sdk-net10`. У лозі явно написано, чого бракує, що це буде завантажено й налаштовано автоматично, куди встановлюється і з якою контрольною сумою; після цього список preflight оновлюється. **Build** виконує те саме встановлення перед збиранням.
- Кроки, що потребують прав адміністратора або GUI (наприклад, немає Homebrew: Docker Desktop `.dmg`), друкують точні команди/URL, а решта перевірок триває. Повторити встановлення вручну: `./stardewmapi-nx-macos-arm64 provision` (`setup`); вимкнути автоматичне встановлення: `STARDEWMAPI_NX_NO_PROVISION=1`.
- Ви самі надаєте лише папку гри, моди та `prod.keys` для NSP; ігрові дані до збірки не входять. Зібрати бандли з чекауту: `bash scripts/build_release_macos.sh`; деталі в [`docs/research/release-macos.md`](docs/research/release-macos.md).

<a id="roadmap"></a>

## Плани

- **Завантаження та частота кадрів:** далі розподіляти завантаження по простоюючих ядрах і оптимізувати гарячі шляхи кадру для більших наборів модів.
- **Моди в масштабі:** десятки кодових модів, транспайлери та динамічні патчі Harmony.
- **Дисплей і полірування:** перевірка дока й портативного режиму в роботі, полірування GUI, фінальні перезбирання та реліз.
- **Фундамент середовища виконання:** перехід із перевіреного покоління .NET на актуальний .NET LTS (в обох форках уже є попередній порт).

<a id="credits"></a>

## Подяки

**Особлива подяка всім оригінальним авторам:**

- **Ерік «ConcernedApe» Барон** і команда Stardew Valley — за створення Stardew Valley.
- **Pathoschild і контриб'ютори SMAPI** — за SMAPI, його тулкіт, документацію та екосистему модів.
- **jackson-72811** — за оригінальний проєкт Switch-Smapi, з якого почався цей порт.
- **Sickhead Games** — за консольні порти MonoGame і BRUTE (офіційна збірка Switch використовує BRUTE; цей проєкт не використовує їхні пропрієтарні інструменти).
- **Команда MonoGame** — за MonoGame і бекенд DesktopVK/Vulkan.
- **Atmosphere-NX і UltraNX (redraz)** — за екосистему CFW/homebrew, що використовувалася для перевірки на залізі.
- **Контриб'ютори devkitPro, libnx, switch-tools, Mesa / NVK, SDL2 і FAudio** — за відкритий homebrew-тулчейн.
- **Andreas Pardeike (pardeike) і контриб'ютори Harmony / MonoMod** — за Harmony і патчинг у середовищі виконання.
- **exelix11 (порт mono-nx, dotnet_runtime libnx) і JohnUzoka (mono-nx / terrabuilder-nx)** — за доведення, що .NET-ігри можуть працювати на Switch homebrew через Mono AOT; наші покращення фундаменту опубліковано як форки їхньої роботи ([`DreadLord025/mono-nx`](https://github.com/DreadLord025/mono-nx), [`DreadLord025/dotnet_runtime`](https://github.com/DreadLord025/dotnet_runtime)), див. [`docs/FORKS.md`](docs/FORKS.md).
- **pixelomer і zxkzxx** — за незалежну роботу з LLVM AOT і релізних збірок mono-nx та за порт Stardew на Switch.
- **StardewModders, розробники емулятора NeXium, rlaphoenix (hacBrewPack) і SciresM (hactool)** — за reference-збірки, відкритий емулятор Switch у циклі розробки та інструменти пакування й перевірки NSP.
- Усі автори модів, тестувальники й контриб'ютори спільнот Stardew Valley і Switch homebrew.

**Форк Switch-Smapi** у [`external/Switch-Smapi`](external/Switch-Smapi) вбудовано як плагін (шар сумісності SMAPI без JIT, фасад `0Harmony`, семантика модів), а не як завантажувач Atmosphere.

<a id="docs"></a>

## Документація

- [Архітектура](docs/ARCHITECTURE.md) — компоненти, конвеєр, стек середовища виконання, обмеження.
- [Форки й upstream-проєкти](docs/FORKS.md) — опубліковані базові форки, що змінено, посилання на upstream.
- [Повідомлення про сторонні компоненти](THIRD_PARTY_NOTICES.md) — ліцензії та посилання на upstream.
- [README збиральних скриптів](scripts/README.md) і [README GUI](src/StardewMAPI.Nx.Gui/README.md) — етапи, опції, маніфести й коди виходу; форма збирача, перевірки preflight і налаштування.
- [Проєктування системи](docs/superpowers/specs/2026-12-19-stardewmapi-nx-design.md) і [журнал bring-up](docs/plans/2026-12-19-initial-plan.md) — початковий напрям і історія перевірок на залізі.
- Дослідницькі нотатки в [`docs/research/`](docs/research/):
  - **Середовище виконання, збирання та рендеринг:** [`monogame-vulkan.md`](docs/research/monogame-vulkan.md) · [`native-launcher.md`](docs/research/native-launcher.md) · [`mono-llvm-aot.md`](docs/research/mono-llvm-aot.md) · [`nsp-packaging.md`](docs/research/nsp-packaging.md)
  - **Моди та SMAPI:** [`smapi-nojit-implementation.md`](docs/research/smapi-nojit-implementation.md) · [`mod-bake-stage.md`](docs/research/mod-bake-stage.md) · [`transpiler-harmony.md`](docs/research/transpiler-harmony.md) · [`analyzer-gates.md`](docs/research/analyzer-gates.md) · [`mod-content-images.md`](docs/research/mod-content-images.md)
  - **Збереження, завантаження та продуктивність:** [`save-format-design.md`](docs/research/save-format-design.md) · [`save-load-performance.md`](docs/research/save-load-performance.md) · [`switch-save-compat.md`](docs/research/switch-save-compat.md) · [`asset-load-perf.md`](docs/research/asset-load-perf.md) · [`multicore-parallelism.md`](docs/research/multicore-parallelism.md) · [`fps-hotpaths.md`](docs/research/fps-hotpaths.md)
  - **Можливості Switch:** [`docked-display.md`](docs/research/docked-display.md) · [`switch-osk.md`](docs/research/switch-osk.md) · [`switch-glyphs-overlay.md`](docs/research/switch-glyphs-overlay.md) · [`fps-counter.md`](docs/research/fps-counter.md)

<a id="license"></a>

## Ліцензія та правова інформація

- **Ліцензія проєкту:** [MIT](LICENSE) (Copyright © 2026 DreadLord025). Сторонні компоненти зберігають власні ліцензії — див. [`THIRD_PARTY_NOTICES.md`](THIRD_PARTY_NOTICES.md) та [`docs/FORKS.md`](docs/FORKS.md).
- **Без пропрієтарних матеріалів:** у цьому репозиторії та його релізах немає файлів і ассетів Stardew Valley, бінарників модів, Nintendo SDK, Sickhead BRUTE, консольних ключів (`prod.keys`/`title.keys`), прошивок чи дампів. Ви повинні володіти грою й надати власні вхідні дані та ключі; ключі доступні лише для читання й ніколи не зберігаються в репозиторії.
- **Лише homebrew:** непідписаним NSP потрібна консоль із CFW/homebrew і патчами підпису. Проєкт призначений для законного особистого використання з вашою власною грою, а не для піратства чи поширення ігрового контенту. Stardew Valley і Nintendo Switch — торгові марки відповідних правовласників; проєкт не пов'язаний із ConcernedApe, SMAPI, Sickhead Games, Nintendo або devkitPro і не схвалений ними.
