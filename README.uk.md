[English](README.md) | [Русский](README.ru.md) | **Українська** | [中文](README.zh.md)

<div align="center">

# StardewMAPI-nx

**Офлайн-інструмент AOT-запікання модів і порт середовища виконання, який перетворює вашу власну настільну копію Stardew Valley 1.6.15.x і моди SMAPI на homebrew-збірку для Nintendo Switch (NRO, з експериментальним шляхом пакування в NSP).**

[![Status](https://img.shields.io/badge/status-early%20preview-F59E0B?style=for-the-badge)](#status)
[![License](https://img.shields.io/badge/license-MIT-22C55E?style=for-the-badge)](LICENSE)
[![Host](https://img.shields.io/badge/host-Windows%20%7C%20Linux-3B82F6?style=for-the-badge)](#requirements)
[![Target](https://img.shields.io/badge/target-Switch%20homebrew-E11D48?style=for-the-badge)](#architecture)
[![.NET](https://img.shields.io/badge/.NET-11-7C3AED?style=for-the-badge)](#requirements)
[![Toolchain](https://img.shields.io/badge/toolchain-Docker%20%7C%20WSL2-0EA5E9?style=for-the-badge)](#requirements)

</div>

> [!IMPORTANT]
> **Ранній попередній перегляд — стан розробки на 2026-12-21 (`main` @ `64ccc49`).** Хостовий збирач/CLI, WPF GUI, гейти аналізатора й ванільне середовище виконання Mono AOT справжні й придатні до використання, але порт ще не завершено.
>
> **Що працює сьогодні:** хостовий CLI `stardewmapi-nx` з оркестратором `build`, команди NSP (`nsp`, `build --nsp`, типово `--content-root romfs:/Content`), NSP-перевірки doctor і вбудований NSP `--zip`; Windows-додаток WPF з єдиною точкою входу (`StardewMAPI.nx.Builder`), що спирається на протестовану бібліотеку Core; уніфікований ванільний AOT NRO, який завантажується на реальній Switch V2 до титульного екрана й заходить на нову ферму; звук виправлено й перевірено на залізі; дисплей Design C v2 (типовий фізичний вивід 720p із логічною розкладкою 1920×1080, Повноекранний HD виправлено, Full HD вибирається) перевірено в NeXium; запис збережень працює з виправленим багом .NET 9/BCL у reflection-серіалізаторі `XmlSerializer` (прохід GamePatcher + автоматичний `patch-bcl` у `stage_aot.sh`); офіційні збереження Switch імпортуються лаунчером лише для читання, а основні файли збережень, стиснені zlib, розпаковуються; гейти сумісності аналізатора й детермінований звіт у Markdown/text/JSON; пакування непідписаного homebrew NSP перевірено на хості; запікання модів, API-проксі й фасад `0Harmony` перевірено на хості, а 82-модульний NRO з модами завантажується в NeXium.
>
> **Ще в роботі / відомо зламане:** **завантаження** збережень не працює для жодного збереження (виправлення в роботі); дисплей v2 ще потребує візуального тесту на залізі (включно з масштабуванням у док-станції/VI); вібрація (rumble) беззвучна (виправлення в роботі); нові гейти аналізатора позначають NPCMapLocations 3.5.2 як **Fail/Blocked**, бо PNG-контент модів декодується через SkiaSharp (виправлення керованого завантаження PNG/TMX-контенту в роботі); виконання модів на пристрої, перелінкований content-root NSP і встановлення/запуск NSP на залізі очікують перевірки; транспайлери/динамічний Harmony спроєктовано, але не реалізовано; WPF GUI перевірено лише компіляцією в headless-режимі, і він вимикає опції Full mod AOT, доки CLI їх не підтримує. Див. [Статус](#status) і [Дорожня карта](#roadmap).

---

## Зміст

- [Огляд](#overview)
- [Статус](#status)
- [Архітектура](#architecture)
- [Структура репозиторію](#layout)
- [Вимоги](#requirements)
- [Збирання й запуск](#building)
- [Правові аспекти та власність](#legal)
- [Дорожня карта та відомі обмеження](#roadmap)
- [Документація](#docs)
- [Ліцензія](#license)
- [Подяки та застереження](#credits)

---

<a id="overview"></a>

## Огляд

**StardewMAPI-nx** бере власну настільну інсталяцію **Stardew Valley 1.6.15.x** (Steam, GOG або еквівалентна локальна копія) і теку **модів SMAPI**, та збирає самодостатній **homebrew-образ для Nintendo Switch**, у якому гра й підтримувані моди скомпільовано заздалегідь (Mono AOT + LLVM) для ARM64 Horizon OS.

Конвеєр працює **офлайн на хості Windows або Linux**. Жодні файли гри, бінарники модів, консольні ключі чи дампи не поширюються разом із цим репозиторієм; усі вхідні дані залишаються на машині користувача.

| Це | Це не |
| --- | --- |
| Офлайн-збирач AOT для вашої власної настільної гри та модів SMAPI | Завантажувач модів для офіційної гри з eShop на Switch |
| Homebrew-збірка на відкритих компонентах (`mono-nx`, MonoGame DesktopVK, Mesa NVK, SDL2, FAudio, libnx) | Розповсюджувач Stardew Valley, модів, консольних ключів або дампів гри |
| Конвеєр попередньої (ahead-of-time) компіляції для ARM64 Horizon OS (без JIT, без інтерпретатора) | Середовище виконання з JIT; зміна набору модів завжди означає перезбирання |
| Незалежний дослідницький/homebrew-проєкт | Афілійований із ConcernedApe, SMAPI, Nintendo чи devkitPro або схвалений ними |

**Увесь конвеєр в одному рядку:** ваша гра + ваші моди → офлайн-патчинг IL + запікання Harmony → Mono AOT + LLVM → Switch NRO зі злінкованим Vulkan (або непідписаний homebrew NSP) → набір для SD-карти.

---

<a id="status"></a>

## Статус

> **Поточний етап:** активні Фаза 2 (введення в роботу середовища виконання) і Фаза 3 (офлайн-запікання SMAPI); ванільне середовище виконання вже пройшло перший запуск на залізі, а інтеграцію NSP CLI/doctor/content-root, WPF GUI та гейти/звіт аналізатора вже додано, тоді як завантаження збережень, перевірка дисплея v2 на залізі, вібрація, завантаження PNG/TMX-контенту модів, перелінкований content-root NSP і наскрізне залізо для NSP та реалізація транспайлерів залишаються відкритими.

### Що працює сьогодні

| Ділянка | Стан | Примітки |
| --- | --- | --- |
| **Хостовий збирач і CLI** | ✅ Працює | Рішення .NET 11 (`StardewMAPI-nx.sln`), CLI `stardewmapi-nx`, 13 тестових проєктів. Останні задокументовані лічильники за проєктами включають CLI **117**, Analyzer **34**, `Gui.Core` **81**, GamePatcher **131**, Baking **77**. `build` виконує справжній ланцюжок етапів (з опційним `--nsp` як етапом 7; `--nsp` типово задає для patch `--content-root romfs:/Content` із перевизначенням через `--content-root [ROOT]` / `--no-content-root`); `nsp` запускає пакування NSP; `doctor` містить NSP-перевірки + `nsp-content-root`; логи для кожного етапу, `build-manifest.json` і загорнуті в Docker `aot`/`link`/`nsp` на Windows/macOS. Робочий процес GitHub Actions визначено в `.github/workflows/ci.yml` (збирання/тести рішення + перевірки скриптів); у CI немає файлів гри чи заліза. |
| **Ванільний AOT NRO на залізі** | ✅ Працює | Завантажується на реальній **Switch V2 (Mariko, HOS 23.6.0, UltraNX 3.1 R4, handheld 1280×720)** до титульного екрана й заходить на нову ферму: графіка, ввід геймпада/D-pad, меню та скриптові діалоги NPC працюють. Уніфікований ванільний NRO (`StardewMAPI-nx-vanilla-unified.nro`, 234,922,704 Б, SHA-256 `f9ad8d51…a27b4c6`) — поточна базова лінія. |
| **Гейти аналізатора та звіт** | ✅ Реалізовано; перший тестовий мод тепер заблоковано | Гейти сумісності (`GateVerdict` Pass/Warn/Fail/Unknown, `ModKind`, `BakeDecision`; гейти `input`, `mod-entry`, `manifest`, `framework`, `dependencies`, `dynamic-code`, `harmony`, `native`, `unsupported-api`, `api-proxy`, `content`, `assets`, `runtime`) з практичними рекомендаціями. Детермінований звіт для користувача в Markdown/text/JSON (схема `stardewmapi-nx.analyzer-report/1`; окремий `stardewmapi-nx-analyzer analyze` або `scan` з `--report` і `--format`, 34 тести). NPCMapLocations 3.5.2 тепер **Fail/Blocked** (`MOD_CONTENT_PNG_UNSUPPORTED`: `IModContentHelper.Load` PNG → `ModContentManager.LoadRawImageData` → SkiaSharp/`libSkiaSharp`, 901 заглушений P/Invoke, керованого PNG-декодера ще немає); виправлення керованого завантаження PNG/TMX-контенту модів у роботі. |
| **Звук** | ✅ Виправлено, перевірено на залізі | Причина була в бекенді FAudio у MonoGame: `MGA_Buffer_InitializeXact` ніколи не заповнював `FAudioBuffer`, тож кожен звук із wave-bank XACT міксувався в тишу. `native/mgruntime/patches/monogame-faudio-xact.patch` заповнює його (а також виправляє тривалість ADPCM і додає діагностику `mg-audio:`); `sdl2-audio.patch` додає період аудіопристрою 1024 кадри й переносить мікшер SDL на ядро 2. Перший ненульовий мікс перевірено в NeXium; музику титульного екрана/SFX перевірено на залізі. |
| **Масштабування UI/світу та віконні режими** | ✅ Design C v2 злито; перевірено в NeXium, візуальна перевірка на залізі очікується | Design C (`577949c`) рендерить Stardew у фіксованій **логічній розкладці 1920×1080**, тоді як фізичний вивід Vulkan незалежний: типовий вивід тепер **1280×720** (масштабований viewport 0.6667), а **1920×1080 (Full HD) можна вибрати** в опціях Fullscreen. Нативний `MGG_GraphicsDevice_SetOutputResolution` + compat `SwitchDisplay`/`DisplayModeCollection` (`monogame-switch.patch`, `monogame-stardew-compat.patch`) виправляють раніше зламану комбінацію **Fullscreen + HD** і зберігають Windowed/Borderless із виводом 720p. Матриця з 4 комбінацій у NeXium (Windowed, Borderless, Fullscreen HD, Fullscreen Full HD) проходить на 60 Гц з 0 помилок, плюс `mg-smoke2` PASS; перезберіть `native/mgruntime` + `native/monogame-compat` і перелінкуйте для нових libs/DLL. Візуальний тест на залізі (усі чотири режими, живе перемикання 1280↔1920, `startup_preferences`) і масштабування в док-станції/VI досі очікуються. |
| **Запис збережень** | ✅ Виправлено в конвеєрі | Перший крах під час збереження був справжнім багом .NET 9 BCL у reflection-`XmlSerializer` (`ReflectionXmlSerializationWriter.WriteStructMethod` шукав `ShouldSerialize*` з `DeclaredOnly`; `Item.ShouldSerializeparentSheetIndex` є успадкованим). Виправлено проходом GamePatcher `add-item-should-serialize-overrides` (46 конкретних типів `Item`) **і** `patch-bcl` у SDK-збірці `System.Private.Xml.dll` (прапорці writer 62→60, reader `ResolveAddMethod`). `stage_aot.sh` застосовує BCL-патч автоматично у своєму типовому режимі `auto` й записує його в `aot-manifest.json` (`bclPatch`). Настільна проба: 19/19 предметів серіалізуються й успішно проходять round-trip, XML ідентичний динамічному серіалізатору. |
| **Завантаження збережень** | ❌ Зламано; виправлення в роботі | Тест уніфікованого NRO на залізі показав, що **завантаження збережень не працює для жодного збереження**; причина досліджується (шлях завантаження збережень через рефлексію/`SaveGame` на mono-nx). Патч BCL-reader від `AmbiguousMatchException` уже в конвеєрі, але повне завантаження збережень ще не підтверджено на залізі. |
| **Імпорт офіційних збережень Switch** | ✅ Імпорт перевірено на залізі; доповнення zlib очікує повторної перевірки на залізі | Лаунчер відкриває дані збережень офіційної гри **лише для читання**, дзеркалить їх на SD і копіює `SaveGameInfo` та основний файл збереження до теки збережень гри (перемагає перший імпорт; дані консолі ніколи не записуються). Прогін на залізі підтвердив монтування лише для читання й імпорт. Офіційна Switch-версія 1.6.15.13 стискає основний файл збереження zlib (`78 9C`), тоді як `SaveGameInfo` лишається звичайним XML; `switch_saves.c` тепер розпізнає zlib RFC 1950 і розпаковує його (обмеження 64 МіБ, відкат до сирих даних, просувається лише XML-вивід). Перевірено на хості на справжніх офіційних файлах, перевірено лінкуванням і завантаженням у NeXium; повторна перевірка на залізі очікується. Резервна тека: `sdmc:/switch/StardewMAPI-nx/saves-import/`. |
| **Пакування NSP і CLI** | 🟡 CLI + під'єднання content-root перевірено на хості; перелінковування + залізо очікуються | `scripts/stage_nsp.sh` збирає непідписаний homebrew NSP із вбудованим Content через hacbrewpack v3.05 (`elf2nso` → `npdmtool` → `nacptool` → RomFS → `hacbrewpack` → перевірка PFS0/hactool); e2e-збирання на хості дало NSP 678,531,800 Б з NPDM/IVFC GOOD. Інтеграція CLI завершена: `stardewmapi-nx nsp`, `build --nsp` (етап 7 після `package`), `--from-stage nsp`, перевірки `doctor` (`nsp-files`, `nsp-toolchain`, `nsp-hacbrewpack`, `nsp-keys`, `nsp-content`, `nsp-output`, `nsp-content-root`), `--no-content` для smoke-NSP і вбудований `--zip` (`StardewMAPI-nx-<version>-nsp.zip` з NSP + `nsp-manifest.json`, stdlib `ZipFile`). Ланцюжок content-root уже додано (`e1c66f2`, під'єднання CLI `c6e1423`): прохід GamePatcher `nsp-content-root` (13-й прохід, вмикається через `--content-root`; `GameRunner..ctor` вибирає `STARDEWMAPI_NX_CONTENT_ROOT` або `Content`; `LocalizedContentManager.GetContentRoot()` повертає `/stardew/Content`), `stage_patch.sh --content-root [ROOT]` (типово `romfs:/Content`, записується в `patch.json`), `build --nsp` типово використовує `--content-root romfs:/Content` (з перевизначеннями `--content-root [ROOT]` / `--no-content-root` і попередженнями в плані/після прогону), дзеркалення лаунчером `romfs:/Content/ContentHashes.json`, `romfs:/smapi-internal` і `romfs:/Mods` на SD (конфіги користувача зберігаються), шляхи Baking `/stardew/Mods` і `contentRoot` у `nsp-manifest.json`. Тести CLI: 117; справжні запуски NSP із CLI перевірено лише через dry-run/фейкові скрипти. Залишається: перелінкувати + e2e NSP із цим проходом (наявний e2e NSP створено до нього; запускати з вилученим SD Content), справжнє збирання NSP із CLI у контейнері, встановлення/запуск через DBI на залізі, опційно `.nsz`. |
| **Запікання модів, проксі, Harmony** | 🟡 Перевірено на хості; запуск на пристрої очікується | Форк SMAPI без JIT, офлайн Patcher (prefix/postfix/finalizer), проходи GamePatcher (13; `nsp-content-root` під прапорцем `--content-root`), `Baking` (`BakedModCatalog.g.cs`, `BakedMods.csproj`, виконуваний bootstrap), `Proxies` (проксі `GetApi<T>`), `ContentReaders` (333/333 рядків XNB-reader'ів; шрифтові атласи DXT1/3/5) і AOT-безпечний стаб-фасад `0Harmony` — усе працює на хості. NPCMapLocations 3.5.2 запечено наскрізь, а його extras + ContentReaders лінкуються в **82-модульний NRO** (268,237,676 Б, SHA-256 `147a40da…511e`), який завантажується в NeXium (бінарник із патченою купою) на 60 Гц з 0 помилок — але нові гейти аналізатора позначають його як Blocked під час виконання, доки не з'явиться кероване завантаження PNG/TMX-контенту модів (див. рядок «Аналізатор»). Справжнє завантаження й виконання модів на залізі ще не підтверджено; бюджет лінкування тісний. |
| **Транспайлери / динамічний Harmony** | 📐 Дизайн надано; реалізація очікується | [`docs/research/transpiler-harmony.md`](docs/research/transpiler-harmony.md) описує офлайн-хост транспайлера часу збирання зі справжнім Harmony 2.3.3 (ізольований ALC, захоплення `CodeInstruction`/`ILGenerator` назад у Cecil IL), поверхню фасаду часу лінкування, ін'єкцію з урахуванням EH, статичний оцінювач місць виклику для динамічних `Harmony.Patch`/`PatchProcessor` і виправлення багів плану-контракту. Реалізації ще немає; поточний Patcher досі підтримує лише атрибутні prefix/postfix/finalizer. |
| **Вібрація (rumble)** | ❌ Беззвучна; виправлення в роботі | Вібрація Switch/SDL2 неактивна (стандартний драйвер SDL2 для Switch не повідомляє про підтримку вібрації, а SMAPI-хост залишає хук вібрації невстановленим). Триває робота над нативним мостом вібрації. |
| **GUI / єдина точка входу** | ✅ Реалізовано (Windows WPF); перевірено headless | `StardewMAPI.nx.Builder` (`src/StardewMAPI.Nx.Gui`, `net11.0-windows`, лише вбудований WPF, без NuGet) + тестована `src/StardewMAPI.Nx.Gui.Core` (81 тест). Одновіконна форма для гри/модів/`prod.keys`/виводу/title/іконки/версії, пакета NSP чи SD, мінімального AOT, `--zip`, режиму Docker і розширених перевизначень; 15-перевірочний preflight/doctor із підказками виправлень; запускає `stardewmapi-nx build`, транслює живий лог, показує чипи етапів (`prepare → patch → bake → aot → link → package → nsp`), підтримує скасування, читає `build-manifest.json` і зберігає налаштування в `%APPDATA%\StardewMAPI-nx\gui-settings.json`. WPF-додаток перевірено лише компіляцією в headless-режимі (інтерактивний UI не випробовувався). CLI тепер анонсує `--content-root`/`--no-content-root`, тож поле content-root/перевірка можливостей у GUI працюють, а збірки NSP успадковують типовий `romfs:/Content` із CLI; **Full** mod AOT лишається вимкненим, доки CLI не анонсує full AOT inputs. Вміст ключів ніколи не відображається, не логується, не копіюється й не зберігається. |
| **Екранна клавіатура (OSK)** | ❌ Не реалізовано | Введення тексту в грі працює; системна програмна клавіатура не під'єднана (низький пріоритет). |

### Перевірена базова лінія

- **Еталонне залізо:** Nintendo Switch V2 (Mariko), HOS 23.6.0, CFW UltraNX 3.1 R4 (на базі Atmosphere), handheld 1280×720; офіційна Stardew Valley 1.6.15.13 (Global `0100E65002BB8000`, Japan `01009DF004CBC000`).
- **Уніфікований ванільний NRO:** 72 AOT-модулі, 235,603/236,399 методів, AOT `.text` 104,222,256 Б, BCL-патч застосовано, NRO 234,922,704 Б; завантажується в NeXium на 60 Гц з 0 помилок і перевірений на залізі на Switch V2.
- **Докази збережень/імпорту:** `launcher.log` із заліза показує запуск `mg-audio:`, монтування/імпорт офіційного збереження лише для читання через `switch-saves:` і цілі глибини 1920×1080; завантаження збережень у тому самому прогоні досі не працює.
- **Цикл розробки:** NeXium 0.1.0 на Windows (лише NRO, без ключів/прошивки; видаляйте застарілий `<homebrew_dir>/<name>.nro` перед кожним запуском) і реальне залізо через MTP (`tools/mtp-tool`).

---

<a id="architecture"></a>

## Архітектура

StardewMAPI-nx має **офлайн-збирання на хості** (`.NET 11` на Windows/Linux) і **homebrew-середовище виконання**, злінковане в NRO/NSP.

### Конвеєр збирання

```mermaid
flowchart LR
    subgraph Inputs["Вхідні дані користувача"]
        G["Настільна гра<br/>Stardew Valley 1.6.15.x"]
        M["Моди SMAPI"]
        S["Необов'язковий overlay ресурсів Switch"]
        K["prod.keys<br/>(лише NSP, ніколи не копіюються)"]
    end

    subgraph Host["Хостовий конвеєр — stardewmapi-nx CLI / scripts/stage_*.sh"]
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
    P5 --> O1["Набір для SD<br/>NRO + Content + моди"]
    P6 --> O2["Homebrew NSP<br/>(+ опційний -nsp.zip)"]
```

| Етап | Що він робить | Основні результати |
| --- | --- | --- |
| **`stage_prepare.sh`** | Перевіряє теку гри (`Content/`, `Stardew Valley.dll`, `MonoGame.Framework.dll`), копіює Content/збірки/моди/overlay до робочої теки поза репозиторієм. | `prepare.json`, підготовлені `game/`, `mods/`, `overlay/` |
| **`stage_patch.sh`** | Виконує офлайн IL-проходи `GamePatcher` над `Stardew Valley.dll` (+ опційно `Newtonsoft.Json.dll`), за потреби підставляє compat-DLL MonoGame 3.8.6.1 і `ContentReaders.dll` (`--content-readers`), запускає Harmony-`Patcher` для модів, коли існують DLL модів, і генерує P/Invoke-стаби (`NativeStubs`). Проходи охоплюють стаби настільних сервісів (`stub-sdk`, буфер обміну, завершення процесів, клавіатура, локальна мультиплеєрна гра, deep cloner, знімки екрана), перемикання глифів контролера, видалення динамічного коду LZ4/Newtonsoft, `register-baked-content-readers`, `add-item-should-serialize-overrides` і керований прапорцем прохід `nsp-content-root` (`--content-root [ROOT]`, типово `romfs:/Content`, записується в `patch.json`). | `patch/game/managed/`, `game-patch-report.json`, `native-stubs/pinvoke_stubs.c`, `patch.json` |
| **`stage_bake.sh`** | На хості (коли присутні моди): планує/застосовує підтримувані Harmony-патчі модів, генерує й компілює `BakedMods.dll` (каталог + API-проксі + виконуваний bootstrap), готує no-JIT `StardewModdingAPI.dll` + замикання, фасад `0Harmony` і DLL модів у `aot-inputs/`, а також за замовчуванням патчить динамічні делегати `Newtonsoft.Json.dll`. `--minimal-aot-inputs` зменшує набір середовища виконання. | `catalog/`, `BakedMods.dll`, `aot-inputs/`, `bake.json`, `smapi-internal/` |
| **`stage_aot.sh`** | Автоматично патчить SDK net9.0-libnx `System.Private.Xml.dll` через `GamePatcher.Cli patch-bcl` (якщо не вимкнено), обрізає через ILLink, збільшує пули трамплінів mono (напр., `ntrampolines=65536`, `nimt-trampolines=65536`), компілює кожен модуль через `mono-aot-cross` (`full,static,direct-icalls,direct-pinvoke`), перевіряє MVID/SHA-256 між trimmed і RomFS. Підтримує додаткові корені модів і `--extra-library-trim`, щоб вкластися в бюджет AOT `.text`. | AOT-об'єкти, `romfs/` (trimmed DLL + `icudt77l.dat`), `mono_aot_modules.h`, `aot-manifest.json` |
| **`stage_link.sh`** | Збирає нативний лаунчер (`src/native`) і статично лінкує AOT-об'єкти, середовище виконання mono-nx, ICU, libnx, libmgruntime/SDL2/FAudio, NVK `libvulkan.a`, P/Invoke-стаби, BCL-native стаби й лінкер-скрипт таблиці AOT-методів. | `StardewMAPI-nx.elf`, `StardewMAPI-nx.nro`, `.map`, `.nacp`, `link-manifest.json` |
| **`stage_package.sh`** | Збирає `sdcard/` (`switch/StardewMAPI-nx.nro`, `stardew/Content`, `mods-builtin.json`, опційний zip; розкладка SD нижче). У режимі запечених модів готує `smapi-internal/`, теки модів лише з даними (DLL лишаються AOT-скомпільованими в RomFS) і `mods-builtin.json`, похідний від `bake.json`. SD-пакетний zip (`--zip`) досі потребує `zip` у PATH хоста. | `sdcard/`, `package-manifest.json`, опційний `.zip` |
| **`stage_nsp.sh`** | Запускається через `stardewmapi-nx nsp` або `build --nsp` (завжди після `package`, або через `--from-stage nsp`, або напряму): збирає непідписаний homebrew NSP із вбудованим `Content/` у RomFS `/Content`, опційними `smapi-internal/` і даними модів, перевіряє парсером PFS0 + `hactool`, пише `nsp-manifest.json`. Ключі монтуються лише для читання, і логуються тільки назви ключів. CLI додає загортання в Docker, preflight, опційний вбудований NSP-zip і звітування про артефакти. | `StardewMAPI-nx-<version>.nsp`, `nsp-manifest.json`, опційний `StardewMAPI-nx-<version>-nsp.zip` |

`stardewmapi-nx build` оркеструє `prepare → patch → [bake] → aot → link → package`; з `--nsp` він додає етап `nsp` із порядковим номером 7 після `package`, а `stardewmapi-nx nsp` виконує лише етап NSP (за замовчуванням на Windows/macOS загорнутий у контейнер тулчейну, з `prod.keys`, змонтованими лише для читання). Хостові етапи виконуються через bash (на Windows — Git for Windows/MSYS2 bash; заглушка WSL `System32` пропускається); `aot`, `link` і `nsp` за замовчуванням на Windows/macOS загорнуті в закріплений контейнер тулчейну. Кожен етап пише лог у `<workdir>/logs/<stage>.log`; прогін записує `<output>/build-manifest.json` (статуси етапів, тривалість, аргументи, логи, SHA-256 артефактів і зведення `Nsp`, коли його запитано). `--zip` передається до `stage_package.sh` і для `nsp`/`build --nsp` також створює `<output>/StardewMAPI-nx-<version>-nsp.zip` (NSP + `nsp-manifest.json`) через stdlib-записувач `ZipFile` — зовнішній `zip` для NSP-архіву не потрібен.

### CLI (`stardewmapi-nx`)

| Команда | Призначення |
| --- | --- |
| `doctor` | Перевірка .NET, Docker/WSL, образу тулчейну, stage-скриптів, підмодуля, NeXium, тестових NRO, `mtp-tool`, опційного шляху до гри; NSP-перевірки (`nsp-files`, `nsp-toolchain`, `nsp-hacbrewpack`, `nsp-keys`, `nsp-content`, `nsp-output`, `nsp-content-root`) через `--workdir`, `--keys`, `--content-dir`, `--output`. |
| `game inspect` / `inspect` | Перевірка настільної інсталяції гри й сканування маніфестів модів. |
| `mods inspect`, `mods validate` | Сканування тек модів, розв'язання залежностей/порядку завантаження, аналіз DLL модів. |
| `analyze` | Статичний аналіз Mono.Cecil із гейтами сумісності (`GateVerdict` Pass/Warn/Fail/Unknown, `ModKind`, `BakeDecision`, 13 гейтів), перевірками Harmony/динамічного коду/нативного коду/API-проксі/контенту й рекомендаціями. Окремий `stardewmapi-nx-analyzer` (`analyze` або `scan`, `--report <path-or->`, `--format markdown/text/json`) пише детермінований звіт для користувача (`stardewmapi-nx.analyzer-report/1`). |
| `plugin list` / `plugin probe` | Огляд вбудованого плагіна `Switch-Smapi` і позначення частин, призначених лише для Atmosphere, як неактивних. |
| `plan` | План збирання лише для читання (розв'язання + аналіз + внесок плагінів). |
| `build` | Запуск справжнього офлайн-конвеєра: `--game-dir`, `--mods-dir`, `--workdir`, `--output`, `--overlay`, `--monogame-dll`, `--content-readers`/`--no-content-readers`, `--smapi-dll`/`--smapi-dir`, `--build-harmony`, `--no-bake`, `--fresh`, `--from-stage <stage>` (prepare, patch, bake, aot, link, package або nsp), `--skip`, `--inputs-dir`, `--docker`/`--no-docker`, `--docker-image`, `--zip`, `--dry-run`, `--json`, `--content-root [ROOT]` / `--no-content-root`. З `--nsp`: `--keys`, `--content-dir`/`--no-content`, `--user-content`, `--link-dir`, `--title-id`, `--title`, `--author`, `--icon`, `--key-generation`, `--hacbrewpack`, `--hactool`, `--no-mod-data`. `--nsp` типово задає content-root для patch як `romfs:/Content`. |
| `nsp` | Запуск лише етапу NSP (`scripts/stage_nsp.sh`) над наявними результатами лінкування + Content; ті самі NSP-опції плюс `--content-dir`/`--no-content`, `--zip`, `--dry-run`, `--json`. |
| `version`, `help` | Інформація про версію та використання. |

Автоматичні ContentReaders: коли виконується етап патчингу й не задано явно `--content-readers`/`--no-content-readers`, CLI спершу запускає `stardewmapi-nx-content-readers generate … --compile` і передає результат у `stage_patch.sh`.

### Стек середовища виконання

```mermaid
flowchart TB
    NRO["Вхід NRO (libnx) — src/native/main.c<br/>romfsInit · AOT-модулі · mono_jit_exec (MONO_AOT_MODE_FULL)"]
    SAVES["switch_saves.c<br/>імпорт офіційних збережень лише для читання + zlib inflate"]
    NRO --> SAVES --> MONO
    MONO["середовище виконання mono-nx Mono — статичний AOT, без JIT"]
    MONO --> GAME["Stardew Valley.dll (AOT, пропатчений GamePatcher)<br/>+ ContentReaders.dll + пропатчений BCL System.Private.Xml"]
    MONO --> HOST["SMAPI-хост без JIT (збірки з модами)<br/>BakedModBootstrap.Main → SwitchPlatformHost → EmbeddedEntry.Run → SCore.RunEmbedded"]
    HOST --> MODS["Запечені моди (AOT): BakedMods, DLL модів, фасад 0Harmony, патчений Newtonsoft"]
    GAME --> MG["MonoGame DesktopVK — libmgruntime.a + патчений SDL2 + FAudio"]
    MG --> NVK["Mesa NVK — статична libvulkan.a, VK_NN_vi_surface"]
    NVK --> GPU["GPU Tegra X1 через Horizon OS"]
    GAME --> SD["сховище sdmc: — Content, збереження, логи, моди"]
    HOST --> SD
```

- **Лаунчер (`src/native/`)**: точка входу NRO на libnx. Створює теки на SD, задає POSIX-кореневі `HOME`/`XDG_*`/`TMPDIR`, ініціалізує RomFS і mono-nx (`aot_config.ini`, ICU, небуферизований `sdmc:/stardew/logs/launcher.log`, розщеплення обмеженої купи в `shared/heap.c`), реєструє AOT-модулі (CoreLib першим), за потреби дзеркалить `romfs:/Content/ContentHashes.json` і задає `STARDEWMAPI_NX_CONTENT_ROOT` для збірок NSP, виконує імпорт збережень лише для читання, відкриває налаштовану вхідну збірку (`/Stardew Valley.dll`, або `/BakedMods.dll` для запечених модів) у `MONO_AOT_MODE_FULL`, а потім чисто виходить у hbmenu.
- **Нативні патчі середовища виконання (`native/mgruntime/patches/`)**:

  | Патч | Призначення |
  | --- | --- |
  | `sdl2-vulkan.patch` | Драйвер SDL2 для Switch: підтримка вікон Vulkan WSI, виправлений віртуальний дисплей 1920×1080, хук `SetWindowResizable`, без скидання до 1280×720 під час від'єднання від док-станції. |
  | `sdl2-audio.patch` | Період аудіопристрою 1024 кадри, мікшер SDL на ядрі 2, зміни аудіо з обмеженим очікуванням. |
  | `monogame-switch.patch` | Адаптація MonoGame DesktopVK Native/SDL для Switch (dlshim `"mgruntime"`, мапінг контролера Switch, `SDL_GetDesktopDisplayMode` як `CurrentDisplayMode`). |
  | `monogame-buffer-sync.patch` | VMA flush для некоґерентних буферів CPU→GPU і безпечне відкидання буферів in-flight (виправляє розірвані/мерехтливі спрайти на NVK). |
  | `monogame-vma-errors.patch` | Перевірки/діагностика помилок VMA, очищення staging, менше витоків пам'яті. |
  | `monogame-faudio-xact.patch` | Заповнює `FAudioBuffer` у `MGA_Buffer_InitializeXact` (музика/SFX XACT), правильна тривалість ADPCM, діагностика `mg-audio:`. |

- **Керована сумісність MonoGame (`native/monogame-compat/`)**: збирає `MonoGame.Framework.dll` на базі MonoGame 3.8.6.1 із застарілим API-поверхом 3.8.0.1641, на який посилається Stardew 1.6.15 (96 типів / 454 члени), плюс виправлення дисплея в `patches/monogame-stardew-compat.patch`.
- **SMAPI без JIT (`external/Switch-Smapi`, вбудований плагін)**: форк SMAPI 4.5.2 із режимом збирання `SMAPI_NO_JIT`, `IPlatformHost`/`IBakedModCatalog`/`EmbeddedEntry.Run`, `HarmonyPlanRegistry` і AOT-безпечним стаб-фасадом `0Harmony`. Хостовий адаптер (`src/StardewMAPI.Nx.Host`) реалізує POSIX-кореневі шляхи SD і залишає опційні хуки геймпада/вібрації невстановленими. Патчинг Atmosphere `exefs/subsdk9`, `main.npdm`, генерація IPS і bootstrap SD-логера тут неактивні.
- **Офлайн-конвеєр модів**: гейти сумісності аналізатора + звіт (fail/warn/pass для кожного гейту, рішення про запікання) → `Patcher` (атрибутні prefix/postfix/finalizer, `__state`, аргументи ref/out, `__instance`/`__result`/`__N`/`___field`; транспайлери, динамічні виклики `Harmony.Patch`, інстансні патчі та цілі з обробниками винятків (EH) не підтримуються) → каталог/проксі/bootstrap `Baking` → фасад `0Harmony` + `HarmonyPlanRegistry` + патчений `Newtonsoft.Json` → AOT. `ContentReaders` мапить усі 333 рядки XNB-reader'ів (323 реєстрації + 10 попередньо зареєстрованих) і декодує шрифтові атласи DXT1/3/5. Аналізатор тепер блокує NPCMapLocations 3.5.2 на `MOD_CONTENT_PNG_UNSUPPORTED`, доки не буде додано кероване завантаження PNG/TMX-контенту модів; транспайлери/динамічний Harmony мають дизайн (`docs/research/transpiler-harmony.md`), але реалізації ще немає.
- **Інструменти XNB/контенту (`StardewMAPI.Nx.Xnb`, `StardewMAPI.Nx.SwitchAssets`)**: парсер XNB v5 (LZX/LZ4), аудит reader'ів/ефектів, diff контенту PC проти Switch і планувальник опційного overlay.

### Розкладка SD-карти та збережень

Керовані шляхи мають POSIX-корінь під `/stardew/...`; лаунчер після завантаження збірок RomFS змінює поточну теку на `sdmc:/stardew`, тож вони розв'язуються на SD-карті:

```text
sd root (sdmc:)
├── switch/
│   ├── StardewMAPI-nx.nro          # розкладка пакування (stage_package.sh: sdcard/switch/StardewMAPI-nx.nro)
│   └── StardewMAPI-nx/
│       ├── StardewMAPI-nx.nro      # шлях розгортання NRO, який використовувався в тестах на залізі
│       └── saves-import/           # необов'язкова резервна тека для офіційних збережень (напр., бекапи DBI/JKSV)
└── stardew/
    ├── Content/                    # ігровий Content (режим NRO/SD; у режимі NSP сюди також дзеркалиться ContentHashes.json)
    ├── Mods/<folder>/              # файли даних модів (маніфест, ресурси, i18n); DLL скомпільовані AOT
    ├── smapi-internal/             # конфіг/метадані/чорний список/i18n SMAPI для збірок із запеченими модами
    ├── logs/launcher.log           # лог лаунчера/середовища виконання (конфігурація заліза)
    ├── official-save-data/         # дзеркало даних збережень офіційної гри лише для читання
    └── home/
        ├── .config/StardewValley/
        │   ├── Saves/              # збереження гри: <farm>_<id>/{SaveGameInfo, <farm>_<id>}
        │   └── startup_preferences
        └── .local/share/StardewValley/ErrorLogs/
```

**Імпорт офіційних збережень Switch.** Перш ніж Mono запуститься, `src/native/switch_saves.c` перелічує користувацькі дані збережень консолі для Stardew (`0100E65002BB8000` Global, `01009DF004CBC000` Japan), відкриває їх лише для читання, дзеркалить у `sdmc:/stardew/official-save-data/` і імпортує теки, що містять `SaveGameInfo`. Основний файл збереження офіційної Switch 1.6.15.13 стиснений zlib (`78 9C`); імпортер визначає zlib RFC 1950, потоково зчитує його в буфер з обмеженням 64 МіБ, просуває лише провалідований XML (`SaveGameInfo` + основний файл збереження) і в разі будь-якої помилки розпакування/формату відкатується до сирого копіювання. Наявні збереження зберігаються (перемагає перший імпорт); дані збережень консолі ніколи не записуються, а експорт назад на консоль не реалізовано.

**Робота над content-root для NSP.** Ланцюжок content-root уже додано (`e1c66f2`, під'єднання CLI `c6e1423`): прохід GamePatcher `nsp-content-root` переписує `GameRunner..ctor`, щоб вибирати корінь контенту з `STARDEWMAPI_NX_CONTENT_ROOT` (інакше `Content`), і змушує `LocalizedContentManager.GetContentRoot()` повертати `/stardew/Content`; `stage_patch.sh --content-root [ROOT]` (типово `romfs:/Content`) вмикає прохід і записує `contentRoot` у `patch.json`; `stage_nsp.sh` вбудовує `Content/` у `romfs:/Content` і записує `contentRoot` у `nsp-manifest.json`. `build --nsp` типово задає етапу patch `--content-root romfs:/Content` (перевизначення через `--content-root [ROOT]` або відмова через `--no-content-root`), а `doctor` додає перевірку `nsp-content-root`. Лаунчер виявляє `romfs:/Content/ContentHashes.json`, задає `STARDEWMAPI_NX_CONTENT_ROOT=romfs:/Content` і дзеркалить `ContentHashes.json`, `romfs:/smapi-internal` і `romfs:/Mods` на SD (зберігаючи наявні конфіги користувача, як-от `config.json`; файли лише на SD не чіпаються), а Baking тепер генерує шляхи `/stardew/Mods/<folder>`. Шляхи SMAPI-хоста мають POSIX-корінь і зондують RomFS щодо Content. Залишається: перелінкувати NSP із цим проходом, виконати справжнє збирання NSP із CLI у контейнері з вилученим SD Content і встановити/запустити через DBI на залізі.

---

<a id="layout"></a>

## Структура репозиторію

```text
StardewMAPI-nx/
├── README.md · README.ru.md · README.uk.md · README.zh.md
├── LICENSE · THIRD_PARTY_NOTICES.md · global.json · StardewMAPI-nx.sln
├── src/
│   ├── StardewMAPI.Nx.Cli/              # CLI `stardewmapi-nx` + справжній оркестратор збирання
│   ├── StardewMAPI.Nx.Core/             # пошук/перевірка гри, граф модів, розбір маніфестів
│   ├── StardewMAPI.Nx.Analyzer/ (+ .Cli) # статичний Cecil-аналіз, гейти сумісності + звіт
│   ├── StardewMAPI.Nx.Patcher/ (+ .Cli)  # офлайн Harmony-сканер/план/застосувач IL
│   ├── StardewMAPI.Nx.GamePatcher/ (+ .Cli) # IL-проходи гри/Newtonsoft + BCL patch-bcl
│   ├── StardewMAPI.Nx.Baking/ (+ .Cli)  # каталог BakedMods, інтеграція проксі, bootstrap, джерела хоста
│   ├── StardewMAPI.Nx.Proxies/ (+ .Cli) # сканер GetApi<T> + генератор reflection-проксі
│   ├── StardewMAPI.Nx.ContentReaders/ (+ .Cli) # активація XNB-reader'ів + декодери DXT (ContentReaders.dll)
│   ├── StardewMAPI.Nx.Xnb/ (+ .Cli)     # парсер XNB v5/LZX/LZ4, аудит контенту/ефектів
│   ├── StardewMAPI.Nx.NativeStubs/ (+ .Cli) # сканер P/Invoke + генератор C-стабів
│   ├── StardewMAPI.Nx.Packaging/        # помічники пакування SD payload / NRO
│   ├── StardewMAPI.Nx.SwitchAssets/ (+ .Cli) # diff Content PC-проти-Switch + планування overlay
│   ├── StardewMAPI.Nx.Gui/              # WPF-застосунок єдиної точки входу (StardewMAPI.nx.Builder, Windows)
│   ├── StardewMAPI.Nx.Gui.Core/         # тестована логіка GUI: preflight, аргументи, розбір логів/етапів, налаштування
│   ├── StardewMAPI.Nx.Plugins.Abstractions/ · StardewMAPI.Nx.Plugins.SwitchSmapi/ # хост плагінів + адаптер
│   ├── StardewMAPI.Nx.Host/             # хостовий AOT-майданчик Switch (не в .sln; потрібен справжній no-JIT SMAPI)
│   └── native/                          # нативний лаунчер: main.c, switch_saves.c, Makefile, aot_config.ini, shared/, stubs/
├── tests/                               # 13 тестових проєктів xUnit (+ fixtures/StubSmapi, без файлів гри)
├── scripts/                             # stage_{prepare,patch,bake,aot,link,package,nsp}.sh, build_hacbrewpack.sh,
│                                        # common.sh, aot-trim/, docker/Containerfile.toolchain, nsp/
├── native/                              # mgruntime (DesktopVK+SDL2+FAudio), monogame-compat, smoke, vk-smoke, hello, xml-probe
├── external/Switch-Smapi/               # git-підмодуль — no-JIT форк SMAPI 4.5.2 + фасад 0Harmony (закріплено c3eaa12)
├── tools/                               # обгортки stardewmapi-nx.{sh,ps1}, mtp-tool (помічник MTP для Switch на Windows)
├── docs/
│   ├── ARCHITECTURE.md                  # архітектура та відповідальність компонентів
│   ├── research/                        # дослідницькі нотатки й докази (індекс у розділі Документація README)
│   ├── plans/2026-12-19-initial-plan.md # чекліст реалізації та журнал bring-up
│   └── superpowers/specs/               # специфікація дизайну
└── .github/workflows/ci.yml             # збирання/тести на Linux, синтаксис скриптів і smoke --help, перевірка підмодуля
```

| Шлях | Вміст |
| --- | --- |
| `src/` | Хостові бібліотеки й CLI на .NET 11: `Cli`, `Core`, `Analyzer`, `Patcher`, `GamePatcher`, `Baking`, `Proxies`, `ContentReaders`, `Xnb`, `NativeStubs`, `Packaging`, `SwitchAssets`, `Plugins.*`, `Host`, `Gui` / `Gui.Core` (WPF-збирач + тестоване ядро), а також `src/native/` (лаунчер для Switch). |
| `tests/` | 13 тестових проєктів xUnit для бібліотек/CLI, ядра GUI, проб згенерованого коду й середовища виконання, та фікстури (без файлів гри). |
| `scripts/` | Канонічні stage-скрипти (`stage_prepare`, `stage_patch`, `stage_bake`, `stage_aot`, `stage_link`, `stage_package`, `stage_nsp`), `common.sh`, `build_hacbrewpack.sh`, `aot-trim/`, `docker/Containerfile.toolchain`, `nsp/`. |
| `native/` | Нативні компоненти/bring-up середовища виконання: `mgruntime` (DesktopVK + патчений SDL2 + FAudio), `monogame-compat`, `hello`, `smoke`, `vk-smoke`, `xml-probe`. |
| `external/` | Git-підмодуль `Switch-Smapi` (no-JIT форк SMAPI 4.5.2 + фасад `0Harmony`, закріплено `c3eaa12`). |
| `tools/` | Обгортки запуску CLI (`stardewmapi-nx.sh`/`.ps1`) і `mtp-tool` (помічник копіювання/видалення через MTP для Switch на Windows). |
| `docs/` | `ARCHITECTURE.md`, нотатки й докази в `research/`, чекліст/журнал bring-up у `plans/`, специфікація дизайну в `superpowers/specs/`. |

---

<a id="requirements"></a>

## Вимоги

**Еталонне залізо:** Nintendo Switch V2 (Mariko), прошивка HOS 23.6.0, CFW UltraNX 3.1 R4 (на базі Atmosphere 1.12.3), handheld 1280×720; Stardew Valley 1.6.15.13 (Global `0100E65002BB8000` / Japan `01009DF004CBC000`). Розробка/тестування також використовує емулятор **NeXium** на Windows із власними дампами користувача.

| Вимога | Подробиці |
| --- | --- |
| **.NET 11 SDK** | `11.0.101` згідно з `global.json` (`rollForward: latestFeature`). Використовується для CLI, бібліотек, тестів і хостових CLI. .NET 9 SDK (`9.0.102`) існує лише всередині образу тулчейну для mono-nx ILLink. |
| **Windows GUI (опційно)** | WPF-збирач `StardewMAPI.nx.Builder` націлений на `net11.0-windows` і потребує Windows + .NET 11 SDK; CLI й тулчейн працюють на Windows і Linux. |
| **Git + підмодуль** | Клонуйте з `--recurse-submodules` або виконайте `git submodule update --init --recursive` усередині `external/Switch-Smapi`. |
| **Bash на хості** | Хостові етапи (`prepare`, `patch`, `bake`, `package`) — це bash-скрипти. На Windows використовуйте Git for Windows/MSYS2 (CLI пропускає заглушку WSL `System32`) або задайте `STARDEWMAPI_NX_BASH`. Для `stage_bake.sh` / запеченого `mods-builtin.json` потрібен Python 3. |
| **Тулчейн Docker** | Docker Desktop/Engine із контейнерами `linux/amd64`. Зберіть `stardewmapi-nx-toolchain:20260219-rel3` з `scripts/docker/Containerfile.toolchain`: devkitA64 20260219 + тулчейн devkitPro, .NET SDK 11.0.101 + 9.0.102, mono-nx SDK `rel-3` із закріпленням SHA-256, hacbrewpack v3.05. Використовується для `aot`, `link`, `nsp` (і опційно `bake`). |
| **Ваша власна гра й моди** | Легально отримана настільна інсталяція Stardew Valley `1.6.15.x` (`Stardew Valley.dll`, `MonoGame.Framework.dll`, `Content/`) і моди, які ви хочете запечити. Жодних перевірок DRM/ліцензії. |
| **Входи для лінкування (bring-up розробника)** | Розкладка `--inputs-dir`: `mgruntime/{libmgruntime.a,libSDL2.a,libFAudio.a,include/}` (збирається `native/mgruntime/build.sh`), `turbo/{lib/libvulkan.a,stubs/switch_elf_stubs.c}` (Mesa NVK Switch WSI з turbo-switch-vulkan v2.0) і `vulkan-headers/`. Ці зібрані артефакти локальні й не комітяться. |
| **`prod.keys` (лише NSP)** | Надані користувачем `prod.keys` консолі Switch (монтування лише для читання), поза репозиторієм; перевіряються/логуються тільки назви ключів. Ніколи не комітяться, не копіюються й не друкуються. |
| **Опційне залізо / емулятор** | Switch із CFW (title takeover hbmenu, DBI для встановлення NSP) для перевірки на залізі; NeXium 0.1.0 на Windows для швидкого циклу розробки NRO (без ключів/прошивки). `tools/mtp-tool` (Windows) копіює/видаляє файли через MTP-пристрій Switch без нагляду. |

---

<a id="building"></a>

## Збирання й запуск

> **Експериментально.** Хостові інструменти, WPF GUI і шлях ванільного NRO працюють, але порт досі в ранньому попередньому перегляді: ви збираєте хостові CLI/бібліотеки, збираєте образ тулчейну, надаєте локальні входи для лінкування й запускаєте Docker на Windows/macOS. Заплановані виправлення (завантаження збережень, Повноекранний HD + типовий 720p, вібрація, завантаження PNG/TMX-контенту модів, content-root для NSP) досі очікуються.

### 1. Хостове збирання й тести

```bash
git clone --recurse-submodules https://github.com/DreadLord025/StardewMAPI-nx.git
cd StardewMAPI-nx
git submodule update --init --recursive

dotnet build StardewMAPI-nx.sln --configuration Release
dotnet test StardewMAPI-nx.sln --configuration Release --no-build

# Перевірка вашої машини, інсталяції гри та інструментів
dotnet run --project src/StardewMAPI.Nx.Cli -- doctor
dotnet run --project src/StardewMAPI.Nx.Cli -- game inspect \
  --path "C:\Program Files (x86)\Steam\steamapps\common\Stardew Valley"
```

`src/StardewMAPI.Nx.Host` навмисно поза рішенням; збирайте його явно лише тоді, коли існує справжній no-JIT `StardewModdingAPI.dll`:

```bash
dotnet build src/StardewMAPI.Nx.Host/StardewMAPI.Nx.Host.csproj -c Release
```

Рішення тепер включає WPF-додаток `StardewMAPI.Nx.Gui` (лише Windows) і `StardewMAPI.Nx.Gui.Core` (+ його 81 тест). На не-Windows хостах збирайте/тестуйте проєкт GUI Core явно, якщо WPF-додаток не може відновитися/зібратися там.

### 2. Збирання й запуск WPF GUI (Windows; опційно)

`StardewMAPI.nx.Builder` — одновіконний .NET 11 WPF-додаток (`src/StardewMAPI.Nx.Gui`, лише вбудований WPF, без NuGet-пакетів) поверх `src/StardewMAPI.Nx.Gui.Core`. Спершу зберіть рішення/CLI, щоб існували DLL CLI й допоміжні CLI-інструменти:

```powershell
dotnet build src\StardewMAPI.Nx.Gui\StardewMAPI.Nx.Gui.csproj -c Release --nologo
dotnet test tests\StardewMAPI.Nx.Gui.Core.Tests -c Release --nologo
.\src\StardewMAPI.Nx.Gui\bin\Release\net11.0-windows\StardewMAPI.nx.Builder.exe
```

Що він робить:

- **Форма/опції:** тека гри, опційна тека модів, шлях `prod.keys` (вміст перевіряється лише на наявність потрібних назв ключів; ніколи не відображається, не логується, не копіюється й не зберігається), теки виводу й роботи, пакет NSP чи SD/NRO, title ID/назва/автор, версія, іконка (типово `scripts/nsp/icon-256.jpg`), запікання модів, ContentReaders, `--zip`, `--fresh`, початковий етап (`--from-stage prepare|patch|bake|aot|link|package|nsp`), мінімальний AOT модів, Docker Auto/Force/Disable, розширені перевизначення `--inputs-dir`/образу/DLL CLI/репозиторію.
- **Preflight («Doctor»):** 15 перевірок лише для читання з OK/WARN/FAIL/SKIP і конкретними підказками виправлень — корінь репозиторію + stage-скрипти, .NET 11, DLL CLI + визначення можливостей через `build --help`, підтримка NSP, підтримка content-root, Docker + закріплений образ тулчейну, зібрані CLI інструментів patch/bake, сумісна DLL MonoGame, no-JIT DLL SMAPI, тека гри, тека модів, `prod.keys` (лише назви, поза репозиторієм), іконка + `npdm.json`, доступні для запису теки виводу/роботи, `zip` у PATH, коли запитано.
- **Виконавець збирання:** запускає `dotnet <stardewmapi-nx.dll> build ...` із заданим `STARDEWMAPI_NX_ROOT`, транслює stdout/stderr у реальному часі, розбирає рядки `info: stage '<name>':` / помилок у чипи етапів (`prepare → patch → bake → aot → link → package → nsp`), вимикає кнопку Build під час роботи, **Cancel** убиває дерево процесів, після успіху читає `<output>/build-manifest.json` і показує артефакти / вмикає **Open output folder**.
- **Налаштування:** зберігаються в `%APPDATA%\StardewMAPI-nx\gui-settings.json` (лише значення форми).
- **Стан/обмеження:** WPF-додаток компілюється, а `Gui.Core` має 81 модульний тест (headless); інтерактивний запуск/прохід кліками по UI не перевірявся в цьому headless-середовищі. CLI тепер анонсує `--content-root`/`--no-content-root` (поле content-root у GUI і типовий режим NSP діють), тоді як опції **Full** mod AOT лишаються вимкненими, доки CLI не анонсує full AOT inputs (поточний CLI використовує мінімальні AOT-входи).

### 3. Збирання закріпленого образу тулчейну

```bash
docker build --platform linux/amd64 \
  -f scripts/docker/Containerfile.toolchain \
  -t stardewmapi-nx-toolchain:20260219-rel3 scripts/docker
```

Образ не має entrypoint; етапи викликаються як `/bin/bash /repo/scripts/stage_<name>.sh --workdir /workdir`. `hacbrewpack` збирається із закріпленого джерела v3.05 всередині образу; якщо ви використовуєте старіший образ, `bash scripts/build_hacbrewpack.sh --workdir "$WORKDIR"` збере його в `<workdir>/toolchain/hacbrewpack`.

### 4. Збирання ванільного або модифікованого NRO через оркестратор CLI

Приклад (bash на Windows/WSL/Linux; `$WORKDIR` поза репозиторієм):

```bash
REPO="$PWD"
WORKDIR="${XDG_CACHE_HOME:-$HOME/.cache}/stardewmapi-nx"
VERSION="0.1.0-dev"

# Спершу план лише для читання: перевіряє інструменти/гру/моди й друкує команди етапів
dotnet run --project src/StardewMAPI.Nx.Cli -- build \
  --game-dir "/path/to/Stardew Valley" \
  --mods-dir "/path/to/Mods" \
  --inputs-dir "$WORKDIR/link-inputs" \
  --workdir "$WORKDIR" \
  --output "$WORKDIR/out" \
  --version "$VERSION" \
  --dry-run

# Реальний запуск: prepare -> patch -> [bake] -> aot -> link -> package
dotnet run --project src/StardewMAPI.Nx.Cli -- build \
  --game-dir "/path/to/Stardew Valley" \
  --mods-dir "/path/to/Mods" \
  --inputs-dir "$WORKDIR/link-inputs" \
  --workdir "$WORKDIR" \
  --output "$WORKDIR/out" \
  --version "$VERSION" \
  --zip
```

Ключові моменти:

- Зібрані допоміжні CLI автоматично знаходяться в `src/*/Cli/bin/{Release,Debug}/` (спершу зберіть рішення). Сумісна DLL MonoGame за замовчуванням — `native/monogame-compat/out/MonoGame.Framework.dll` (зберіть `native/monogame-compat/build.sh`, якщо її немає); `ContentReaders.dll` генерується автоматично, якщо не передано `--content-readers` або `--no-content-readers`.
- На Windows/macOS `aot`, `link` і `nsp` виконуються в Docker (`--docker-image stardewmapi-nx-toolchain:20260219-rel3`); на Linux вони виконуються на хості, якщо тулчейн встановлено (перемикачі `--docker`/`--no-docker`). `stage_aot.sh` застосовує BCL-виправлення `patch-bcl` автоматично (`--bcl-patch`/`--no-bcl-patch` у скрипті; `bclPatch` в `aot-manifest.json`).
- `stage_bake.sh` потребує no-JIT `StardewModdingAPI.dll` (збирається з `external/Switch-Smapi` з `-p:SMAPI_NO_JIT=true`; `--build-harmony` збирає фасад `0Harmony`) і вмикається автоматично, коли задано `--mods-dir`.
- Результати: NRO у `<workdir>/build/link/StardewMAPI-nx.nro`, набір для SD у `<output>/sdcard/`, `build-manifest.json`/`package-manifest.json` в `<output>`, логи етапів у `<workdir>/logs/`. Додайте `--nsp --keys <prod.keys>`, щоб запустити `stage_nsp.sh` як етап 7 після `package` (див. нижче).
- Для покрокових ручних запусків, точних опцій і змінних середовища див. [`scripts/README.md`](scripts/README.md) і [`docs/research/cli-build-pipeline.md`](docs/research/cli-build-pipeline.md) (включно з §6 про NSP CLI).

### 5. Збирання непідписаного homebrew NSP (експериментально)

`stardewmapi-nx nsp` пакує злінковані результати (`<workdir>/build/link`: `StardewMAPI-nx.elf`, `romfs/`, `StardewMAPI.nx.nacp`) і `Content/` через `scripts/stage_nsp.sh`. `build --nsp` додає той самий етап після `package`; `--from-stage nsp` виконує лише етап NSP на наявній робочій теці.

```bash
# Повне збирання + NSP однією командою (додайте --zip для SD- і NSP-zip)
dotnet run --project src/StardewMAPI.Nx.Cli -- build \
  --game-dir "/path/to/Stardew Valley" \
  --workdir "$WORKDIR" --output "$WORKDIR/out" --version "$VERSION" \
  --nsp --keys "/path/to/prod.keys" --zip

# Лише NSP, з наявного етапу лінкування; --dry-run друкує загорнуту в Docker команду
dotnet run --project src/StardewMAPI.Nx.Cli -- nsp \
  --workdir "$WORKDIR" --output "$WORKDIR/out" --keys "/path/to/prod.keys" \
  --version "$VERSION" --zip

# Структурний smoke-NSP (без ігрового Content; --no-content)
dotnet run --project src/StardewMAPI.Nx.Cli -- nsp \
  --workdir "$WORKDIR" --output "$WORKDIR/out" --keys "/path/to/prod.keys" \
  --no-content --dry-run --json -
```

- **Результати:** `<output>/StardewMAPI-nx-<version>.nsp` + `nsp-manifest.json` (типовий title id `0100535444570000`, типова іконка `scripts/nsp/icon-256.jpg`, типовий Content `<workdir>/build/prepare/game/Content`; лог `<workdir>/logs/nsp.log`). `--zip` додатково пише `<output>/StardewMAPI-nx-<version>-nsp.zip`, що містить NSP + `nsp-manifest.json`, через stdlib-записувач `ZipFile`; SD-пакетний zip (`stage_package.sh --zip`) досі потребує `zip` у PATH хоста.
- **Ключі:** `--keys` (або `STARDEWMAPI_NX_PROD_KEYS` / `STARDEWMAPI_NX_KEYS` / `~/.switch/prod.keys`) має вказувати поза репозиторій; шлях монтується лише для читання (`/keys/prod.keys:ro` у Docker), CLI ніколи не читає вміст і не зберігає його в маніфестах, а перевіряються/логуються лише назви ключів.
- **Content root:** `build --nsp` типово задає для `stage_patch.sh` `--content-root romfs:/Content`, щоб гра читала Content із RomFS NSP; перевизначте через `--content-root [ROOT]` (власні корені попереджають, коли вбудований Content очікує `romfs`) або відмовтеся через `--no-content-root` (попередження `[NSP_CONTENT_ROOT_DISABLED]`). `--content-root` також доступний у звичайних збірках NRO; `--content-root` і `--no-content-root` взаємовиключні. `build-manifest.json` записує `ContentRoot`; `plan --nsp` записує типовий варіант.
- **NSP-перевірки doctor:** `stardewmapi-nx doctor --workdir "$WORKDIR" --keys "/path/to/prod.keys" [--content-dir <dir>] [--output <dir>]` повідомляє про `nsp-files`, `nsp-toolchain`, `nsp-hacbrewpack`, `nsp-keys`, `nsp-content`, `nsp-output` і `nsp-content-root` (читає `<workdir>/build/patch/patch.json`: OK, коли `contentRoot.mode=romfs`, інакше WARN; лише для читання OK/WARN/SKIP, ніколи не фатально).
- **Docker:** на Windows/macOS `nsp` за замовчуванням загортає `stage_nsp.sh` у `stardewmapi-nx-toolchain:20260219-rel3` (`--no-docker` для хоста). Образ, зібраний із `Containerfile.toolchain`, містить hacbrewpack v3.05; зі старішим образом один раз виконайте `bash scripts/build_hacbrewpack.sh --workdir "$WORKDIR"`, щоб з'явився `<workdir>/toolchain/hacbrewpack`.
- **Поточне обмеження:** ланцюжок CLI/content-root під'єднано (`--nsp` типово використовує `--content-root romfs:/Content`; `stage_patch.sh`, маніфести `stage_nsp.sh` і дзеркалення лаунчером на місці), але наявний e2e NSP створено до цього проходу, і ще не виконано ні перелінкованого content-root NSP, ні справжнього збирання NSP із CLI у контейнері з вилученим SD Content, ні встановлення/запуску через DBI на залізі. Опції CLI перевірено тестами dry-run/фейкових скриптів і перевірками doctor (117 тестів CLI); сам етап пакування перевірено наскрізь 2026-12-20 (NSP 678,531,800 Б, hactool NPDM/IVFC GOOD). Пряме використання `docker run ... stage_nsp.sh` і далі задокументовано в [`scripts/README.md`](scripts/README.md).

### 6. Розгортання й запуск

**NRO (поточний перевірений шлях):**

1. Скопіюйте набір для SD (`<output>/sdcard/` → корінь SD) через `tools/mtp-tool` або кардрідер. Розкладка пакування кладе NRO в `/switch/StardewMAPI-nx.nro`, а дані — в `/stardew/...`; тестові збірки на залізі також запускалися з **`/switch/StardewMAPI-nx/StardewMAPI-nx.nro`**. Тримайте `stardew/Content/` (3,561 файл, ~561 МБ) на SD-карті.
2. На Switch запустіть його з **hbmenu у режимі title-takeover / повної пам'яті** (утримуйте **R**, вибираючи hbmenu / опцію title takeover). NRO потребує повного профілю пам'яті застосунку; режиму applet недостатньо.
3. Перший запуск помірний: Content завантажується з SD, лаунчер створює `/stardew/home`, виконується імпорт збережень, і гра стартує на титульному екрані. Логи: `sdmc:/stardew/logs/launcher.log`; помилки гри: `sdmc:/stardew/home/.local/share/StardewValley/ErrorLogs/`.
4. Приберіть тестові збірки/логи з SD-карти після завершення. Для циклу розробки в NeXium видаляйте застарілий кешований `<homebrew_dir>/<name>.nro` перед кожним запуском (`<NEXIUM_DATA_ROOT>/NRO/<name>.nro` для патченого бінарника, `%APPDATA%\NeXium\NRO\<name>.nro` для стокового 0.1.0), інакше буде віддано стару копію RomFS.

**NSP (експериментально):**

1. На Switch із CFW відкрийте **DBI** і скористайтеся його MTP-відповідачем: `5: SD Card install` або `6: NAND install`, потім перетягніть `.nsp` у вікно DBI Explorer (або скопіюйте його на SD-карту й встановіть через DBI → Browse SD Card). UltraNX 3.1 R4 постачається з патчами підписів (`sys-patch`); непідписаний homebrew NSP потребує патчів підписів для запуску. Не встановлюйте на консоль без CFW.
2. Встановлений застосунок запускається з головного меню як повноцінний Application. Щойно з'явиться прохід content-root, перевірте в `launcher.log` рядок RomFS Content; збереження/логи лишаються на SD у `/stardew/home/...` і `/stardew/logs/`.

**Швидкі приклади CLI:**

```bash
# Огляд лише для читання
stardewmapi-nx doctor --game "<path-to-Stardew-Valley>"
stardewmapi-nx game inspect --path "<path-to-Stardew-Valley>" --mods "<path-to-Mods>" --json
stardewmapi-nx mods validate --mods "<path-to-Mods>"
stardewmapi-nx analyze --mods "<path-to-Mods>" --assembly "<mod.dll>" --json
stardewmapi-nx plugin probe switch-smapi --switch-smapi-bin "<dir-with-compat-dlls>"
stardewmapi-nx plan --game "<path-to-Stardew-Valley>" --mods "<path-to-Mods>" --renderer vulkan --json

# Окремий звіт аналізатора (Markdown/text/JSON: stardewmapi-nx.analyzer-report/1)
dotnet run --project src/StardewMAPI.Nx.Analyzer.Cli -- analyze "<mod.dll>" --report "<out>/mod-report.md" --format markdown
```

---

<a id="legal"></a>

## Правові аспекти та власність

- **Жодних пропрієтарних матеріалів у цьому репозиторії.** StardewMAPI-nx не містить і не поширює файли/ресурси гри Stardew Valley, бінарники модів, Nintendo SDK, Sickhead BRUTE, NVN, консольні ключі (`prod.keys`/`title.keys`), прошивки чи дампи гри/NSP. `.gitignore` блокує дампи, ключі, NSP, NRO і результати збирання.
- **Лише надані користувачем вхідні дані.** Ви маєте надати власну легально отриману настільну копію Stardew Valley 1.6.15.x, власні моди, будь-який overlay ресурсів Switch із власного дампа і — для пакування NSP — власні `prod.keys` (зберігаються поза репозиторієм і монтуються лише для читання). Інструмент не виконує перевірок DRM чи ліцензій.
- **Особисте використання.** Зібрані NRO/NSP містять контент вашої гри й залишаються вашою відповідальністю; не поширюйте їх. Проєкт призначено для законного особистого використання з грою, якою ви володієте.
- **Для NSP потрібне homebrew-середовище.** Непідписані NSP запускаються лише на консолі з CFW/увімкненим homebrew (перевірена базова лінія: UltraNX 3.1 R4 із патчами підписів); `prod.keys` використовуються лише для збирання/перевірки контейнера NSP і ніколи не копіюються й не друкуються.
- **Ліцензії.** Оригінальний код і документація — MIT (див. [`LICENSE`](LICENSE)). Сторонні компоненти зберігають свої ліцензії: вендорений знімок upstream SMAPI в підмодулі — LGPL-3.0, `0Harmony`/Harmony — MIT, помічники mono-nx — MIT, inih — BSD-3-Clause, hacbrewpack — GPL-2.0, інші перелічено в [`THIRD_PARTY_NOTICES.md`](THIRD_PARTY_NOTICES.md). Це не юридична консультація.
- **Без модифікації офіційної гри.** Проєкт збирає окремий homebrew-виконуваний файл із настільної гри; він не модифікує офіційну гру для Switch, не впроваджується в неї й не завантажує в неї моди.

---

<a id="roadmap"></a>

## Дорожня карта та відомі обмеження

**У роботі / далі:**

1. **Завантаження збережень** — завантаження збережень наразі не працює для жодного збереження в уніфікованому NRO (підтверджено на залізі). Знайти й виправити решту збоїв шляху завантаження reflection-`XmlSerializer`/`SaveGame`, потім перевірити на залізі цикл «нова гра → збереження → вихід → завантаження → повторне збереження», включно з повним графом `Farmer`/`GameLocation`. Також: вивід збережень, стиснений zlib, і прискорення збереження.
2. **Перевірка дисплея v2 на залізі** — Design C (`577949c`) злито й перевірено в NeXium (матриця з 4 комбінацій: Windowed/Borderless/Fullscreen HD/Fullscreen Full HD на 60 Гц, 0 помилок; `mg-smoke2` PASS): фіксована логічна розкладка 1920×1080, **типовий фізичний вивід 720p**, Fullscreen+HD виправлено, Full HD вибирається через `MGG_GraphicsDevice_SetOutputResolution` + compat `SwitchDisplay`/`DisplayModeCollection`; перезберіть `native/mgruntime` libs і DLL `native/monogame-compat` та перелінкуйте. Залишається: візуальний тест на залізі для всіх чотирьох режимів, живе перемикання виводу 1280↔1920, автовиправлення `startup_preferences` і масштабування VI в док-станції/поза нею.
3. **Вібрація (rumble)** — реалізувати міст HID/SDL вібрації для Switch (і хук у SMAPI-хості); зараз беззвучна. Перевірити поведінку вводу/вібрації Joy-Con.
4. **Зображення/ресурси контенту модів (блокер для NPCMapLocations)** — реалізувати кероване завантаження PNG/TMX-контенту модів (шим SkiaSharp або перенаправлення GamePatcher на керований декодер / шлях текстур MonoGame) й оновити гейт аналізатора/ContentReaders. Аналізатор наразі позначає NPCMapLocations 3.5.2 як **Fail/Blocked** на `MOD_CONTENT_PNG_UNSUPPORTED` (`IModContentHelper.Load<Texture2D>("assets/buildings.png")` → `ModContentManager.LoadRawImageData` → SkiaSharp/`libSkiaSharp`, чиї 901 P/Invoke заглушено; керованого PNG-декодера ще немає); його 2 запити `GetApi<T>` розв'язано.
5. **Моди на пристрої** — 82-модульний extras-NRO завантажується в NeXium, але завантаження/виконання модів на залізі не підтверджено (шляхи SMAPI-хоста, `smapi-internal`, дані модів на SD, вхід `BakedMods.dll`). Після усунення блокера завантаження PNG/TMX підтвердити NPCMapLocations 3.5.2 на пристрої, потім мод, що використовує Harmony. Бюджет лінкування тісний (запас CALL26 1.31 МіБ, на 0.19 МіБ нижче за 256-МіБ ліміт лоадера NeXium для 82-модульного NRO), тож для більшої кількості модів знадобиться обрізання або робота з бюджетом.
6. **Транспайлери / динамічний Harmony / EH-цілі** — дизайн надано в [`docs/research/transpiler-harmony.md`](docs/research/transpiler-harmony.md): офлайн-хост транспайлера часу збирання зі справжнім Harmony 2.3.3 (ізольований ALC, захоплення `CodeInstruction`/`ILGenerator` назад у Cecil IL), поверхня фасаду часу лінкування, ін'єктор з урахуванням EH і статичний оцінювач місць виклику для динамічних `Harmony.Patch`/`PatchProcessor`, а також виправлення виявлених багів плану-контракту (план лише сканування, вбудований `stage_bake`, owner ID, вкладені типи `/` проти `+`; 9.9% методів гри мають EH). Віхи реалізації M0–M5 очікуються; поточний Patcher досі підтримує лише атрибутні prefix/postfix/finalizer.
7. **NSP наскрізь** — `nsp`, `build --nsp`, `--from-stage nsp`, NSP-перевірки doctor, вбудований NSP `--zip`, прохід GamePatcher `nsp-content-root`, `stage_patch.sh --content-root [ROOT]`, дзеркалення лаунчером `romfs:/Content/ContentHashes.json`/`smapi-internal`/`Mods`, узгодження `/stardew/Mods` і під'єднання content-root у CLI (`build --nsp` типово використовує `--content-root romfs:/Content`, `--content-root`/`--no-content-root`, перевірка doctor `nsp-content-root`) уже додано. Залишається: перелінкувати NSP із цим проходом, виконати справжнє збирання NSP із CLI у контейнері з вилученим SD Content, потім встановлення через DBI + запуск із головного меню на залізі. Опційно `.nsz`.
8. **Доведення GUI** — WPF-збирач (`StardewMAPI.nx.Builder`) і Core уже в `main`; перевірити інтерактивний UI на робочому столі Windows, за бажанням попередньо заповнити `ContentRoot` значенням `romfs:/Content` для виводу NSP / додати перемикач `--no-content-root`, і увімкнути опції **Full** mod AOT, щойно CLI їх анонсує.
9. **Решта зміцнення середовища виконання** — аудит делегатів/рефлексії завершено ([`docs/research/aot-delegate-sites.md`](docs/research/aot-delegate-sites.md)): жодного виправлення IL гри/BCL не потрібно для п'яти реєстрів делегатів (`TokenParser`, `GameStateQuery`, `Event`, `ItemQueryResolver`, `TriggerActionManager`), `StaticDelegateBuilder` чи BmFont; залишкові ризики — обрізані члени `TMXTile` на шляху модів (TMX-моди), латентний узагальнений `GeneratedApiProxyRuntime.InvokeMethod`, екзотичні узагальнення Newtonsoft, узагальнення `NetRefTypes` лише для мережевого коду/мультиплеєра та 23 пропущені узагальнені обгортки. Залишається робота: **системна екранна клавіатура** (введення в грі працює); візуальна перевірка в NeXium обмежена (завантаження compute-текстур NVK там не підтримується), тож візуальні перевірки/FPS потребують заліза; перевірки масштабування в док-станції/VI; релізний контрольний пункт/артефакти, перезбирання Containerfile й фінальний прохід документації після очікуваних виправлень.

**Відомі обмеження за задумом:**

- Без JIT/інтерпретатора: моди, що покладаються на `Reflection.Emit`, динамічні патчі Harmony, непідтримувані настільні API чи нативні настільні бібліотеки, позначаються/відхиляються; зміна модів вимагає перезбирання.
- Підтримується лише відібрана підмножина патернів SMAPI/Harmony: статичні атрибутні prefix/postfix/finalizer через `Patcher` (транспайлери, динамічний `Harmony.Patch` та інстансні/EH-цілі спроєктовано або обмежено гейтами, але не реалізовано). NPCMapLocations 3.5.2 (чистий SMAPI, без Harmony) — перший реальний тестовий об'єкт, і наразі він позначений як Blocked через завантаження PNG-контенту модів.
- Гейти аналізатора — статичні IL-евристики (без аналізу потоків даних/виявлення рефлексії); мод, що пройшов перевірку, усе одно може зламатися пізніше на етапі запікання/компіляції/виконання, а код виходу CLI аналізатора лишається 0 навіть за Fail/Warn — перевіряйте звіт/вердикт.
- WPF GUI працює лише на Windows і наразі перевірений компіляцією в headless-режимі (без інтерактивної автоматизації UI); `--content-root` підтримується CLI (опційно; `--nsp` типово використовує `romfs:/Content`), тоді як Full mod AOT inputs лишаються вимкненими, доки не існують відповідні прапорці CLI.
- Файли NSP містять ігровий контент, зібраний із власної копії користувача, і не є релізними артефактами; прохід content-root і під'єднання CLI існують, але e2e NSP досі потребує перелінковування з цим проходом і тесту встановлення/запуску на залізі.
- Аудит делегатів/рефлексії AOT не знаходить потреби у виправленнях для типового одиночного шляху; залишкові ризики на шляху модів (обрізані члени моделі `TMXTile` для TMX-модів, узагальнені виклики API-проксі, екзотичні узагальнення Newtonsoft) і узагальнення мережевого коду мультиплеєра лишаються задокументованими ризиками.
- Офіційна збірка Switch використовує sgen XML-серіалізатори; наш порт використовує шлях reflection-серіалізатора й тому потребує виправлення BCL `System.Private.Xml.dll` для повної підтримки збереження/завантаження.

---

<a id="docs"></a>

## Документація

**Документація проєкту**

- [Архітектура](docs/ARCHITECTURE.md) — компоненти, конвеєр, стек середовища виконання, обмеження.
- [Початковий план і журнал bring-up](docs/plans/2026-12-19-initial-plan.md) — чекліст фаз і останні підтверджені результати на залізі.
- [Системний дизайн](docs/superpowers/specs/2026-12-19-stardewmapi-nx-design.md) — цілі, нецілі, обмеження.
- [Повідомлення про сторонні компоненти](THIRD_PARTY_NOTICES.md) — ліцензії та посилання на джерела.
- [README скриптів збирання](scripts/README.md) — кожен stage-скрипт, опція, маніфест і код виходу.
- [README WPF GUI](src/StardewMAPI.Nx.Gui/README.md) — форма `StardewMAPI.nx.Builder`, перевірки preflight, виконавець збирання й налаштування.
- [README нативного лаунчера](src/native/README.md) · [README mgruntime](native/mgruntime/README.md) · [README monogame-compat](native/monogame-compat/README.md) · [README mtp-tool](tools/mtp-tool/README.md)

**Дослідницькі нотатки (`docs/research/`) — ключові документи**

- **Bring-up середовища виконання:** [`vanilla-nro-bringup-v5.md`](docs/research/vanilla-nro-bringup-v5.md) (цикл рендерингу титульного екрана, ContentReaders, шрифти DXT) · [`vanilla-nro-bringup-v4.md`](docs/research/vanilla-nro-bringup-v4.md) · [`aot-trampolines.md`](docs/research/aot-trampolines.md) · [`aot-stage-hardening.md`](docs/research/aot-stage-hardening.md) · [`stardew-aot-spike.md`](docs/research/stardew-aot-spike.md)
- **Дефекти на залізі:** [`hw-defect-audio.md`](docs/research/hw-defect-audio.md) · [`hw-defect-ui-scaling.md`](docs/research/hw-defect-ui-scaling.md) · [`aot-runtime-hazards.md`](docs/research/aot-runtime-hazards.md) · [`aot-delegate-sites.md`](docs/research/aot-delegate-sites.md) (аудит делегатів/рефлексії: типовий одиночний шлях не потребує виправлень; залишкові ризики TMX/проксі на шляху модів)
- **Збереження:** [`xml-save-crash.md`](docs/research/xml-save-crash.md) (NRE writer'а + AmbiguousMatch reader'а + BCL-патч + автоматичний `patch-bcl`) · [`switch-save-compat.md`](docs/research/switch-save-compat.md) (розкладка офіційних збережень, імпорт лише для читання, доповнення про zlib inflate) · [`xmlserializer-aot.md`](docs/research/xmlserializer-aot.md)
- **Аналізатор, моди та SMAPI:** [`analyzer-gates.md`](docs/research/analyzer-gates.md) (гейти, рішення про запікання, звіт Markdown/text/JSON, NPCMapLocations Fail/Blocked через PNG-контент модів) · [`transpiler-harmony.md`](docs/research/transpiler-harmony.md) (дизайн офлайн-транспайлерів, динамічного Harmony, EH-цілей) · [`mod-bake-stage.md`](docs/research/mod-bake-stage.md) · [`baked-mod-catalog.md`](docs/research/baked-mod-catalog.md) · [`mods-link-budget.md`](docs/research/mods-link-budget.md) · [`getapi-proxies.md`](docs/research/getapi-proxies.md) · [`harmony-stub-facade.md`](docs/research/harmony-stub-facade.md) · [`smapi-nojit-implementation.md`](docs/research/smapi-nojit-implementation.md) · [`smapi-bootstrap.md`](docs/research/smapi-bootstrap.md) · [`real-mod-test-subject.md`](docs/research/real-mod-test-subject.md)
- **Патчинг і контент:** [`game-patcher-v2.md`](docs/research/game-patcher-v2.md) · [`content-readers.md`](docs/research/content-readers.md) · [`native-stubs.md`](docs/research/native-stubs.md) · [`xnb-effects-audit.md`](docs/research/xnb-effects-audit.md) · [`switch-assets-input.md`](docs/research/switch-assets-input.md)
- **Рендеринг і платформа:** [`monogame-mgruntime-build.md`](docs/research/monogame-mgruntime-build.md) · [`monogame-managed-compat.md`](docs/research/monogame-managed-compat.md) · [`monogame-smoke-ladder.md`](docs/research/monogame-smoke-ladder.md) · [`monogame-vulkan.md`](docs/research/monogame-vulkan.md) · [`vk-smoke-nro.md`](docs/research/vk-smoke-nro.md) · [`hello-aot-nro.md`](docs/research/hello-aot-nro.md) · [`native-launcher.md`](docs/research/native-launcher.md) · [`mono-nx.md`](docs/research/mono-nx.md) · [`nexium.md`](docs/research/nexium.md) · [`nexium-memory.md`](docs/research/nexium-memory.md)
- **Пакування й конвеєр:** [`nsp-packaging.md`](docs/research/nsp-packaging.md) · [`nsp-implementation.md`](docs/research/nsp-implementation.md) · [`cli-build-pipeline.md`](docs/research/cli-build-pipeline.md) (оркестратор збирання; §6 NSP CLI, `build --nsp`, NSP-перевірки doctor, `--zip`) · [`toolchain-layout.md`](docs/research/toolchain-layout.md) · [`ci.md`](docs/research/ci.md)

---

<a id="license"></a>

## Ліцензія

StardewMAPI-nx поширюється за ліцензією **[MIT License](LICENSE)** (Copyright © 2026 DreadLord025).

Ліцензія MIT поширюється **лише на оригінальний код і документацію цього репозиторію**. Сторонні компоненти зберігають власні ліцензії — зокрема, вендорені вихідні тексти upstream SMAPI в підмодулі поширюються за LGPL-3.0. Перед поширенням зібраних бінарників ознайомтеся з [`THIRD_PARTY_NOTICES.md`](THIRD_PARTY_NOTICES.md). Це не юридична консультація.

Ліцензія **не надає** жодних прав на Stardew Valley, сторонні моди, програмне забезпечення Nintendo, консольні ключі чи дампи ігор. Вам потрібно використовувати власну легально отриману копію гри.

---

<a id="credits"></a>

## Автори, подяки та застереження

**Особлива подяка всім оригінальним авторам:**

- **Ерік «ConcernedApe» Барон** і команда Stardew Valley — за створення Stardew Valley.
- **Pathoschild і контриб'ютори SMAPI** — за SMAPI, його тулкіт, документацію та екосистему модів.
- **jackson-72811** — за оригінальний проєкт Switch-Smapi, з якого почався цей порт.
- **Sickhead Games** — за консольні порти MonoGame і BRUTE (офіційна збірка Switch використовує BRUTE; цей проєкт не використовує їхні пропрієтарні інструменти).
- **Команда MonoGame** — за MonoGame і бекенд DesktopVK/Vulkan.
- **Atmosphere-NX і UltraNX (redraz)** — за екосистему CFW/homebrew, що використовувалася для перевірки на залізі.
- **Контриб'ютори devkitPro, libnx, switch-tools, Mesa / NVK, SDL2 і FAudio** — за відкритий homebrew-тулчейн.
- **Andreas Pardeike (pardeike) і контриб'ютори Harmony / MonoMod** — за Harmony і патчинг у середовищі виконання.
- **exelix11 (mono-nx) і JohnUzoka (mono-nx / terrabuilder-nx)** — за доведення, що .NET-ігри можуть працювати на Switch homebrew через Mono AOT.
- **StardewModders (mod-reference-assemblies)** — за опубліковані reference-збірки.
- **Розробники емулятора NeXium** — за відкритий емулятор Switch, що використовується в циклі розробки.
- **rlaphoenix (hacBrewPack)** і **SciresM (hactool)** — за інструменти пакування й перевірки NSP.
- Усі автори модів, тестувальники й контриб'ютори спільнот Stardew Valley і Switch homebrew.

**Форк Switch-Smapi** у [`external/Switch-Smapi`](external/Switch-Smapi) закріплено на [`DreadLord025/Switch-Smapi`](https://github.com/DreadLord025/Switch-Smapi) (`c3eaa12`) і використано як вбудований плагін (шар сумісності SMAPI 4.5.2 без JIT, фасад `0Harmony`, семантика модів), а не як bootstrap Atmosphere.

**Застереження:** Stardew Valley — торгова марка відповідних правовласників. Nintendo Switch — торгова марка Nintendo. StardewMAPI-nx **не пов'язаний, не спонсорується й не схвалюється** ConcernedApe, командою SMAPI, Sickhead Games, Nintendo або devkitPro. Інструмент не містить і не підтримує пропрієтарні SDK, витекле програмне забезпечення, файли гри чи обхід ліцензій. Ви маєте надати власну легально отриману копію гри; поширення файлів гри або перезібраних ігрових бінарників заборонено.
