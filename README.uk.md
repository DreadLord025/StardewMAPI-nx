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

В одного й того самого офлайн-конвеєра два інтерфейси: кросплатформний інструмент командного рядка (`stardewmapi-nx`) з перевіркою оточення, статичним аналізом модів, планом збирання та збиранням однією командою; і настільний Windows-застосунок-збирач із тими самими можливостями, попередніми перевірками та живим кольоровим логом за статусами.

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
- GUI для Windows: зберіть `src/StardewMAPI.Nx.Gui/StardewMAPI.Nx.Gui.csproj` і запустіть `StardewMAPI.nx.Builder.exe` із папки збирання.
- Встановлення: встановіть `.nsp` через DBI (MTP) на консолі з CFW або скопіюйте `sdcard/` (NRO та папку `/switch/StardewMAPI-nx/`) на SD-картку й запустіть NRO із hbmenu у режимі full-memory/title-takeover. Логи пишуться в `/switch/StardewMAPI-nx/logs/`.

<a id="linux"></a>

### Linux

Завантажте однофайловий релізний бінарник `stardewmapi-nx-linux-x64` (окремі .NET і файли корисного навантаження не потрібні) та запустіть:

```bash
chmod +x stardewmapi-nx-linux-x64
./stardewmapi-nx-linux-x64 doctor
./stardewmapi-nx-linux-x64 build \
  --game-dir "/path/to/Stardew Valley" \
  --mods-dir "/path/to/Mods" \
  --workdir "$HOME/.cache/stardewmapi-nx" \
  --out-dir "$HOME/.cache/stardewmapi-nx/out" \
  --nsp --keys "/path/to/prod.keys"
```

- Бінарник містить увесь конвеєр збирання всередині та при першому використанні розпаковує його в `~/.local/share/StardewMAPI-nx/` (`$XDG_DATA_HOME/StardewMAPI-nx/`, якщо змінна задана); наступні запуски повторно використовують розпаковану копію.
- Під час першого `doctor`/`build` (і за командою `./stardewmapi-nx-linux-x64 provision`) відсутні інструменти хоста визначаються та автоматично встановлюються в `~/.local/share/StardewMAPI-nx/tools/`: портативні .NET SDK 11.0.101, Python 3, rootless-рушій контейнерів (наявні Docker/Podman або портативний Podman, якщо рушія немає) та образ `stardewmapi-nx-toolchain:20260219-rel3-sdk-net10` (збирається через `scripts/docker/build_release_sdk_image.sh`). У лозі видно, чого бракує, що і звідки завантажується/збирається, куди встановлюється і з якою контрольною сумою; sudo не потрібен, а встановлені каталоги можна просто видалити. `--no-provision` або `STARDEWMAPI_NX_NO_PROVISION=1` вимикають цей крок; якщо провіжинінг не завершився успішно, `doctor` все одно друкує таблицю перевірок, а `build` завершується з його кодом виходу.
- Вхідні дані й далі ваші: тека Stardew Valley, моди, `prod.keys` для збирання NSP і рушій контейнерів, який реально запускає контейнери, для етапів `aot`/`link`/`nsp` (або `--no-docker` із нативним тулчейном). Якщо портативний rootless-рушій не може запуститися на машині, у лог виводяться точні інструкції з ручного встановлення — команда не чекає на введення.

<a id="macos"></a>

### macOS

Однофайловій збірці для macOS не потрібні заздалегідь встановлені .NET SDK, Python чи Docker. Завантажте `stardewmapi-nx-macos-arm64` (Apple Silicon) або `stardewmapi-nx-macos-x64` (Intel) і виконайте:

```bash
chmod +x stardewmapi-nx-macos-arm64
xattr -d com.apple.quarantine stardewmapi-nx-macos-arm64   # лише якщо Gatekeeper блокує ad-hoc підписаний бінарник
./stardewmapi-nx-macos-arm64 doctor
./stardewmapi-nx-macos-arm64 build \
  --game-dir "$HOME/Library/Application Support/Steam/steamapps/common/Stardew Valley" \
  --mods-dir "$HOME/Library/Application Support/Steam/steamapps/common/Stardew Valley/Mods" \
  --workdir "$HOME/.cache/stardewmapi-nx" \
  --out-dir "$HOME/.cache/stardewmapi-nx/out" \
  --nsp --keys "/path/to/prod.keys"
```

- Під час першого `doctor` або `build` бінарник розпаковує вбудований рантайм у `~/Library/Application Support/StardewMAPI-nx/runtime/<hash>/` і завантажує відсутні портативні інструменти в `~/Library/Application Support/StardewMAPI-nx/` (видаліть цю папку, щоб відкотити): закріплений .NET 11 SDK, Python 3 (лише якщо `python3` відсутній), Colima + Docker CLI через Homebrew, якщо демон Docker недоступний, і образ `stardewmapi-nx-toolchain:20260219-rel3-sdk-net10`. У лозі видно, чого бракує, що це встановлюється автоматично зараз і де зберігається.
- Кроки, що потребують прав адміністратора або GUI (наприклад, немає Homebrew: Docker Desktop `.dmg`), друкують точні команди/URL, а решта перевірок триває. Повторити встановлення вручну: `./stardewmapi-nx-macos-arm64 provision` (`setup`); вимкнути автозапуск: `STARDEWMAPI_NX_NO_PROVISION=1`.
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
