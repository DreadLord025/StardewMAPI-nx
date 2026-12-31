[English](README.md) | [Русский](README.ru.md) | **Українська** | [中文](README.zh.md)

<div align="center">

# StardewMAPI-nx

**Офлайн-збирач homebrew-застосунків: перетворює вашу власну десктопну копію Stardew Valley та SMAPI-моди на самодостатній застосунок для Nintendo Switch, скомпільований заздалегідь — без JIT.**

[![Status](https://img.shields.io/badge/status-stable-22C55E?style=for-the-badge)](#roadmap)
[![License](https://img.shields.io/badge/license-MIT-22C55E?style=for-the-badge)](LICENSE)
[![Host](https://img.shields.io/badge/host-Windows%20%7C%20Linux%20%7C%20macOS-3B82F6?style=for-the-badge)](#quick-start)
[![Target](https://img.shields.io/badge/target-Switch%20homebrew-E11D48?style=for-the-badge)](#how-it-works)

</div>

StardewMAPI-nx — незалежний homebrew-проєкт для особистого використання. Він не чіпає офіційну eShop-версію і не містить ігрових файлів, бінарників модів чи ключів консолі: ви вказуєте власну установку Stardew Valley 1.6.x, свої моди та (для NSP) свій `prod.keys`.

> **Статус: stable, версія 1.1.3-hotfix.** Перевірено на реальній Switch V2 (HOS 23.6.0, Atmosphère/UltraNX) зі SMAPI, Content Patcher, Harmony-модами, SVE, FTM, JSON-збереженнями та системним FPS-лічильником.

<a id="features"></a>

## Що дає проєкт

- **Моди без JIT.** У homebrew-застосунків Switch немає JIT та інтерпретатора, тому гра, рантайм, SMAPI і моди компілюються заздалегідь. Збирач статично аналізує кожен мод, застосовує підтримувані Harmony-патчі та транспайлери офлайн, генерує API-проксі, запікає каталог модів і вбудовує no-JIT шар сумісності SMAPI з фасадом `0Harmony`.
- **Графіка Vulkan через Mesa NVK.** Рантайм — MonoGame DesktopVK на статичному драйвері NVK (`turbo-switch-vulkan`), із пропатченими SDL2 та FAudio для звуку, вводу й HD-вібрації.
- **Док-станція та портативний режим.** Фіксований логічний полотно: 1080p у доку, 720p у портативному режимі, Full HD можна вибрати в налаштуваннях гри.
- **Збереження під консоль.** Згенерований типізований JSON-серіалізатор замінює reflection-XML для основного збереження (старі XML/zlib-сейви також завантажуються), а наявні збереження Switch можна імпортувати з консолі під час першого запуску.
- **Швидке завантаження та плавний FPS.** Див. нижче.
- **Інтеграція зі Switch:** справжня системна екранна клавіатура для всіх текстових полів, гліфи кнопок Switch, системний FPS-лічильник у Status Monitor / Horizon OC (через NX-FPS від SaltyNX) та необов'язковий файл `managed.env` на SD для налаштування без перезбирання.
- **GUI та CLI на всіх ОС.** Однофайлові збірки для Windows (WPF Builder), Linux і macOS (Avalonia Builder + той самий бінарник як CLI) із вбудованим runtime-payload та автозавантаженням відсутніх інструментів.

### Оптимізації та прискорення завантаження (1.1.3-hotfix)

- **LLVM AOT + дедуплікація generic-коду** на .NET 10 LTS: компактніший і швидший скомпільований код.
- **NPC update LOD:** NPC, монстри та інші персонажі в локаціях, де вас немає, оновлюються рідше з масштабованою швидкістю руху.
- **Гарячі шляхи SMAPI:** dirty-tracked watchers, інкрементальні снепшоти інвентарів/скринь, легше підняття подій і тротлінг однакових повторюваних помилок модів — застарілий мод більше не заливає лог і не гальмує кадри.
- **Завантаження:** фоновий prefetch XNB і кеш payload, лінива перевірка існування тайлшитів (без повного завантаження текстур під час збирання карт), витіснення простоюючих ресурсів із кешу контенту, опційна транскодировка LZX→LZ4 та типізовані JSON-збереження.
- **Рендеринг:** швидке сортування/скидання SpriteBatch, окремий вершинний буфер спрайтів, кеш сэмплерів/матриць, кеші малювання та меж тайлів xTile.

### GUI та CLI

- **Windows:** `StardewMAPI.nx.Builder.exe` — однофайловий WPF Builder.
- **Linux:** `stardewmapi-nx-linux-x64` — однофайловий Avalonia Builder; команди CLI (`doctor`, `build`, `provision`, `plan`, `--help`, `--version`) працюють через той самий бінарник.
- **macOS:** `stardewmapi-nx-macos-arm64` / `stardewmapi-nx-macos-x64` — той самий GUI/CLI бінарник з ad-hoc підписом.
- Під час першого запуску бінарник розпаковує runtime-payload у теку даних користувача; **Run Preflight / Build** (або `provision`) завантажує й налаштовує відсутні портативні інструменти (.NET SDK, Python, container runtime, де можливо) і збирає образ `stardewmapi-nx-toolchain:20260219-rel3-sdk-net10`.
- Діагностика продуктивності (рядки `fps-profile` + `save-timing` у лозі) **типово вимкнена в GUI-збірках** (галочка «Performance logging»); у CLI є `--perf-logging` / `--no-perf-logging`.

### Структура SD-карти

Усі runtime-дані лежать у `/switch/StardewMAPI-nx/` на SD: `home/` (збереження та конфіг), `Mods/` і `smapi-internal/` (дані модів, дзеркаляться з NSP під час першого запуску), `logs/` (логи лаунчера та SMAPI), `save-backups/` і опційний `managed.env`. Сам NSP встановлюється як звичайний homebrew-застосунок (потрібні signature-патчі).

<a id="how-it-works"></a>

## Як це працює

1. **Prepare** — перевірка десктопної теки гри та модів, копіювання входів у робочу теку поза репозиторієм.
2. **Patch** — переписування IL гри під консоль: заглушки десктопних сервісів, системна клавіатура та гліфи, реєстрація вбудованих content readers, налаштування кешу контенту, JSON-збереження.
3. **Bake** — аналіз модів, офлайн-застосування підтримуваних Harmony-патчів/транспайлерів, генерація API-проксі та запіченого каталогу модів, збирання no-JIT SMAPI і managed-хелперів контенту.
4. **AOT** — обрізання невикористовуваного коду й компіляція гри, рантайму, SMAPI та модів заздалегідь під CPU консолі; для гарячого коду доступні LLVM і дедуплікація generic-інстансів.
5. **Link** — лінкування нативного лаунчера, рантайму Mono, графічних/аудіо-бібліотек і скомпільованих об'єктів у homebrew NRO.
6. **Package** — збирання SD-пакета (NRO + дані) або непідписаного homebrew NSP із вбудованим контентом і модами.

Важкі стадії виконуються в контейнеризованому тулчейні, тому на хості потрібні лише CLI та Docker. На консолі невеликий нативний лаунчер готує оточення, дзеркалить вбудовані дані на SD і запускає керовану гру.

<a id="quick-start"></a>

## Швидкий старт: крок за кроком

### Що потрібно на всіх платформах

- **ОС хоста:** Windows 10/11 x64, Linux x64 або macOS arm64 (Apple Silicon) / x64 (Intel).
- **Власна десктопна копія Stardew Valley 1.6.x:** тека встановлення з `Stardew Valley.dll`, `MonoGame.Framework.dll` і `Content/` (у повному встановленні Windows є також `Stardew Valley.exe`; якщо його немає, preflight лише попереджає). Ігрові файли нікуди не вбудовуються й не завантажуються.
- **SMAPI-моди (опційно):** тека, підтеки якої — моди з `manifest.json` (можна вказати й одну теку мода). Залиште теку Mods порожньою, щоб зібрати збірку без модів. Підтримується: **SMAPI, Content Patcher, Harmony-моди, SVE, FTM, JSON-збереження та системний FPS-лічильник**.
- **`prod.keys` (лише для NSP):** ваші власні ключі консолі, зберігайте їх поза репозиторієм. Запам'ятовується лише шлях; файл читається лише для читання, а його вміст ніколи не показується, не логується, не копіюється й не зберігається.
- **Інструменти хоста:** `bash` (Git Bash у Windows), container runtime (Docker або Podman) з образом тулчейну `stardewmapi-nx-toolchain:20260219-rel3-sdk-net10`, Python 3.12 і .NET SDK 11.0.101. **Run preflight** у GUI або `provision` у CLI самі завантажують і налаштовують відсутні портативні інструменти (.NET SDK, Python, container runtime де можливо та образ тулчейну через `scripts/docker/build_release_sdk_image.sh`). У Windows Git Bash — єдиний інструмент хоста, який `provision` не може встановити; він пише в лог, як встановити Git for Windows.
- **Релізні бінарники:** <https://github.com/DreadLord025/StardewMAPI-nx/releases>.
- **Перший запуск:** бінарник розпаковує вбудований runtime-payload у теку даних користувача й далі використовує його повторно: `%LOCALAPPDATA%\StardewMAPI-nx\runtime\<hash>` у Windows, `$XDG_DATA_HOME/StardewMAPI-nx/runtime/<hash>` (враховується лише абсолютний `XDG_DATA_HOME`) або `~/.local/share/StardewMAPI-nx/runtime/<hash>` у Linux, `~/Library/Application Support/StardewMAPI-nx/runtime/<hash>` у macOS. Видаліть цю теку, щоб скасувати зміни; старі теки з іншими хешами автоматично не чистяться.

### Windows

#### Windows — GUI (рекомендовано)

1. **Завантажте** `StardewMAPI.nx.Builder.exe` зі [сторінки релізів](https://github.com/DreadLord025/StardewMAPI-nx/releases) у будь-яку теку.
2. **Запустіть** подвійним клацанням. Exe не підписаний, тому під час першого запуску SmartScreen може показати попередження. Без аргументів відкривається вікно Builder, а вбудований runtime розпаковується в `%LOCALAPPDATA%\StardewMAPI-nx\runtime\<hash>`.
3. **Заповніть ліву панель налаштувань:**
   - **Folders:** *Stardew Valley game folder* — десктопне встановлення з `Stardew Valley.exe`, `Stardew Valley.dll`, `MonoGame.Framework.dll` і `Content/`; *Mods folder (optional)* — підтеки це SMAPI-моди з `manifest.json`; вибір теки запускає сканування модів і пише результат у лог збирання, залиште поле порожнім для збирання без модів; *Output folder* і *Work / cache folder* — тримайте обидві поза репозиторієм (робоча тека використовується повторно між збираннями, якщо не позначено *Fresh prepare*).
   - **Output:** *Output type* — `Single-file NSP (install from the home menu)` або `SD package (NRO + sdcard/ layout)`; *Version string* — типово `1.00`, потрапляє в маніфести, ім'я файлу та NACP.
   - **Build profile:** *AOT mode* — `Fast` (типово, стандартний Mono AOT, збирання швидше) або `Optimized` (LLVM AOT + дедуплікація generic-коду: стадія AOT триває помітно довше, код менший і швидший); *Fast JSON saves* (`--json-saves`) — **увімкнено типово** (типізоване JSON-збереження `SJ01` + zlib; старі XML/zlib-збереження й далі завантажуються, `SaveGameInfo` лишається XML).
   - **Mods** (активується після вибору теки Mods): *Mod AOT inputs* — `Full` (типово, всі збірки модів) або `Minimal` (урізаний набір).
   - **Build options:** *Generate ContentReaders.dll automatically*; *Fresh prepare* (перезапуск prepare з нуля, `--fresh`); *Transcode XNB LZX → LZ4* (типово вимкнено; швидше декодування ассетів на Switch, NSP більший); *Performance logging* (типово вимкнено; вмикає рядки `--fps-profile` і `--save-timing` у лозі лаунчера); *Docker (aot / link / nsp stages)* — `Auto`, `Force Docker`, `Disable Docker`; *Content root* (опційно, наприклад `romfs:/Content`; NSP-збірки вже використовують його типово).
   - **NSP metadata** (лише для NSP): *prod.keys* — лише шлях, вміст ніколи не показується, не логується, не копіюється й не зберігається; *Title ID* — типово `0100535444570000` (діапазон homebrew); *Title name*; *Icon* — JPEG 256×256 (типово вбудований `scripts/nsp/icon-256.jpg`). Автор завжди `DreadLord025` (поля автора немає).
   - **Advanced** (під *Show advanced options*): *Link inputs folder*, *Docker image*, *CLI DLL override*, *Repository root override*.
4. **Натисніть Run preflight.** Якщо інструментів бракує, спершу запускається автозавантаження, потім перевірки виводять рядки OK / WARN / FAIL / SKIP із підказками `Fix:`; виправте FAIL-рядки й повторіть запуск. У Windows:
   - .NET SDK 11.0.101 і Python 3.12.16 портативно встановлюються в `%LOCALAPPDATA%\StardewMAPI-nx\tools`.
   - Якщо Docker немає, інсталятор Docker Desktop завантажується в `%LOCALAPPDATA%\StardewMAPI-nx\downloads` і запускається з `install --quiet --accept-license` — для цього потрібні права адміністратора. Після встановлення запустіть Docker Desktop (іноді потрібно вийти з сеансу або перезавантажитися). Без прав адміністратора в лог виводяться шлях до інсталятора та ручні кроки.
   - Коли Docker доступний, а образу немає, `bash scripts/docker/build_release_sdk_image.sh` збирає `stardewmapi-nx-toolchain:20260219-rel3-sdk-net10` (потрібен `bash` із Git Bash у `PATH`).
5. **Натисніть Build.** Праворуч видно чипи стадій (`prepare → patch → [bake] → aot → link → package [→ nsp]`; `bake` з'являється, коли вибрано теку Mods) і живий лог. Кнопки: **Cancel build**, **Open output folder**, **Open stage logs**, **Copy output path**.
6. **Заберіть результат:** NSP-збирання пише `<output>\StardewMAPI-nx-<version>.nsp` і `nsp-manifest.json`; SD-збирання — `<output>\sdcard\`; в обох випадках створюється `<output>\build-manifest.json` (і лишається `build-plan.json`). Логи стадій лежать у `<workdir>\logs\<stage>.log`.
7. **Встановлення на Switch** — див. [Встановлення на Switch](#install-switch).

#### Windows — CLI

`StardewMAPI.nx.Builder.exe` — це GUI; CLI-бінарник `stardewmapi-nx.exe` лежить усередині його вбудованого runtime-payload. Розпакуйте його один раз і викликайте з PowerShell:

```powershell
# Розпакувати runtime-payload; runtime опиниться в <dir>\<hash12>\
.\StardewMAPI.nx.Builder.exe --extract-runtime "$env:LOCALAPPDATA\StardewMAPI-nx\runtime-manual"

# Знайти вбудований CLI: <dir>\<hash12>\bin\stardewmapi-nx.exe
$cli = Get-ChildItem "$env:LOCALAPPDATA\StardewMAPI-nx\runtime-manual" -Directory |
  ForEach-Object { Join-Path $_.FullName "bin\stardewmapi-nx.exe" } |
  Select-Object -First 1
& $cli --version
```

Далі запускайте CLI через `& $cli ...`. Команда `provision` працює напряму; задайте `STARDEWMAPI_NX_PROVISION=1`, якщо хочете, щоб `doctor`/`build` теж автоматично встановлювали інструменти, як GUI:

```powershell
$env:STARDEWMAPI_NX_PROVISION = "1"   # опційно: автозавантаження перед doctor/build
& $cli provision --dry-run            # показати, чого бракує / що буде встановлено, нічого не змінюючи
& $cli provision                      # завантажити й налаштувати відсутні інструменти + зібрати образ тулчейну

& $cli doctor --game "C:\Program Files (x86)\Steam\steamapps\common\Stardew Valley" --mods "C:\Mods"
& $cli game inspect --path "C:\Program Files (x86)\Steam\steamapps\common\Stardew Valley" --mods "C:\Mods"
& $cli mods validate --mods "C:\Mods" --json -

# Збирання модифікованого NSP (приберіть --nsp --keys для SD-пакета)
& $cli build `
  --game-dir "C:\Program Files (x86)\Steam\steamapps\common\Stardew Valley" `
  --mods-dir "C:\Mods" `
  --workdir "$env:USERPROFILE\.cache\stardewmapi-nx" `
  --out-dir "$env:USERPROFILE\.cache\stardewmapi-nx\out" `
  --json-saves --nsp --keys "$env:USERPROFILE\.switch\prod.keys" --aot-mode optimized
```

Із вихідного коду натомість використовуйте PowerShell-обгортку або `dotnet run`:

```powershell
.\tools\stardewmapi-nx.ps1 build --game-dir "..." --mods-dir "..." --workdir "..." --out-dir "..." --json-saves --dry-run
dotnet run --project src\StardewMAPI.Nx.Cli -- build --game-dir "..." --mods-dir "..." --workdir "..." --out-dir "..."
```

Для запуску з вихідного коду потрібні .NET 11 SDK та інструменти хоста (`bash`, Python, Docker + образ тулчейну); автозавантаження увімкнене в релізних бінарниках і може бути увімкнене для вихідного коду через `STARDEWMAPI_NX_PROVISION=1`.

### Linux

#### Linux — GUI

1. **Завантажте** `stardewmapi-nx-linux-x64` зі [сторінки релізів](https://github.com/DreadLord025/StardewMAPI-nx/releases).
2. **Зробіть файл виконуваним і запустіть:**
   ```bash
   chmod +x stardewmapi-nx-linux-x64
   ./stardewmapi-nx-linux-x64
   ```
   Без аргументів відкривається вікно Builder (Avalonia), а вбудований runtime розпаковується в `$XDG_DATA_HOME/StardewMAPI-nx/runtime/<hash>` (враховується лише абсолютний `XDG_DATA_HOME`) або `~/.local/share/StardewMAPI-nx/runtime/<hash>`.
3. **Заповніть ліву панель налаштувань:**
   - **Folders:** *Stardew Valley game folder* — десктопне встановлення з `Stardew Valley.dll`, `MonoGame.Framework.dll` і `Content/`; *Mods folder (optional)* — підтеки це SMAPI-моди з `manifest.json`; вибір теки запускає сканування модів і пише результат у лог збирання, залиште поле порожнім для збирання без модів; *Output folder* і *Work / cache folder* — тримайте обидві поза репозиторієм (робоча тека використовується повторно між збираннями, якщо не позначено *Fresh prepare*).
   - **Output:** *Output type* — `Single-file NSP (install from the home menu)` або `SD package (NRO + sdcard/ layout)`; *Version string* — типово `1.00`, потрапляє в маніфести, ім'я файлу та NACP.
   - **Build profile:** *AOT mode* — `Fast` (типово, стандартний Mono AOT, збирання швидше) або `Optimized` (LLVM AOT + дедуплікація generic-коду: стадія AOT триває помітно довше, код менший і швидший); *Fast JSON saves* (`--json-saves`) — **увімкнено типово** (типізоване JSON-збереження `SJ01` + zlib; старі XML/zlib-збереження й далі завантажуються, `SaveGameInfo` лишається XML).
   - **Mods** (активується після вибору теки Mods): *Mod AOT inputs* — `Full` (типово, всі збірки модів) або `Minimal` (урізаний набір).
   - **Build options:** *Generate ContentReaders.dll automatically*; *Fresh prepare* (перезапуск prepare з нуля, `--fresh`); *Transcode XNB LZX → LZ4* (типово вимкнено; швидше декодування ассетів на Switch, NSP більший); *Performance logging* (типово вимкнено; вмикає рядки `--fps-profile` і `--save-timing` у лозі лаунчера); *Docker (aot / link / nsp stages)* — `Auto`, `Force Docker`, `Disable Docker`; *Content root* (опційно, наприклад `romfs:/Content`; NSP-збірки вже використовують його типово).
   - **NSP metadata** (лише для NSP): *prod.keys* — лише шлях, вміст ніколи не показується, не логується, не копіюється й не зберігається; *Title ID* — типово `0100535444570000` (діапазон homebrew); *Title name*; *Icon* — JPEG 256×256 (типово вбудований `scripts/nsp/icon-256.jpg`). Автор завжди `DreadLord025` (поля автора немає).
   - **Advanced** (під *Show advanced options*): *Link inputs folder*, *Docker image*, *CLI DLL override*, *Repository root override*.
4. **Натисніть Run preflight.** Якщо інструментів бракує, спершу запускається автозавантаження, потім перевірки виводять рядки OK / WARN / FAIL / SKIP із підказками `Fix:`; виправте FAIL-рядки й повторіть запуск. У Linux:
   - .NET SDK 11.0.101 і Python 3.12.16 портативно встановлюються в `$XDG_DATA_HOME/StardewMAPI-nx/tools` (або `~/.local/share/StardewMAPI-nx/tools`).
   - Використовується наявний Docker або Podman; якщо немає ні того, ні іншого, портативний rootless Podman 6.2.1 встановлюється в `<data>/tools/podman` без sudo. Якщо він не може працювати на машині, в лог виводяться ручні кроки, а preflight показує помилку.
   - Образ тулчейну `stardewmapi-nx-toolchain:20260219-rel3-sdk-net10` за відсутності збирається через `scripts/docker/build_release_sdk_image.sh`.
5. **Натисніть Build.** Праворуч видно чипи стадій (`prepare → patch → [bake] → aot → link → package [→ nsp]`; `bake` з'являється, коли вибрано теку Mods) і живий лог. Кнопки: **Cancel build**, **Open output folder**, **Open stage logs**, **Copy output path**.
6. **Заберіть результат:** NSP-збирання пише `<output>/StardewMAPI-nx-<version>.nsp` і `nsp-manifest.json`; SD-збирання — `<output>/sdcard/`; в обох випадках створюється `<output>/build-manifest.json` (і лишається `build-plan.json`). Логи стадій лежать у `<workdir>/logs/<stage>.log`.
7. **Встановлення на Switch** — див. [Встановлення на Switch](#install-switch).

#### Linux — CLI

Той самий бінарник — і GUI, і CLI: без аргументів відкривається Builder, з аргументами запускається CLI (делегується вбудованому `bin/stardewmapi-nx`). `--help` і `--version` обробляються на місці, без розпакування runtime.

```bash
chmod +x stardewmapi-nx-linux-x64
./stardewmapi-nx-linux-x64 --version
./stardewmapi-nx-linux-x64 provision --dry-run     # показати, чого бракує / що буде встановлено
./stardewmapi-nx-linux-x64 provision               # завантажити/налаштувати інструменти + зібрати образ тулчейну

./stardewmapi-nx-linux-x64 doctor --game "$HOME/Stardew Valley" --mods "$HOME/Stardew Mods"
./stardewmapi-nx-linux-x64 game inspect --path "$HOME/Stardew Valley" --mods "$HOME/Stardew Mods"
./stardewmapi-nx-linux-x64 mods validate --mods "$HOME/Stardew Mods" --json -

# Модифікований NSP
./stardewmapi-nx-linux-x64 build \
  --game-dir "$HOME/Stardew Valley" \
  --mods-dir "$HOME/Stardew Mods" \
  --workdir "$HOME/.cache/stardewmapi-nx" \
  --out-dir "$HOME/.cache/stardewmapi-nx/out" \
  --json-saves --nsp --keys "$HOME/.switch/prod.keys" --aot-mode optimized

# SD-пакет: та сама команда без --nsp --keys
./stardewmapi-nx-linux-x64 build \
  --game-dir "$HOME/Stardew Valley" \
  --mods-dir "$HOME/Stardew Mods" \
  --workdir "$HOME/.cache/stardewmapi-nx" \
  --out-dir "$HOME/.cache/stardewmapi-nx/out" \
  --json-saves --aot-mode optimized
```

Додайте `--dry-run`, щоб надрукувати план стадій без запису файлів; `--help` або `build --help` перелічує всі опції. Із вихідного коду використовуйте `tools/stardewmapi-nx.sh` або `dotnet run --project src/StardewMAPI.Nx.Cli -- ...`.

### macOS

#### macOS — GUI

1. **Завантажте** `stardewmapi-nx-macos-arm64` (Apple Silicon) або `stardewmapi-nx-macos-x64` (Intel) зі [сторінки релізів](https://github.com/DreadLord025/StardewMAPI-nx/releases).
2. **Зробіть файл виконуваним і запустіть:**
   ```bash
   chmod +x stardewmapi-nx-macos-arm64
   ./stardewmapi-nx-macos-arm64
   ```
   Реліз підписаний ad-hoc. Якщо Gatekeeper його блокує, клацніть по бінарнику правою кнопкою → **Open** (підтвердіть один раз) або зніміть атрибут карантину: `xattr -dr com.apple.quarantine stardewmapi-nx-macos-arm64`. Без аргументів відкривається вікно Builder (Avalonia), а вбудований runtime розпаковується в `~/Library/Application Support/StardewMAPI-nx/runtime/<hash>`.
3. **Заповніть ліву панель налаштувань:**
   - **Folders:** *Stardew Valley game folder* — десктопне встановлення з `Stardew Valley.dll`, `MonoGame.Framework.dll` і `Content/`; *Mods folder (optional)* — підтеки це SMAPI-моди з `manifest.json`; вибір теки запускає сканування модів і пише результат у лог збирання, залиште поле порожнім для збирання без модів; *Output folder* і *Work / cache folder* — тримайте обидві поза репозиторієм і всередині `/Users`, щоб Docker Desktop / Colima могли їх монтувати (робоча тека використовується повторно між збираннями, якщо не позначено *Fresh prepare*).
   - **Output:** *Output type* — `Single-file NSP (install from the home menu)` або `SD package (NRO + sdcard/ layout)`; *Version string* — типово `1.00`, потрапляє в маніфести, ім'я файлу та NACP.
   - **Build profile:** *AOT mode* — `Fast` (типово, стандартний Mono AOT, збирання швидше) або `Optimized` (LLVM AOT + дедуплікація generic-коду: стадія AOT триває помітно довше, код менший і швидший); *Fast JSON saves* (`--json-saves`) — **увімкнено типово** (типізоване JSON-збереження `SJ01` + zlib; старі XML/zlib-збереження й далі завантажуються, `SaveGameInfo` лишається XML).
   - **Mods** (активується після вибору теки Mods): *Mod AOT inputs* — `Full` (типово, всі збірки модів) або `Minimal` (урізаний набір).
   - **Build options:** *Generate ContentReaders.dll automatically*; *Fresh prepare* (перезапуск prepare з нуля, `--fresh`); *Transcode XNB LZX → LZ4* (типово вимкнено; швидше декодування ассетів на Switch, NSP більший); *Performance logging* (типово вимкнено; вмикає рядки `--fps-profile` і `--save-timing` у лозі лаунчера); *Docker (aot / link / nsp stages)* — `Auto`, `Force Docker`, `Disable Docker`; *Content root* (опційно, наприклад `romfs:/Content`; NSP-збірки вже використовують його типово).
   - **NSP metadata** (лише для NSP): *prod.keys* — лише шлях, вміст ніколи не показується, не логується, не копіюється й не зберігається; *Title ID* — типово `0100535444570000` (діапазон homebrew); *Title name*; *Icon* — JPEG 256×256 (типово вбудований `scripts/nsp/icon-256.jpg`). Автор завжди `DreadLord025` (поля автора немає).
   - **Advanced** (під *Show advanced options*): *Link inputs folder*, *Docker image*, *CLI DLL override*, *Repository root override*.
4. **Натисніть Run preflight.** Якщо інструментів бракує, спершу запускається автозавантаження, потім перевірки виводять рядки OK / WARN / FAIL / SKIP із підказками `Fix:`; виправте FAIL-рядки й повторіть запуск. У macOS:
   - .NET SDK 11.0.101 і Python 3.12.16 портативно встановлюються в `~/Library/Application Support/StardewMAPI-nx/tools`.
   - Використовується наявний `docker`, `podman` або `colima`. Якщо є Homebrew, відсутні `docker`/`colima` встановлюються через `brew install docker colima` і запускаються через `colima start --cpu 4 --memory 8`. Без Homebrew в лог виводяться команда Homebrew і посилання на `.dmg` Docker Desktop (автоматичного встановлення з правами адміністратора немає). Перед збиранням запустіть container runtime.
   - Образ тулчейну `stardewmapi-nx-toolchain:20260219-rel3-sdk-net10` за відсутності збирається через `scripts/docker/build_release_sdk_image.sh`.
5. **Натисніть Build.** Праворуч видно чипи стадій (`prepare → patch → [bake] → aot → link → package [→ nsp]`; `bake` з'являється, коли вибрано теку Mods) і живий лог. Кнопки: **Cancel build**, **Open output folder**, **Open stage logs**, **Copy output path**.
6. **Заберіть результат:** NSP-збирання пише `<output>/StardewMAPI-nx-<version>.nsp` і `nsp-manifest.json`; SD-збирання — `<output>/sdcard/`; в обох випадках створюється `<output>/build-manifest.json` (і лишається `build-plan.json`). Логи стадій лежать у `<workdir>/logs/<stage>.log`.
7. **Встановлення на Switch** — див. [Встановлення на Switch](#install-switch).

#### macOS — CLI

Той самий бінарник — і GUI, і CLI: без аргументів відкривається Builder, з аргументами запускається CLI (делегується вбудованому `bin/stardewmapi-nx`). Використовуйте `stardewmapi-nx-macos-arm64` на Apple Silicon або `stardewmapi-nx-macos-x64` на Intel; `--help` і `--version` обробляються на місці, без розпакування runtime.

```bash
chmod +x stardewmapi-nx-macos-arm64
./stardewmapi-nx-macos-arm64 --version
./stardewmapi-nx-macos-arm64 provision --dry-run     # показати, чого бракує / що буде встановлено
./stardewmapi-nx-macos-arm64 provision               # завантажити/налаштувати інструменти + зібрати образ тулчейну

./stardewmapi-nx-macos-arm64 doctor --game "$HOME/Stardew Valley" --mods "$HOME/Stardew Mods"
./stardewmapi-nx-macos-arm64 game inspect --path "$HOME/Stardew Valley" --mods "$HOME/Stardew Mods"
./stardewmapi-nx-macos-arm64 mods validate --mods "$HOME/Stardew Mods" --json -

# Модифікований NSP
./stardewmapi-nx-macos-arm64 build \
  --game-dir "$HOME/Stardew Valley" \
  --mods-dir "$HOME/Stardew Mods" \
  --workdir "$HOME/.cache/stardewmapi-nx" \
  --out-dir "$HOME/.cache/stardewmapi-nx/out" \
  --json-saves --nsp --keys "$HOME/.switch/prod.keys" --aot-mode optimized

# SD-пакет: та сама команда без --nsp --keys
./stardewmapi-nx-macos-arm64 build \
  --game-dir "$HOME/Stardew Valley" \
  --mods-dir "$HOME/Stardew Mods" \
  --workdir "$HOME/.cache/stardewmapi-nx" \
  --out-dir "$HOME/.cache/stardewmapi-nx/out" \
  --json-saves --aot-mode optimized
```

Додайте `--dry-run`, щоб надрукувати план стадій без запису файлів; `--help` або `build --help` перелічує всі опції. Із вихідного коду використовуйте `tools/stardewmapi-nx.sh` або `dotnet run --project src/StardewMAPI.Nx.Cli -- ...`.

### Опції CLI, результати та коди виходу (усі платформи)

Повний довідник — довідка CLI (`--help`, `build --help`, `provision --help`, ...). Основні опції:

| Опція | Призначення |
| --- | --- |
| `--game-dir <dir>` (аліаси `--game`, `--path`) | Тека встановлення Stardew Valley. |
| `--mods-dir <dir>` (аліас `--mods`) | Mod root folder; `build`/`plan` accept one root (multiple roots fail with `MULTIPLE_MODS_ROOTS`); baked when present. |
| `--workdir <dir>` | Робоча/кеш-тека стадій (типово `~/.cache/stardewmapi-nx`). |
| `--out-dir <dir>` (аліаси `--output`, `-o`) | Output directory for `build-manifest.json`, `nsp-manifest.json`, the `.nsp` or `sdcard/` (default: `STARDEWMAPI_NX_OUT_DIR` or `<workdir>/dist`). |
| `--nsp` / `--keys <path>` | Запустити стадію пакування NSP; шлях до `prod.keys` (лише читання, ніколи не копіюється й не друкується). |
| `--json-saves` | Згенерувати `SaveSerialization.dll` і перевести основне збереження на типізований JSON (`SJ01` + zlib). |
| `--no-bake` | Пропустити стадію bake, навіть якщо моди є. |
| `--aot-mode fast\|optimized` | Профіль AOT: `fast` (типово) або `optimized` (LLVM AOT + дедуплікація generic-коду; збирання довше, код менший і швидший). |
| `--lz4-xnb` | Транскодувати XNB LZX → чистий LZ4 на стадії package/NSP (типово вимкнено). |
| `--perf-logging` / `--no-perf-logging` | Примусово увімкнути або вимкнути діагностику продуктивності stage_patch (`--fps-profile` + `--save-timing`); у довідці CLI зазначено, що для прямих CLI-збірок вони увімкнені типово, а GUI-збірки передають `--no-perf-logging`, якщо не позначено *Performance logging*. |
| `--docker` / `--no-docker` | Force or disable Docker wrapping of the aot/link/nsp stages (default: auto - Docker on Windows/macOS, and on Linux without both devkitPro and mono-nx SDK). |
| `--fresh` | Перезапустити prepare з нуля (`stage_prepare.sh --clean`). |
| `--json`, `--dry-run`, `--help`, `--version` | JSON-вивід, друк плану без запису файлів, довідка, версія. |

**Результати:** `<output>/StardewMAPI-nx-<version>.nsp` + `nsp-manifest.json` або `<output>/sdcard/`; `<output>/build-manifest.json` і `build-plan.json`; логи стадій у `<workdir>/logs/<stage>.log`.

**Коди виходу:** `0` успіх; `1` помилка / невірний ввід (включно з помилкою завантаження, перевірки контрольної суми, розпакування чи збирання образу та провалом валідації); `2` помилка використання (невірні аргументи або невідома команда); `3` відсутня передумова або потрібна ручна дія (наприклад, Docker-демон не запущено); стадія збирання, що впала, передає власний ненульовий код виходу.

<a id="install-switch"></a>

### Встановлення на Switch (усі платформи)

**Варіант A — однофайловий NSP.** На CFW-консолі із signature-патчами (sys-patch/sigpatches) встановіть `<output>/StardewMAPI-nx-<version>.nsp` через DBI over MTP і запустіть новий homebrew-застосунок із домашнього меню. NSP встановлюється як звичайний homebrew-застосунок і містить Content, Mods і `smapi-internal` у своєму RomFS.

**Варіант B — SD-пакет.** Скопіюйте вміст `<output>/sdcard/` у корінь SD-карти, щоб вийшли `/switch/StardewMAPI-nx.nro` і `/switch/StardewMAPI-nx/...`, потім запустіть `/switch/StardewMAPI-nx.nro` із hbmenu.

**Перший запуск і runtime-дані (обидва варіанти):**

- Під час першого запуску лаунчер дзеркалить вбудовані дані в `/switch/StardewMAPI-nx/` за потребою: для NSP-збірок вбудовані `Mods/` і `smapi-internal/` копіюються з RomFS NSP на SD-карту (під час наступних запусків копіювання пропускається, якщо вбудоване дерево не змінилося), а `Content/ContentHashes.json` дзеркалиться в `/switch/StardewMAPI-nx/Content/`, тоді як сам Content читається з RomFS. SD-пакети вже містять `Content/`, `Mods/` і `smapi-internal/` у `/switch/StardewMAPI-nx/`.
- Наявні збереження Switch з офіційних даних збережень консолі імпортуються під час першого запуску.
- Дані та збереження лежать у `/switch/StardewMAPI-nx/home/`; логи — у `/switch/StardewMAPI-nx/logs/`, по одному логу лаунчера на запуск у `logs/launcher/launcher-*.log`; бекапи збережень SMAPI — у `/switch/StardewMAPI-nx/save-backups/`.
- Опційний `/switch/StardewMAPI-nx/managed.env` (по одному рядку `KEY=VALUE`) перевизначає параметри рантайму без перезбирання.

<a id="roadmap"></a>

## Плани

Проєкт стабільний у версії 1.1.3-hotfix. Далі — поступові покращення: більші колекції модів і більше патернів динамічних Harmony/транспайлерів, подальша оптимізація завантаження й часу кадру, загальне полірування.

<a id="credits"></a>

## Подяки

Особлива подяка авторам оригінальних проєктів:

- **Eric "ConcernedApe" Barone** та команді Stardew Valley — за гру.
- **Pathoschild і учасникам SMAPI** — за SMAPI, тулкіт і моддинг-екосистему.
- **jackson-72811** — за оригінальний Switch-Smapi, з якого почався цей порт.
- **Sickhead Games** і **команді MonoGame** — за MonoGame та консольні/Vulkan-бекенди.
- **Atmosphere-NX і UltraNX (redraz)** — за CFW/homebrew-екосистему для перевірки на залізі.
- **devkitPro, libnx, switch-tools, Mesa / NVK, SDL2 і FAudio** — за відкритий homebrew-тулчейн.
- **Andreas Pardeike та учасникам Harmony / MonoMod** — за Harmony і runtime-патчинг.
- **exelix11 і JohnUzoka** — за mono-nx / dotnet_runtime; **pixelomer і zxkzxx** — за незалежні роботи з LLVM AOT у mono-nx і дослідження Stardew на Switch.
- **masagrator** — за SaltyNX і протокол NX-FPS shared block.
- **StardewModders, розробникам NeXium, rlaphoenix (hacBrewPack) і SciresM (hactool)** — за reference-збірки, емулятор і пакування NSP.
- Усім авторам модів, тестувальникам і учасникам спільнот Stardew Valley та Switch homebrew.

Форк Switch-Smapi у `external/Switch-Smapi` вбудовано як плагін (no-JIT шар сумісності SMAPI, фасад `0Harmony`, семантика модів), а не як системний модуль Atmosphère.

<a id="docs"></a>

## Документація

- [Архітектура](docs/ARCHITECTURE.md) — компоненти, пайплайн, рантайм, обмеження.
- [Форки та апстріми](docs/FORKS.md) — опубліковані форки фундаменту, зміни, посилання.
- [Third-party notices](THIRD_PARTY_NOTICES.md) — ліцензії та посилання на апстріми.
- [README скриптів збирання](scripts/README.md) і [README GUI](src/StardewMAPI.Nx.Gui/README.md) — стадії, опції, маніфести та коди виходу.
- [Дизайн системи](docs/superpowers/specs/2026-12-19-stardewmapi-nx-design.md) і [журнал bring-up](docs/plans/2026-12-19-initial-plan.md).
- Дослідження та нотатки з продуктивності в [`docs/research/`](docs/research/).

<a id="license"></a>

## Ліцензія та правова інформація

- **Ліцензія проєкту:** [MIT](LICENSE) (Copyright © 2026 DreadLord025). Сторонні компоненти зберігають свої ліцензії — див. [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md) і [docs/FORKS.md](docs/FORKS.md).
- **Жодних пропрієтарних матеріалів:** репозиторій і релізи не містять ігрових файлів та ассетів Stardew Valley, бінарників модів, Nintendo SDK, Sickhead BRUTE, ключів консолі (`prod.keys`) і title keys.
- **Лише homebrew:** непідписаним NSP потрібна CFW/homebrew-консоль із signature-патчами. Проєкт для законного особистого використання з придбаною вами грою, не для піратства чи поширення ігрового контенту.
