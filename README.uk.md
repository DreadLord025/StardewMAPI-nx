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
> **Ранній попередній перегляд — стан розробки на 2026-12-21 (`main` @ `eb12b2f`).** Хостовий збирач/CLI, WPF GUI, гейти аналізатора й ванільне середовище виконання Mono AOT справжні й придатні до використання, але порт ще не завершено.
>
> **Що працює сьогодні:** хостовий CLI `stardewmapi-nx` з оркестратором `build`, команди NSP (`nsp`, `build --nsp`, типово `--content-root romfs:/Content`), NSP-перевірки doctor і вбудований NSP `--zip`; Windows-додаток WPF з єдиною точкою входу (`StardewMAPI.nx.Builder`), що спирається на протестовану бібліотеку Core (лог із кольорами за статусом); уніфікований ванільний AOT NRO, який завантажується на реальній Switch V2 до титульного екрана й заходить на нову ферму; звук виправлено й перевірено на залізі; дисплей Design C v2 (типовий фізичний вивід 720p із логічною розкладкою 1920×1080, Повноекранний HD виправлено, Full HD вибирається) перевірено в NeXium; запис **і завантаження** збережень виправлено в конвеєрі (прохід GamePatcher + `patch-bcl` з 4 правками коректності, що охоплюють writer + reader R1/R2/R3, і 7 правками продуктивності кешів метаданих, ~407k→~4k пошуків, побайтово ідентичний вивід, `eb12b2f`; настільна проба завантажує обидва справжні збереження; round-trip і таймінг на залізі очікуються), опційний прохід zlib-стиснення **writer**'а збережень (`compress-saves-zlib` / `--zlib-saves`, типово вимкнено) і опційний діагностичний прохід `save-timing`; офіційні збереження Switch імпортуються лаунчером лише для читання, а основні файли збережень, стиснені zlib, розпаковуються (`SaveGame.TryReadSaveFile` самої гри також автоматично визначає zlib через `Ionic.Zlib`); вібрацію виправлено в SDL2/HID (`sdl2-rumble.patch` + `monogame-rumble.patch`, NeXium docked + handheld PASS); керований PNG-декодер `StardewMAPI.Nx.ModContent` + прохід GamePatcher `use-managed-mod-content-images` + під'єднання в `stage_bake`; моди запеклися, злінкувалися й завантажилися в NeXium наскрізь (NPCMapLocations 3.5.2, `Loaded 1 mods`, 60 Гц, 0 помилок); виправлення M0 плану-контракту Harmony; гейти сумісності аналізатора й детермінований звіт у Markdown/text/JSON; пакування непідписаного homebrew NSP із вбудованим Content (виправлення devoptab RomFS `TitleContainer` додано); усі runtime-дані на SD під `/switch/StardewMAPI-nx/`.
>
> **Ще в роботі / відомо зламане:** очікуються перевірка на реальному залізі завантаження/збереження й таймінгу завантаження/збереження, дисплея v2 (720p/Full HD + масштабування в док-станції), відчуття вібрації та UI модів/PNG-декодування в грі; zlib-writer збережень опційний і ще не перевірений на залізі; очікуються фінальні перезбирання NSP і mods NRO/NSP після міграції SD-шляхів + виправлень сумісності/продуктивності, а також встановлення/запуск NSP на залізі; моди поки що працюють лише в NeXium; транспайлери/динамічний Harmony спроєктовано (виправлення M0 плану-контракту додано), але не реалізовано; WPF GUI перевірено лише компіляцією в headless-режимі, і він вимикає опції Full mod AOT, доки CLI їх не підтримує; OSK і релізне доведення залишаються. Див. [Статус](#status) і [Дорожня карта](#roadmap).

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

**Базові форки:** покращення фундаменту середовища виконання Mono опубліковано як форки, що зберігають історію upstream і авторство: [`DreadLord025/mono-nx`](https://github.com/DreadLord025/mono-nx) (розщеплення обмеженої купи, небуферизовані датовані логи, виправлення INI, збирання з `CONFIGURATION=Release`, `patches/runtime/`; `master` = `switch-improvements` @ `18b0df1`) та [`DreadLord025/dotnet_runtime`](https://github.com/DreadLord025/dotnet_runtime) (`libnx` без змін від `exelix11/dotnet_runtime`; `FORK_NOTES.md` на `fork-docs`; гілки .NET 9.0.23/Release і .NET 10 LTS очікують перевірки). Подробиці й подяки: [docs/FORKS.md](docs/FORKS.md).

---

<a id="status"></a>

## Статус

> **Поточний етап:** активні Фаза 2 (введення в роботу середовища виконання) і Фаза 3 (офлайн-запікання SMAPI); ванільне середовище виконання вже пройшло перший запуск на залізі; додано BCL-виправлення завантаження/writer'а збережень разом з опційним zlib-writer'ом збережень, патч драйвера вібрації, керований PNG-декодер контенту модів, наскрізне AOT-запікання/лінкування/завантаження модів у NeXium (NPCMapLocations), виправлення M0 плану-контракту, content-root NSP + виправлення RomFS `TitleContainer`, WPF GUI (лог із кольорами за статусом), дисплей v2, гейти/звіт аналізатора й міграцію SD-розкладки на `/switch/StardewMAPI-nx/`, тоді як перевірка на реальному залізі (завантаження/збереження, дисплей v2, вібрація), UI модів у грі, фінальні перезбирання NSP/модів, встановлення NSP на залізі та реалізація транспайлерів/динамічного Harmony залишаються відкритими.

### Що працює сьогодні

| Ділянка | Стан | Примітки |
| --- | --- | --- |
| **Хостовий збирач і CLI** | ✅ Працює | Рішення .NET 11 (`StardewMAPI-nx.sln`), CLI `stardewmapi-nx`, 14 тестових проєктів (1,285 успішних задокументовано до `c19f680`; `Gui.Core` тепер **180**, а GamePatcher **169**). Останні задокументовані лічильники за проєктами: CLI **117**, Analyzer **47**, `Gui.Core` **180**, GamePatcher **169**, ModContent **312**, Baking **78**, Patcher **34**. `build` виконує справжній ланцюжок етапів (з опційним `--nsp` як етапом 7; `--nsp` типово задає для patch `--content-root romfs:/Content` із перевизначенням через `--content-root [ROOT]` / `--no-content-root`); `nsp` запускає пакування NSP; `doctor` містить NSP-перевірки + `nsp-content-root`; логи для кожного етапу, `build-manifest.json` і загорнуті в Docker `aot`/`link`/`nsp` на Windows/macOS. `.gitattributes` забезпечує LF для `*.sh`/`*.patch` (виправляє збої Docker через CRLF); виправлення CI: `EnableWindowsTargeting` для WPF, кросплатформна обробка шляхів GUI (`d87f750`) і закомічений стаб-фолбек `MonoGame.Framework` як reference для ModContent, коли compat-DLL відсутня. Робочий процес GitHub Actions визначено в `.github/workflows/ci.yml` (збирання/тести рішення + перевірки скриптів); у CI немає файлів гри чи заліза. |
| **Ванільний AOT NRO на залізі** | ✅ Працює; новий уніфікований NRO очікує перевірки на залізі | Завантажується на реальній **Switch V2 (Mariko, HOS 23.6.0, UltraNX 3.1 R4, handheld 1280×720)** до титульного екрана й заходить на нову ферму: графіка, ввід геймпада/D-pad, меню та скриптові діалоги NPC працюють. Поточний уніфікований ванільний NRO (hw4 AOT + rumble libs, 72 модулі): **234,924,240 Б**, SHA-256 `947e4463…0bb6bc`; завантаження в NeXium: 60 Гц на 1280×720, звук + рядки `mg-rumble:`, 0 помилок, без `ErrorLogs/`. Попередній NRO з виправленням завантаження збережень `hw4`: 234,920,144 Б, SHA-256 `91cfe3df…9b3304`. Тест на реальному залізі (завантаження/збереження, дисплей 720p/Full HD, вібрація) очікується. |
| **Гейти аналізатора та звіт** | ✅ Реалізовано; NPCMapLocations тепер Green/Bakeable | Гейти сумісності (`GateVerdict` Pass/Warn/Fail/Unknown, `ModKind`, `BakeDecision`; гейти `input`, `mod-entry`, `manifest`, `framework`, `dependencies`, `dynamic-code`, `harmony`, `native`, `unsupported-api`, `api-proxy`, `content`, `assets`, `runtime`) з практичними рекомендаціями. Детермінований звіт для користувача в Markdown/text/JSON (схема `stardewmapi-nx.analyzer-report/1`; окремий `stardewmapi-nx-analyzer analyze` або `scan` з `--report` і `--format`, 47 тестів). `MOD_CONTENT_PNG_UNSUPPORTED` скасовано: PNG-контент модів тепер видає Info `MOD_CONTENT_PNG_MANAGED_DECODER` (передбачається керований декодер), неправильно позначені/non-PNG графічні ресурси видають Error `MOD_CONTENT_NON_PNG_IMAGE_UNSUPPORTED`, а кросплатформна перевірка `EntryDll` у маніфесті додає `ENTRY_DLL_OUTSIDE_MOD`. NPCMapLocations 3.5.2 тепер повідомляє **Pass / Green / Bakeable** (знахідки: 0 помилок, 0 попереджень, лише Info). |
| **Звук** | ✅ Виправлено, перевірено на залізі | Причина була в бекенді FAudio у MonoGame: `MGA_Buffer_InitializeXact` ніколи не заповнював `FAudioBuffer`, тож кожен звук із wave-bank XACT міксувався в тишу. `native/mgruntime/patches/monogame-faudio-xact.patch` заповнює його (а також виправляє тривалість ADPCM і додає діагностику `mg-audio:`); `sdl2-audio.patch` додає період аудіопристрою 1024 кадри й переносить мікшер SDL на ядро 2. Перший ненульовий мікс перевірено в NeXium; музику титульного екрана/SFX перевірено на залізі. |
| **Масштабування UI/світу та віконні режими** | ✅ Design C v2 злито; перевірено в NeXium, візуальна перевірка на залізі очікується | Design C (`577949c`) рендерить Stardew у фіксованій **логічній розкладці 1920×1080**, тоді як фізичний вивід Vulkan незалежний: типовий вивід тепер **1280×720** (масштабований viewport 0.6667), а **1920×1080 (Full HD) можна вибрати** в опціях Fullscreen. Нативний `MGG_GraphicsDevice_SetOutputResolution` + compat `SwitchDisplay`/`DisplayModeCollection` (`monogame-switch.patch`, `monogame-stardew-compat.patch`) виправляють раніше зламану комбінацію **Fullscreen + HD** і зберігають Windowed/Borderless із виводом 720p. Матриця з 4 комбінацій у NeXium (Windowed, Borderless, Fullscreen HD, Fullscreen Full HD) проходить на 60 Гц з 0 помилок, плюс `mg-smoke2` PASS; перезберіть `native/mgruntime` + `native/monogame-compat` і перелінкуйте для нових libs/DLL. Візуальний тест на залізі (усі чотири режими, живе перемикання 1280↔1920, `startup_preferences`) і масштабування в док-станції/VI досі очікуються. |
| **Запис і завантаження збережень** | ✅ Виправлено в конвеєрі; round-trip + таймінг на залізі очікуються | Крах запису збереження й збій завантаження були справжніми багами .NET 9/10 BCL у reflection-`XmlSerializer`, а не AOT-динамічними делегатами. Виправлено проходом GamePatcher `add-item-should-serialize-overrides` (46 конкретних типів `Item`) і розширеним `patch-bcl` у SDK-збірці `System.Private.Xml.dll` (4 правки: пошук writer'а `ShouldSerialize`; reader R1 `AddObjectsIntoTargetCollection`; reader R2 `ResolveAddMethod(Type)` для add-only властивостей `WriteLiteralStructMethod`, як-от `Farm.Animals`; reader R3 заповнення наявної колекції/пропуск get-only властивості + розширення коротких гілок для `GameLocation.objects`/`LibraryMuseum.museumPieces`). `patch-bcl` також додає 7 правок продуктивності кешів метаданих (пошук членів/конструкторів/add-методів/областей типів у reflection-серіалізаторі, ~407k→~4k пошуків на справжніх збереженнях, побайтово ідентичний вивід, `eb12b2f`); `stage_aot.sh` застосовує `patch-bcl` автоматично у своєму типовому режимі `auto` (`bclPatch` в `aot-manifest.json`). Опційний діагностичний прохід `save-timing` (`--save-timing`) друкує `save-timing: <label> t=<ms>ms` у `launcher.log`. Настільна проба лише через рефлексію: обидва справжні збереження завантажуються наскрізь (нове + офіційне, 80/83 локацій); нове збереження серіалізує XML ідентично динамічному серіалізатору, прогін із патчем продуктивності побайтово ідентичний. Зібрано NRO `hw4` (234,920,144 Б, `91cfe3df…`); round-trip завантаження → збереження → повторного завантаження і таймінг на реальному залізі очікуються. |
| **Імпорт офіційних збережень Switch** | ✅ Імпорт перевірено на залізі; інфлятор zlib як безпечний шлях | Лаунчер відкриває дані збережень офіційної гри **лише для читання**, дзеркалить їх на SD і копіює `SaveGameInfo` та основний файл збереження до теки збережень гри (перемагає перший імпорт; дані консолі ніколи не записуються). Прогін на залізі підтвердив монтування лише для читання й імпорт. Офіційна Switch-версія 1.6.15.13 стискає основний файл збереження zlib (`78 9C`); `switch_saves.c` розпізнає zlib RFC 1950 і розпаковує його (обмеження 64 МіБ, відкат до сирих даних, просувається лише XML-вивід). Власний `SaveGame.TryReadSaveFile` гри також автоматично визначає перший байт `0x78` і загортає потік у `Ionic.Zlib.ZlibStream(Decompress)`, тож збій hw3 був спричинений багами reader'а, а не zlib-файлом; інфлятор лаунчера лишається безпечним шляхом (hw3 завжди імпортував звичайний XML). Перевірено на хості на справжніх офіційних файлах, перевірено лінкуванням і завантаженням у NeXium; повторний тест на залізі з виправленим reader'ом очікується. Опційний прохід zlib-*writer*'а збережень (`compress-saves-zlib` / `stage_patch.sh --zlib-saves`, `deb9530`; основні збереження ~90 КБ, тести GamePatcher 169) пише офіційний формат, але типово вимкнений до перевірки на залізі. Резервна тека: `sdmc:/switch/StardewMAPI-nx/saves-import/`. |
| **Пакування NSP і CLI** | 🟡 Хостовий NSP із content-root + виправленням потоку RomFS зібрано й статично перевірено; фінальне перезбирання + залізо очікуються | `scripts/stage_nsp.sh` збирає непідписаний homebrew NSP із вбудованим Content через hacbrewpack v3.05 (`elf2nso` → `npdmtool` → `nacptool` → RomFS → `hacbrewpack` → перевірка PFS0/hactool). Під'єднання CLI: `stardewmapi-nx nsp`, `build --nsp` (етап 7 після `package`), `--from-stage nsp`, перевірки `doctor` (`nsp-files`, `nsp-toolchain`, `nsp-hacbrewpack`, `nsp-keys`, `nsp-content`, `nsp-output`, `nsp-content-root`), `--no-content` для smoke-NSP і вбудований `--zip` (stdlib `ZipFile`). Ланцюжок content-root: прохід GamePatcher `nsp-content-root` (13-й прохід; `GameRunner..ctor` вибирає `STARDEWMAPI_NX_CONTENT_ROOT` або `Content`; `LocalizedContentManager.GetContentRoot()` повертає `/switch/StardewMAPI-nx/Content`), `stage_patch.sh --content-root [ROOT]` (типово `romfs:/Content`), дзеркалення лаунчером `romfs:/Content/ContentHashes.json`, `romfs:/smapi-internal` і `romfs:/Mods` на SD (конфіги користувача зберігаються), шляхи Baking `/switch/StardewMAPI-nx/Mods` і `contentRoot` у `nsp-manifest.json`. Виправлення потоку RomFS (`4f53613`): compat MonoGame `TitleContainer.OpenStream`/`OpenStreamNoException` приймають devoptab/абсолютні шляхи (`romfs:/...`, `sdmc:/...`) через `MG.OpenRead`/`PlatformOpenStreamDirect`; нова compat-DLL 768,512 Б `daf83eba…`; хостовий NSP із офіційною іконкою Switch (з власної NSP користувача) зібрано й статично перевірено (`3dce0294…`), а mods NSP — `109105a9…` (690,424,024 Б). Тести CLI: 117; справжні запуски NSP із CLI лишаються перевіреними через dry-run/фейкові скрипти. Залишається: фінальне перезбирання NSP зі шляхами `/switch/StardewMAPI-nx/` + виправленнями продуктивності, встановлення/запуск через DBI на залізі з вилученим SD Content, опційно `.nsz`. |
| **Запікання модів, проксі, Harmony** | 🟡 Наскрізь запеклося, злінкувалося й завантажилося в NeXium; залізо + фінальне перезбирання очікуються | Форк SMAPI без JIT, офлайн Patcher (prefix/postfix/finalizer), проходи GamePatcher (16; керовані прапорцями `nsp-content-root` через `--content-root`, `use-managed-mod-content-images` через `--mod-content-images`, опційний `compress-saves-zlib` через `--zlib-saves`, опційний діагностичний `save-timing` через `--save-timing`), `Baking` (`BakedModCatalog.g.cs`, `BakedMods.csproj`, виконуваний bootstrap, вбудований план із застосування), `Proxies` (проксі `GetApi<T>`), `ContentReaders` (333/333 рядків XNB-reader'ів; шрифтові атласи DXT1/3/5) і AOT-безпечний стаб-фасад `0Harmony` — усе працює на хості. План-контракт M0 виправлено (`e25224f`: план із застосування, власники за UniqueID, вкладені `+`, детерміновано; тести Patcher 34 / Baking 78). Керований PNG-декодер `StardewMAPI.Nx.ModContent` (312 тестів; побайтово ідентичний Skia на 71/71 випадках) + прохід `use-managed-mod-content-images` + автоматичне розміщення/патчинг у `stage_bake`; NPCMapLocations 3.5.2 аналізується як Green/Bakeable (47 тестів). Моди e2e додано (`a3998b4`): ILLink завжди зберігає назви параметрів (`--keep-metadata parametername`), корені метаданих SMAPI.Toolkit збережено, `SkiaSharp.dll` типово виключено в збірках модів, коли розміщено помічник ModContent, BOM у `stage_bake.sh` прибрано; mods NRO 266,351,552 Б `86b942dc…` (81 модуль, 280,273/281,070 методів, `.text` 121,500,256 Б, запас CALL26 2.53 МіБ), mods NSP 690,424,024 Б `109105a9…`. Завантаження в NeXium: `Loading assembly /BakedMods.dll`, SMAPI 4.5.2 без JIT, `Loaded 1 mods`, NPCMapLocations завантажено на титульному екрані, 60 Гц, 0 помилок. UI модів/PNG-декодування в грі на залізі й фінальне перезбирання артефактів лишаються очікуваними. |
| **Транспайлери / динамічний Harmony** | 📐 Дизайн надано; план-контракт M0 виправлено, реалізація очікується | [`docs/research/transpiler-harmony.md`](docs/research/transpiler-harmony.md) описує офлайн-хост транспайлера часу збирання зі справжнім Harmony 2.3.3 (ізольований ALC, захоплення `CodeInstruction`/`ILGenerator` назад у Cecil IL), поверхню фасаду часу лінкування, ін'єкцію з урахуванням EH і статичний оцінювач місць виклику для динамічних `Harmony.Patch`/`PatchProcessor`. Виправлення плану-контракту M0 додано (`e25224f`; див. [`plan-contract-fixes.md`](docs/research/plan-contract-fixes.md)); віхи реалізації транспайлера/EH M1–M5 лишаються очікуваними, а поточний Patcher обробляє лише атрибутні prefix/postfix/finalizer. |
| **Вібрація (rumble)** | ✅ Виправлено; перевірено в NeXium, відчуття на залізі очікується | Стандартний драйвер джойстика SDL2 для Switch із devkitPro ламав вібрацію (handheld-пади ніколи не отримували HID-хендл, амплітуди/частоти були поза діапазоном, caps повертали 0, лише 1 хендл). `native/mgruntime/patches/sdl2-rumble.patch` виправляє набори кандидатів стилів handheld/No1, запитує 2 хендли (відкат 1), відображає амплітуду 0..1 і фіксовані 160/320 Гц, повідомляє caps і ліниво реініціалізується; `monogame-rumble.patch` додає діагностику `mg-rumble:`; `build.sh` під'єднує обидва. Перезібрано `libmgruntime.a` 10,411,160 Б (`79f6d7e2…`). У NeXium `mg-smoke2` docked (No1/FullKey) і handheld (Handheld/Handheld) PASS із HID IPC cmd 203/0/206 rc=0; тест відчуття/налаштування на справжньому контролері очікується. |
| **GUI / єдина точка входу** | ✅ Реалізовано (Windows WPF); перевірено headless | `StardewMAPI.nx.Builder` (`src/StardewMAPI.Nx.Gui`, `net11.0-windows`, лише вбудований WPF, без NuGet; `EnableWindowsTargeting` для Linux CI) + тестована `src/StardewMAPI.Nx.Gui.Core` (180 тестів; кросплатформна обробка шляхів виправлена в `d87f750`; лог вирівняний ліворуч/зверху з рядками, закольорованими за статусом — зелений ok / жовтий warn / червоний error+stack / білий info — через `LogClassifier`, 93 тести, `c19f680`). Одновіконна форма для гри/модів/`prod.keys`/виводу/title/іконки/версії, пакета NSP чи SD, мінімального AOT, `--zip`, режиму Docker і розширених перевизначень; 15-перевірочний preflight/doctor із підказками виправлень; запускає `stardewmapi-nx build`, транслює живий лог, показує чипи етапів (`prepare → patch → bake → aot → link → package → nsp`), підтримує скасування, читає `build-manifest.json` і зберігає налаштування в `%APPDATA%\StardewMAPI-nx\gui-settings.json`. WPF-додаток перевірено лише компіляцією в headless-режимі (інтерактивний UI не випробовувався). CLI анонсує `--content-root`/`--no-content-root`, тож поле content-root/перевірка можливостей у GUI працюють, а збірки NSP успадковують типовий `romfs:/Content`; **Full** mod AOT лишається вимкненим, доки CLI не анонсує full AOT inputs. Вміст ключів ніколи не відображається, не логується, не копіюється й не зберігається. |
| **Екранна клавіатура (OSK)** | ❌ Не реалізовано | Введення тексту в грі працює; системна програмна клавіатура не під'єднана (низький пріоритет). |

### Перевірена базова лінія

- **Еталонне залізо:** Nintendo Switch V2 (Mariko), HOS 23.6.0, CFW UltraNX 3.1 R4 (на базі Atmosphere), handheld 1280×720; офіційна Stardew Valley 1.6.15.13 (Global `0100E65002BB8000`, Japan `01009DF004CBC000`).
- **Поточний уніфікований ванільний NRO:** 234,924,240 Б, SHA-256 `947e4463af88c44ffd5c7b6584546be0f0681665a8a289072b7528ef830bb6bc`, зібраний із hw4 AOT-набору (72 модулі, 235,615/236,411 методів, BCL-патч 4 правки) + rumble `libmgruntime.a`; завантаження в NeXium: 60 Гц на 1280×720, звук + рядки `mg-rumble:`, 0 помилок, без `ErrorLogs/`. Перевірка на реальному залізі (завантаження/збереження, дисплей 720p/Full HD, вібрація) очікується.
- **NRO з виправленням завантаження збережень (`hw4`):** 234,920,144 Б, SHA-256 `91cfe3df…9b3304`; настільна проба лише через рефлексію завантажила наскрізь і нове звичайне XML-збереження, і імпортоване офіційне збереження; round-trip на залізі очікується.
- **Mods NRO / NSP (`a3998b4`):** mods NRO для NPCMapLocations 3.5.2 — 266,351,552 Б, SHA-256 `86b942dc…` (81 модуль, 280,273/281,070 методів, `.text` 121,500,256 Б, запас CALL26 2.53 МіБ); mods NSP — 690,424,024 Б, SHA-256 `109105a9…`; завантаження в NeXium: `Loaded 1 mods`, NPCMapLocations завантажено на титульному екрані, 60 Гц, 0 помилок.
- **NSP compat / хостовий NSP (`4f53613`):** compat-DLL MonoGame 768,512 Б `daf83eba…` (devoptab/абсолютні шляхи TitleContainer); хостовий NSP з офіційною іконкою Switch `3dce0294…`, статично перевірено; фінальне перезбирання + запуск на залізі очікуються.
- **Докази збережень/імпорту:** ранній `launcher.log` із заліза показує запуск `mg-audio:`, монтування/імпорт офіційного збереження лише для читання через `switch-saves:` і цілі глибини 1920×1080; збій завантаження hw3 був спричинений багами reflection-reader'а (тепер виправлено в BCL-патчі), а не zlib-файлом.
- **Цикл розробки:** NeXium 0.1.0 на Windows (лише NRO, без ключів/прошивки; видаляйте застарілий `<homebrew_dir>/<name>.nro` перед кожним запуском) і реальне залізо через MTP (`tools/mtp-tool`).

---

<a id="architecture"></a>

## Архітектура

StardewMAPI-nx має **офлайн-збирання на хості** (`.NET 11` на Windows/Linux) і **homebrew-середовище виконання**, злінковане в NRO/NSP.

### Конвеєр збирання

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

| Етап | Що він робить | Основні результати |
| --- | --- | --- |
| **`stage_prepare.sh`** | Перевіряє теку гри (`Content/`, `Stardew Valley.dll`, `MonoGame.Framework.dll`), копіює Content/збірки/моди/overlay до робочої теки поза репозиторієм. | `prepare.json`, підготовлені `game/`, `mods/`, `overlay/` |
| **`stage_patch.sh`** | Виконує офлайн IL-проходи `GamePatcher` над `Stardew Valley.dll` (+ опційно `Newtonsoft.Json.dll`), за потреби підставляє compat-DLL MonoGame 3.8.6.1 і `ContentReaders.dll` (`--content-readers`), запускає Harmony-`Patcher` для модів, коли існують DLL модів, і генерує P/Invoke-стаби (`NativeStubs`). Проходи охоплюють стаби настільних сервісів (`stub-sdk`, буфер обміну, завершення процесів, клавіатура, локальна мультиплеєрна гра, deep cloner, знімки екрана), перемикання глифів контролера, видалення динамічного коду LZ4/Newtonsoft, `register-baked-content-readers`, `add-item-should-serialize-overrides`, керований прапорцем прохід `nsp-content-root` (`--content-root [ROOT]`, типово `romfs:/Content`, записується в `patch.json`) опційний прохід `compress-saves-zlib` (`--zlib-saves`, `zlibSaves` у `patch.json`) та опційний діагностичний прохід `save-timing` (`--save-timing`, `saveTiming` у `patch.json`). | `patch/game/managed/`, `game-patch-report.json`, `native-stubs/pinvoke_stubs.c`, `patch.json` |
| **`stage_bake.sh`** | На хості (коли присутні моди): планує/застосовує підтримувані Harmony-патчі модів, повторно виводить запечений план із звіту застосування (`Patcher apply --plan-out/--full-plan-out`, власники за UniqueID маніфесту через `--mods-dir`, вкладені імена `+`, детерміновано), генерує й компілює `BakedMods.dll` (каталог + API-проксі + виконуваний bootstrap), готує no-JIT `StardewModdingAPI.dll` + замикання, `StardewMAPI.Nx.ModContent.dll`, фасад `0Harmony` і DLL модів у `aot-inputs/`, патчить `StardewModdingAPI.dll` проходом `use-managed-mod-content-images` (автовизначений помічник або `--mod-content-images`) і за замовчуванням патчить динамічні делегати `Newtonsoft.Json.dll`; `modContentImagesPatch`/`newtonsoftPatch` у `bake.json`. `--minimal-aot-inputs` зменшує набір середовища виконання. | `catalog/`, `BakedMods.dll`, `aot-inputs/`, `bake.json`, `smapi-internal/` |
| **`stage_aot.sh`** | Автоматично патчить SDK net9.0-libnx `System.Private.Xml.dll` через `GamePatcher.Cli patch-bcl` (11 правок: 4 правки коректності writer + reader R1/R2/R3 плюс 7 правок продуктивності кешів метаданих; якщо не вимкнено), обрізає через ILLink, збільшує пули трамплінів mono (напр., `ntrampolines=65536`, `nimt-trampolines=65536`), компілює кожен модуль через `mono-aot-cross` (`full,static,direct-icalls,direct-pinvoke`), перевіряє MVID/SHA-256 між trimmed і RomFS. Підтримує додаткові корені модів і `--extra-library-trim`, щоб вкластися в бюджет AOT `.text`. | AOT-об'єкти, `romfs/` (trimmed DLL + `icudt77l.dat`), `mono_aot_modules.h`, `aot-manifest.json` |
| **`stage_link.sh`** | Збирає нативний лаунчер (`src/native`) і статично лінкує AOT-об'єкти, середовище виконання mono-nx, ICU, libnx, libmgruntime/SDL2/FAudio (з патчами дисплея v2 + вібрації), NVK `libvulkan.a`, P/Invoke-стаби, BCL-native стаби й лінкер-скрипт таблиці AOT-методів. | `StardewMAPI-nx.elf`, `StardewMAPI-nx.nro`, `.map`, `.nacp`, `link-manifest.json` |
| **`stage_package.sh`** | Збирає `sdcard/` (`switch/StardewMAPI-nx.nro`, `switch/StardewMAPI-nx/Content`, `mods-builtin.json`, опційний zip; розкладка SD нижче). У режимі запечених модів готує `smapi-internal/`, теки модів лише з даними (DLL лишаються AOT-скомпільованими в RomFS) і `mods-builtin.json`, похідний від `bake.json`. SD-пакетний zip (`--zip`) досі потребує `zip` у PATH хоста. | `sdcard/`, `package-manifest.json`, опційний `.zip` |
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

- **Лаунчер (`src/native/`)**: точка входу NRO на libnx. Створює дерево runtime-даних на SD у `sdmc:/switch/StardewMAPI-nx/`, задає `HOME=/switch/StardewMAPI-nx/home`, `XDG_*` під ним і `TMPDIR=/switch/StardewMAPI-nx/tmp`, ініціалізує RomFS і mono-nx (`aot_config.ini`, ICU, небуферизований `sdmc:/switch/StardewMAPI-nx/logs/launcher.log`, розщеплення обмеженої купи в `shared/heap.c`), реєструє AOT-модулі (CoreLib першим), за потреби дзеркалить `romfs:/Content/ContentHashes.json` (задаючи `STARDEWMAPI_NX_CONTENT_ROOT=romfs:/Content`), `romfs:/smapi-internal` і `romfs:/Mods` на SD для збірок NSP, виконує імпорт збережень лише для читання, відкриває налаштовану вхідну збірку (`/Stardew Valley.dll`, або `/BakedMods.dll` для запечених модів) у `MONO_AOT_MODE_FULL`, потім `chdir("sdmc:/switch/StardewMAPI-nx")`, `mono_jit_exec` і чисто виходить у hbmenu.
- **Нативні патчі середовища виконання (`native/mgruntime/patches/`)**:

  | Патч | Призначення |
  | --- | --- |
  | `sdl2-vulkan.patch` | Драйвер SDL2 для Switch: підтримка вікон Vulkan WSI, виправлений віртуальний дисплей 1920×1080, хук `SetWindowResizable`, без скидання до 1280×720 під час від'єднання від док-станції. |
  | `sdl2-audio.patch` | Період аудіопристрою 1024 кадри, мікшер SDL на ядрі 2, зміни аудіо з обмеженим очікуванням. |
  | `sdl2-rumble.patch` | HID-вібрація джойстика SDL2 для Switch: кандидати стилів handheld/No1, 2 хендли (відкат 1), амплітуда 0..1, 160/320 Гц, звітування можливостей, лінива реініціалізація при зміні стилю, логи `mg-rumble:`. |
  | `monogame-switch.patch` | Адаптація MonoGame DesktopVK Native/SDL для Switch (dlshim `"mgruntime"`, мапінг контролера Switch, `SDL_GetDesktopDisplayMode` як `CurrentDisplayMode`, Design C v2 `SetOutputResolution`/масштабування viewport). |
  | `monogame-rumble.patch` | Діагностика `mg-rumble:` для `MGP_GamePad_GetCaps`/`MGP_GamePad_SetVibration`. |
  | `monogame-buffer-sync.patch` | VMA flush для некоґерентних буферів CPU→GPU і безпечне відкидання буферів in-flight (виправляє розірвані/мерехтливі спрайти на NVK). |
  | `monogame-vma-errors.patch` | Перевірки/діагностика помилок VMA, очищення staging, менше витоків пам'яті. |
  | `monogame-faudio-xact.patch` | Заповнює `FAudioBuffer` у `MGA_Buffer_InitializeXact` (музика/SFX XACT), правильна тривалість ADPCM, діагностика `mg-audio:`. |

- **Керована сумісність MonoGame (`native/monogame-compat/`)**: збирає `MonoGame.Framework.dll` на базі MonoGame 3.8.6.1 із застарілим API-поверхом 3.8.0.1641, на який посилається Stardew 1.6.15 (96 типів / 454 члени), дисплеєм Design C v2 і виправленням потоку RomFS для NSP (`TitleContainer.OpenStream`/`OpenStreamNoException` приймають devoptab/абсолютні шляхи, як-от `romfs:/...` і `sdmc:/...`, через `MG.OpenRead`/`PlatformOpenStreamDirect`; compat-DLL 768,512 Б `daf83eba…`) у `patches/monogame-stardew-compat.patch`.
- **SMAPI без JIT (`external/Switch-Smapi`, вбудований плагін)**: форк SMAPI 4.5.2 із режимом збирання `SMAPI_NO_JIT`, `IPlatformHost`/`IBakedModCatalog`/`EmbeddedEntry.Run`, `HarmonyPlanRegistry` і AOT-безпечним стаб-фасадом `0Harmony`. Хостовий адаптер (`src/StardewMAPI.Nx.Host`) реалізує POSIX-кореневі шляхи SD під `/switch/StardewMAPI-nx/...` і залишає опційні хуки геймпада/вібрації невстановленими. Патчинг Atmosphere `exefs/subsdk9`, `main.npdm`, генерація IPS і bootstrap SD-логера тут неактивні.
- **Офлайн-конвеєр модів**: гейти сумісності аналізатора + звіт (fail/warn/pass для кожного гейту, рішення про запікання) → `Patcher` (атрибутні prefix/postfix/finalizer, `__state`, аргументи ref/out, `__instance`/`__result`/`__N`/`___field`; транспайлери, динамічні виклики `Harmony.Patch`, інстансні патчі та цілі з обробниками винятків (EH) не підтримуються) → каталог/проксі/bootstrap `Baking` + план із застосування → фасад `0Harmony` + `HarmonyPlanRegistry` + патчений `Newtonsoft.Json` → AOT. `ContentReaders` мапить усі 333 рядки XNB-reader'ів (323 реєстрації + 10 попередньо зареєстрованих) і декодує шрифтові атласи DXT1/3/5. Керований PNG-контент модів: `StardewMAPI.Nx.ModContent.dll` (усі типи кольорів/глибини/фільтри PNG, Adam7, tRNS, DEFLATE, премножений `Color[]`, що відповідає Skia) розміщується, а `StardewModdingAPI.dll` патчиться `stage_bake.sh` (`use-managed-mod-content-images`), тож `assets/buildings.png` від NPCMapLocations більше не потребує `libSkiaSharp`; оновлення гейта аналізатора робить NPCMapLocations 3.5.2 Green/Bakeable (`MOD_CONTENT_PNG_MANAGED_DECODER` Info, non-PNG помилки), а запуск модів на пристрої очікується. Транспайлери/динамічний Harmony мають дизайн (`docs/research/transpiler-harmony.md`) із доданими виправленнями плану-контракту M0; реалізація M1–M5 очікується.
- **Інструменти XNB/контенту (`StardewMAPI.Nx.Xnb`, `StardewMAPI.Nx.SwitchAssets`)**: парсер XNB v5 (LZX/LZ4), аудит reader'ів/ефектів, diff контенту PC проти Switch і планувальник опційного overlay.

### Розкладка SD-карти та збережень

Усі runtime-дані живуть в одній теці на SD, `/switch/StardewMAPI-nx/` (`sdmc:/switch/StardewMAPI-nx/`, POSIX `/switch/StardewMAPI-nx/...`), поруч із файлом NRO/NSP. Лаунчер задає `HOME=/switch/StardewMAPI-nx/home` з `XDG_*` під ним, `TMPDIR=/switch/StardewMAPI-nx/tmp` і `chdir("sdmc:/switch/StardewMAPI-nx")` перед `mono_jit_exec`. Нічого не читається й не пишеться під `sdmc:/stardew/`; **жодної міграції зі спадкових `/stardew` не реалізовано** (користувач видалив старі перенесені дані). Офіційні збереження консолі, як і раніше, імпортуються лише для читання з NAND під час кожного запуску в новий шлях `Saves`.

```text
sd root (sdmc:)
├── switch/
│   ├── StardewMAPI-nx.nro          # packaged NRO (sdcard/switch/StardewMAPI-nx.nro), sibling of the data folder
│   └── StardewMAPI-nx/
│       ├── Content/                # SD Content for NRO/SD mode; NSP mode mirrors only Content/ContentHashes.json here (Content stays in romfs:/Content)
│       ├── Mods/<folder>/          # mod data files (manifest, assets, i18n); DLLs are AOT-compiled; NSP mirrors romfs:/Mods here
│       ├── smapi-internal/         # SMAPI config/metadata/blacklist/i18n; NSP mirrors romfs:/smapi-internal here
│       ├── logs/launcher.log       # launcher/runtime log (and SMAPI-latest.txt)
│       ├── tmp/                    # TMPDIR
│       ├── official-save-data/     # read-only mirror of the official title's save data (switch_saves.c)
│       ├── saves-import/           # optional fallback folder for official saves (e.g. DBI/JKSV backups)
│       ├── mods-builtin.json       # packaged mod manifest (stage_package.sh)
│       ├── version.json            # package metadata (stage_package.sh)
│       └── home/
│           ├── .config/StardewValley/
│           │   ├── Saves/          # game saves: <farm>_<id>/{SaveGameInfo, <farm>_<id>}
│           │   └── startup_preferences
│           ├── .local/share/StardewValley/ErrorLogs/
│           └── .cache/
```

**Імпорт офіційних збережень Switch.** Перш ніж Mono запуститься, `src/native/switch_saves.c` перелічує користувацькі дані збережень консолі для Stardew (`0100E65002BB8000` Global, `01009DF004CBC000` Japan), відкриває їх лише для читання, дзеркалить у `sdmc:/switch/StardewMAPI-nx/official-save-data/` і імпортує теки, що містять `SaveGameInfo`, у `sdmc:/switch/StardewMAPI-nx/home/.config/StardewValley/Saves/`. Основний файл збереження офіційної Switch 1.6.15.13 стиснений zlib (`78 9C`); імпортер визначає zlib RFC 1950, потоково зчитує його в буфер з обмеженням 64 МіБ, просуває лише провалідований XML (`SaveGameInfo` + основний файл збереження) і в разі будь-якої помилки розпакування/формату відкатується до сирого копіювання. Наявні збереження зберігаються (перемагає перший імпорт); дані збережень консолі ніколи не записуються, а експорт назад на консоль не реалізовано. Власний `SaveGame.TryReadSaveFile` гри також автоматично визначає перший байт `0x78` і загортає потік у `Ionic.Zlib.ZlibStream(Decompress)` (збій завантаження hw3 був спричинений багами reflection-reader'а, а не zlib-файлом); інфлятор лаунчера лишається безпечним шляхом. Прохід zlib-*writer*'а збережень злито як опційний (`deb9530`: `compress-saves-zlib` / `--zlib-saves`, збереження ~90 КБ замість ~3 МБ, типово вимкнено до перевірки на залізі).

**Робота над content-root для NSP.** Ланцюжок content-root уже додано (`e1c66f2`, під'єднання CLI `c6e1423`): прохід GamePatcher `nsp-content-root` переписує `GameRunner..ctor`, щоб вибирати корінь контенту з `STARDEWMAPI_NX_CONTENT_ROOT` (інакше `Content`), і змушує `LocalizedContentManager.GetContentRoot()` повертати `/switch/StardewMAPI-nx/Content`; `stage_patch.sh --content-root [ROOT]` (типово `romfs:/Content`) вмикає прохід і записує `contentRoot` у `patch.json`; `stage_nsp.sh` вбудовує `Content/` у `romfs:/Content` і записує `contentRoot` у `nsp-manifest.json`. `build --nsp` типово задає етапу patch `--content-root romfs:/Content` (перевизначення через `--content-root [ROOT]` або відмова через `--no-content-root`), а `doctor` додає перевірку `nsp-content-root`. Лаунчер виявляє `romfs:/Content/ContentHashes.json`, задає `STARDEWMAPI_NX_CONTENT_ROOT=romfs:/Content` і дзеркалить `ContentHashes.json`, `romfs:/smapi-internal` і `romfs:/Mods` на SD у `sdmc:/switch/StardewMAPI-nx/` (зберігаючи наявні конфіги користувача, як-от `config.json`; файли лише на SD не чіпаються), а Baking генерує шляхи `/switch/StardewMAPI-nx/Mods/<folder>`. Compat MonoGame `TitleContainer.OpenStream`/`OpenStreamNoException` тепер дозволяють devoptab/абсолютні шляхи (`romfs:/...`, `sdmc:/...`) через `MG.OpenRead`/`PlatformOpenStreamDirect` (`4f53613`; нова compat-DLL 768,512 Б `daf83eba…`), що виправляє помилку завантаження Content із RomFS NSP; NSP з офіційною іконкою Switch (JPEG 256×256 з власної NSP користувача) зібрано й статично перевірено (`3dce0294…`). Mods NSP із вбудованим Content зібрано аналогічно (`109105a9…`, 690,424,024 Б), а його mods NRO завантажився в NeXium з NPCMapLocations. Залишається: фінальне перезбирання NSP/модів зі шляхами `/switch/StardewMAPI-nx/` + виправленнями продуктивності, та встановлення/запуск через DBI на залізі з вилученим SD Content.

---

<a id="layout"></a>

## Структура репозиторію

```text
StardewMAPI-nx/
├── README.md · README.ru.md · README.uk.md · README.zh.md
├── LICENSE · THIRD_PARTY_NOTICES.md · global.json · StardewMAPI-nx.sln
├── .gitattributes                       # LF for *.sh / *.patch (Docker bash/patch)
├── src/
│   ├── StardewMAPI.Nx.Cli/              # `stardewmapi-nx` CLI + real build orchestrator
│   ├── StardewMAPI.Nx.Core/             # game discovery/validation, mod graph, manifest parsing
│   ├── StardewMAPI.Nx.Analyzer/ (+ .Cli) # Cecil static analysis, compatibility gates + report
│   ├── StardewMAPI.Nx.Patcher/ (+ .Cli)  # offline Harmony scanner/plan/IL applier
│   ├── StardewMAPI.Nx.GamePatcher/ (+ .Cli) # game/Newtonsoft IL passes + BCL patch-bcl
│   ├── StardewMAPI.Nx.Baking/ (+ .Cli)  # BakedMods catalog, proxies integration, bootstrap, host sources
│   ├── StardewMAPI.Nx.Proxies/ (+ .Cli) # GetApi<T> scanner + reflection proxy generator
│   ├── StardewMAPI.Nx.ContentReaders/ (+ .Cli) # XNB reader activation + DXT decoders (ContentReaders.dll)
│   ├── StardewMAPI.Nx.ModContent/       # managed PNG mod-content decoder helper (net8.0, no SkiaSharp)
│   ├── StardewMAPI.Nx.Xnb/ (+ .Cli)     # XNB v5/LZX/LZ4 parser, content/effect audit
│   ├── StardewMAPI.Nx.NativeStubs/ (+ .Cli) # P/Invoke scanner + C stub generator
│   ├── StardewMAPI.Nx.Packaging/        # SD payload / NRO packaging helpers
│   ├── StardewMAPI.Nx.SwitchAssets/ (+ .Cli) # PC-vs-Switch Content diff + overlay planning
│   ├── StardewMAPI.Nx.Gui/              # WPF single-entry builder app (StardewMAPI.nx.Builder, Windows)
│   ├── StardewMAPI.Nx.Gui.Core/         # testable GUI logic: preflight, args, log/stage parsing, settings
│   ├── MonoGame.Framework.Reference/    # CI fallback Color reference stub for ModContent
│   ├── StardewMAPI.Nx.Plugins.Abstractions/ · StardewMAPI.Nx.Plugins.SwitchSmapi/ # plugin host + adapter
│   ├── StardewMAPI.Nx.Host/             # Switch AOT platform host (not in .sln; needs real no-JIT SMAPI)
│   └── native/                          # native launcher: main.c, switch_saves.c, Makefile, aot_config.ini, shared/, stubs/
├── tests/                               # 14 xUnit test projects (+ fixtures/StubSmapi, no game files)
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

| Шлях | Вміст |
| --- | --- |
| `src/` | Хостові бібліотеки й CLI на .NET 11: `Cli`, `Core`, `Analyzer`, `Patcher`, `GamePatcher`, `Baking`, `Proxies`, `ContentReaders`, `ModContent` (керований PNG-помічник на net8.0), `Xnb`, `NativeStubs`, `Packaging`, `SwitchAssets`, `Plugins.*`, `Host`, `Gui` / `Gui.Core` (WPF-збирач + тестоване ядро), `MonoGame.Framework.Reference` (стаб для CI), а також `src/native/` (лаунчер для Switch). |
| `tests/` | 14 тестових проєктів xUnit для бібліотек/CLI, ModContent, ядра GUI, проб згенерованого коду й середовища виконання, та фікстури (без файлів гри). |
| `scripts/` | Канонічні stage-скрипти (`stage_prepare`, `stage_patch`, `stage_bake`, `stage_aot`, `stage_link`, `stage_package`, `stage_nsp`), `common.sh`, `build_hacbrewpack.sh`, `aot-trim/`, `docker/Containerfile.toolchain`, `nsp/`. |
| `native/` | Нативні компоненти/bring-up середовища виконання: `mgruntime` (DesktopVK + патчений SDL2 + FAudio), `monogame-compat`, `hello`, `smoke`, `vk-smoke`, `xml-probe`. |
| `external/` | Git-підмодуль `Switch-Smapi` (no-JIT форк SMAPI 4.5.2 + фасад `0Harmony`, закріплено `c3eaa12`). |
| `tools/` | Обгортки запуску CLI (`stardewmapi-nx.sh`/`.ps1`) і `mtp-tool` (помічник копіювання/видалення через MTP для Switch на Windows, включно з рекурсивним посторінковим видаленням файлів `delete-dir`). |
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

> **Експериментально.** Хостові інструменти, WPF GUI і шлях ванільного NRO працюють, але порт досі в ранньому попередньому перегляді: ви збираєте хостові CLI/бібліотеки, збираєте образ тулчейну, надаєте локальні входи для лінкування й запускаєте Docker на Windows/macOS. Очікуються перевірка на залізі завантаження/збереження (включно з опційним zlib-writer'ом), дисплея Design C v2, відчуття вібрації та UI модів/PNG-декодування в грі; фінальні перезбирання NSP/модів після міграції SD-шляхів і встановлення NSP на залізі залишаються.

### 1. Хостове збирання й тести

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

`src/StardewMAPI.Nx.Host` навмисно поза рішенням; збирайте його явно лише тоді, коли існує справжній no-JIT `StardewModdingAPI.dll`:

```bash
dotnet build src/StardewMAPI.Nx.Host/StardewMAPI.Nx.Host.csproj -c Release
```

Рішення тепер включає WPF-додаток `StardewMAPI.Nx.Gui` (лише Windows) і `StardewMAPI.Nx.Gui.Core` (+ його 180 тестів). На не-Windows хостах збирайте/тестуйте проєкт GUI Core явно, якщо WPF-додаток не може відновитися/зібратися там.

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
- **Стан/обмеження:** WPF-додаток компілюється, а `Gui.Core` має 180 модульних тестів (headless; 93 тести `LogClassifier`); інтерактивний запуск/прохід кліками по UI не перевірявся в цьому headless-середовищі. CLI тепер анонсує `--content-root`/`--no-content-root` (поле content-root у GUI і типовий режим NSP діють), тоді як опції **Full** mod AOT лишаються вимкненими, доки CLI не анонсує full AOT inputs (поточний CLI використовує мінімальні AOT-входи).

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

Ключові моменти:

- Зібрані допоміжні CLI автоматично знаходяться в `src/*/Cli/bin/{Release,Debug}/` (спершу зберіть рішення; тепер воно включає PNG-декодер `ModContent` і його reference-фолбек `MonoGame.Framework`). Сумісна DLL MonoGame за замовчуванням — `native/monogame-compat/out/MonoGame.Framework.dll` (зберіть `native/monogame-compat/build.sh`, якщо її немає); `ContentReaders.dll` генерується автоматично, якщо не передано `--content-readers` або `--no-content-readers`.
- На Windows/macOS `aot`, `link` і `nsp` виконуються в Docker (`--docker-image stardewmapi-nx-toolchain:20260219-rel3`); на Linux вони виконуються на хості, якщо тулчейн встановлено (перемикачі `--docker`/`--no-docker`). `stage_aot.sh` застосовує BCL-виправлення `patch-bcl` автоматично (`--bcl-patch`/`--no-bcl-patch` у скрипті; `bclPatch` в `aot-manifest.json`).
- `stage_bake.sh` потребує no-JIT `StardewModdingAPI.dll` (збирається з `external/Switch-Smapi` з `-p:SMAPI_NO_JIT=true`; `--build-harmony` збирає фасад `0Harmony`) і вмикається автоматично, коли задано `--mods-dir`. Він автоматично виявляє `StardewMAPI.Nx.ModContent.dll`, розміщує його в `aot-inputs/` і патчить `StardewModdingAPI.dll` проходом `use-managed-mod-content-images` (або передайте `--mod-content-images PATH`); також вбудовує план Harmony, виведений із застосування (`--plan-out`/`--full-plan-out`, власники з `--mods-dir`).
- Результати: NRO у `<workdir>/build/link/StardewMAPI-nx.nro`, набір для SD у `<output>/sdcard/`, `build-manifest.json`/`package-manifest.json` в `<output>`, логи етапів у `<workdir>/logs/`. Додайте `--nsp --keys <prod.keys>`, щоб запустити `stage_nsp.sh` як етап 7 після `package` (див. нижче).
- Для покрокових ручних запусків, точних опцій і змінних середовища див. [`scripts/README.md`](scripts/README.md) і [`docs/research/cli-build-pipeline.md`](docs/research/cli-build-pipeline.md) (включно з §6 про NSP CLI).

### 5. Збирання непідписаного homebrew NSP (експериментально)

`stardewmapi-nx nsp` пакує злінковані результати (`<workdir>/build/link`: `StardewMAPI-nx.elf`, `romfs/`, `StardewMAPI.nx.nacp`) і `Content/` через `scripts/stage_nsp.sh`. `build --nsp` додає той самий етап після `package`; `--from-stage nsp` виконує лише етап NSP на наявній робочій теці.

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

- **Результати:** `<output>/StardewMAPI-nx-<version>.nsp` + `nsp-manifest.json` (типовий title id `0100535444570000`, типова іконка `scripts/nsp/icon-256.jpg`, типовий Content `<workdir>/build/prepare/game/Content`; лог `<workdir>/logs/nsp.log`). Хостовий NSP, зібраний з офіційною іконкою Switch (JPEG 256×256 з власної NSP користувача через `--icon`), — це `3dce0294…`; типова іконка лишається `scripts/nsp/icon-256.jpg`. `--zip` додатково пише `<output>/StardewMAPI-nx-<version>-nsp.zip`, що містить NSP + `nsp-manifest.json`, через stdlib-записувач `ZipFile`; SD-пакетний zip (`stage_package.sh --zip`) досі потребує `zip` у PATH хоста.
- **Ключі:** `--keys` (або `STARDEWMAPI_NX_PROD_KEYS` / `STARDEWMAPI_NX_KEYS` / `~/.switch/prod.keys`) має вказувати поза репозиторій; шлях монтується лише для читання (`/keys/prod.keys:ro` у Docker), CLI ніколи не читає вміст і не зберігає його в маніфестах, а перевіряються/логуються лише назви ключів.
- **Content root:** `build --nsp` типово задає для `stage_patch.sh` `--content-root romfs:/Content`, щоб гра читала Content із RomFS NSP; перевизначте через `--content-root [ROOT]` (власні корені попереджають, коли вбудований Content очікує `romfs`) або відмовтеся через `--no-content-root` (попередження `[NSP_CONTENT_ROOT_DISABLED]`). `--content-root` також доступний у звичайних збірках NRO; `--content-root` і `--no-content-root` взаємовиключні. `build-manifest.json` записує `ContentRoot`; `plan --nsp` записує типовий варіант.
- **NSP-перевірки doctor:** `stardewmapi-nx doctor --workdir "$WORKDIR" --keys "/path/to/prod.keys" [--content-dir <dir>] [--output <dir>]` повідомляє про `nsp-files`, `nsp-toolchain`, `nsp-hacbrewpack`, `nsp-keys`, `nsp-content`, `nsp-output` і `nsp-content-root` (читає `<workdir>/build/patch/patch.json`: OK, коли `contentRoot.mode=romfs`, інакше WARN; лише для читання OK/WARN/SKIP, ніколи не фатально).
- **Docker:** на Windows/macOS `nsp` за замовчуванням загортає `stage_nsp.sh` у `stardewmapi-nx-toolchain:20260219-rel3` (`--no-docker` для хоста). Образ, зібраний із `Containerfile.toolchain`, містить hacbrewpack v3.05; зі старішим образом один раз виконайте `bash scripts/build_hacbrewpack.sh --workdir "$WORKDIR"`, щоб з'явився `<workdir>/toolchain/hacbrewpack`.
- **Поточне обмеження:** ланцюжок content-root і виправлення RomFS `TitleContainer` на місці; хостовий NSP із вбудованим Content та офіційною іконкою Switch зібрано й статично перевірено (`3dce0294…`), а попередній e2e NSP мав 678,531,800 Б із hactool NPDM/IVFC GOOD. Досі очікуються: фінальне перезбирання NSP зі шляхами `/switch/StardewMAPI-nx/` + виправленнями продуктивності, справжнє збирання NSP із CLI у контейнері та встановлення/запуск через DBI на залізі з вилученим SD Content. Опції CLI перевірено тестами dry-run/фейкових скриптів і перевірками doctor (117 тестів CLI). Пряме використання `docker run ... stage_nsp.sh` і далі задокументовано в [`scripts/README.md`](scripts/README.md).

### 6. Розгортання й запуск

**NRO (поточний перевірений шлях):**

1. Скопіюйте набір для SD (`<output>/sdcard/` → корінь SD) через `tools/mtp-tool` (включно з `mtp-tool delete-dir` для рекурсивного посторінкового видалення файлів; DBI перериває видалення тек) або кардрідер. Розкладка пакування кладе NRO в `/switch/StardewMAPI-nx.nro`, а всі runtime-дані — під `/switch/StardewMAPI-nx/` (`Content/`, `Mods/`, `smapi-internal/`, `logs/`, `tmp/`, `home/`, ...). Тримайте `/switch/StardewMAPI-nx/Content/` (3,561 файл, ~561 МБ) на SD-карті для збірок NRO.
2. На Switch запустіть його з **hbmenu у режимі title-takeover / повної пам'яті** (утримуйте **R**, вибираючи hbmenu / опцію title takeover). NRO потребує повного профілю пам'яті застосунку; режиму applet недостатньо.
3. Перший запуск помірний: Content завантажується з SD, лаунчер створює `/switch/StardewMAPI-nx/home`, виконується імпорт збережень, і гра стартує на титульному екрані. Логи: `sdmc:/switch/StardewMAPI-nx/logs/launcher.log`; помилки гри: `sdmc:/switch/StardewMAPI-nx/home/.local/share/StardewValley/ErrorLogs/`. Жодної міграції зі спадкових `/stardew` не реалізовано.
4. Приберіть тестові збірки/логи з SD-карти після завершення. Для циклу розробки в NeXium видаляйте застарілий кешований `<homebrew_dir>/<name>.nro` перед кожним запуском (`<NEXIUM_DATA_ROOT>/NRO/<name>.nro` для патченого бінарника, `%APPDATA%\NeXium\NRO\<name>.nro` для стокового 0.1.0), інакше буде віддано стару копію RomFS.

**NSP (експериментально):**

1. На Switch із CFW відкрийте **DBI** і скористайтеся його MTP-відповідачем: `5: SD Card install` або `6: NAND install`, потім перетягніть `.nsp` у вікно DBI Explorer (або скопіюйте його на SD-карту й встановіть через DBI → Browse SD Card). UltraNX 3.1 R4 постачається з патчами підписів (`sys-patch`); непідписаний homebrew NSP потребує патчів підписів для запуску. Не встановлюйте на консоль без CFW.
2. Встановлений застосунок запускається з головного меню як повноцінний Application. Перевірте в `launcher.log` рядки `NSP romfs Content detected` / `STARDEWMAPI_NX_CONTENT_ROOT=romfs:/Content`; збереження/логи лишаються на SD у `/switch/StardewMAPI-nx/home/...` і `/switch/StardewMAPI-nx/logs/`.

**Швидкі приклади CLI:**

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

1. **Пакет перевірок на залізі** — завантажити поточний уніфікований NRO (`947e4463…`, hw4 AOT + rumble libs) на Switch V2 і перевірити: завантаження нового звичайного XML-збереження та імпортованого офіційного збереження, повторне збереження й повторне завантаження (`ErrorLogs`/`launcher.log`); дисплей Design C v2 у Windowed/Borderless/Fullscreen HD/Full HD (вивід 720p/1080p, живе перемикання 1280↔1920, `startup_preferences`); відчуття вібрації на handheld Joy-Con і docked Pro Controller. BCL-виправлення завантаження збережень (4 правки коректності; настільна проба завантажує обидва справжні збереження), BCL-кеші метаданих для продуктивності завантаження/збереження (7 правок, ~407k→~4k пошуків, побайтово ідентичний вивід, `eb12b2f`; опційний діагностичний прохід `save-timing` готовий) і HID-виправлення вібрації SDL2 злито; перевірка на залізі (включно з таймінгом завантаження/збереження) очікується. Прохід zlib-стиснення **writer**'а збережень злито як опційний (`deb9530`: `compress-saves-zlib` / `--zlib-saves`, збереження ~90 КБ, типово вимкнено; reader уже автоматично визначає zlib) і потребує перевірки на залізі.
2. **Налаштування відчуття вібрації** — підтвердити відчуття актуаторів на залізі (NeXium перевіряє лише IPC cmd 203/0/206); за потреби налаштувати відображення амплітуди (0..1) / фіксованих 160/320 Гц; перевірити, що від'єднання/повторне під'єднання до док-станції й заміна контролера запускають ліниву реініціалізацію. ERM-мотори GameCube поза межами; прямий шлях `GamePad.SetVibration` у Stardew працює без хостового хука `Rumble` у SMAPI.
3. **Моди наскрізь на пристрої** — наскрізний ланцюжок модів додано (`a3998b4`): керований PNG-декодер `StardewMAPI.Nx.ModContent` (312 тестів; побайтово ідентичний Skia на 71/71 випадках), прохід `use-managed-mod-content-images`, метадані назв параметрів ILLink + корені метаданих SMAPI.Toolkit, типове виключення `SkiaSharp.dll`, коли розміщено помічник ModContent, прибирання BOM у `stage_bake`. Mods NRO для NPCMapLocations 3.5.2 (266,351,552 Б `86b942dc…`; 81 модуль, запас CALL26 2.53 МіБ) завантажився в NeXium (`Loaded 1 mods`, NPCMapLocations на титульному екрані, 60 Гц, 0 помилок), а mods NSP зібрано (690,424,024 Б `109105a9…`). Далі: завантаження на залізі, перевірка UI модів/PNG-декодування в грі (overlay карти), потім мод, що використовує Harmony; перезбудувати фінальні артефакти після міграції SD-шляхів; тримати дескриптор збереження ILLink для серіалізованих типів TMXTile для TMX-модів.
4. **NSP наскрізь** — `nsp`, `build --nsp`, прохід content-root + під'єднання CLI, дзеркалення лаунчером, перевірка doctor `nsp-content-root` і виправлення devoptab RomFS `TitleContainer` (`4f53613`, compat-DLL 768,512 Б `daf83eba…`) уже додано; хостовий NSP з офіційною іконкою Switch зібрано й статично перевірено (`3dce0294…`). Залишається: фінальне перезбирання NSP зі шляхами `/switch/StardewMAPI-nx/` + виправленнями продуктивності, справжнє збирання NSP із CLI у контейнері, потім встановлення через DBI + запуск із головного меню на залізі з вилученим SD Content. Опційно `.nsz`.
5. **Транспайлери / динамічний Harmony / EH-цілі** — дизайн надано в [`docs/research/transpiler-harmony.md`](docs/research/transpiler-harmony.md); виправлення плану-контракту M0 додано (`e25224f`; див. [`plan-contract-fixes.md`](docs/research/plan-contract-fixes.md)): план із застосування вбудовується після `Patcher apply`, `Owner` = UniqueID маніфесту (`ModOwnerResolver --mods-dir`), нормалізація вкладених типів `+` і детерміноване впорядкування (тести Patcher 34 / Baking 78). Віхи реалізації M1–M5 (офлайн-хост транспайлера зі справжнім Harmony 2.3.3, ін'єктор з урахуванням EH, поверхня фасаду, динамічний оцінювач місць виклику) лишаються очікуваними; поточний Patcher обробляє лише атрибутні prefix/postfix/finalizer.
6. **Доведення GUI** — WPF-збирач (`StardewMAPI.nx.Builder`) і Core уже в `main` (CI виправлено через `EnableWindowsTargeting`); подання логу вирівняне ліворуч/зверху й закольороване за статусом через `LogClassifier` (`c19f680`, 93 тести класифікатора / 180 тестів `Gui.Core`). Перевірте інтерактивний UI на робочому столі Windows, за бажанням попередньо заповніть `ContentRoot` значенням `romfs:/Content` для виводу NSP / додайте перемикач `--no-content-root`, і увімкніть опції **Full** mod AOT, щойно CLI їх анонсує.
7. **Решта зміцнення середовища виконання** — аудит делегатів/рефлексії завершено ([`docs/research/aot-delegate-sites.md`](docs/research/aot-delegate-sites.md)): жодного виправлення IL гри/BCL не потрібно для п'яти реєстрів делегатів (`TokenParser`, `GameStateQuery`, `Event`, `ItemQueryResolver`, `TriggerActionManager`), `StaticDelegateBuilder` чи BmFont; залишкові ризики — обрізані члени `TMXTile` на шляху модів (TMX-моди), латентний узагальнений `GeneratedApiProxyRuntime.InvokeMethod`, екзотичні узагальнення Newtonsoft, узагальнення `NetRefTypes` лише для мережевого коду/мультиплеєра та 23 пропущені узагальнені обгортки. Залишається робота: **системна екранна клавіатура** (введення в грі працює); візуальна перевірка в NeXium обмежена (завантаження compute-текстур NVK там не підтримується), тож візуальні перевірки/FPS потребують заліза; перевірки масштабування в док-станції/VI; релізний контрольний пункт/артефакти, перезбирання Containerfile й фінальний прохід документації після очікуваних виправлень.

**Відомі обмеження за задумом:**

- Без JIT/інтерпретатора: моди, що покладаються на `Reflection.Emit`, динамічні патчі Harmony, непідтримувані настільні API чи нативні настільні бібліотеки, позначаються/відхиляються; зміна модів вимагає перезбирання.
- Підтримується лише відібрана підмножина патернів SMAPI/Harmony: статичні атрибутні prefix/postfix/finalizer через `Patcher` (транспайлери, динамічний `Harmony.Patch` та інстансні/EH-цілі спроєктовано або обмежено гейтами, але не реалізовано). NPCMapLocations 3.5.2 (чистий SMAPI, без Harmony) — перший реальний тестовий об'єкт; його завантаження PNG обробляє керований декодер, він аналізується як Green/Bakeable, а mods NRO завантажився в NeXium із `Loaded 1 mods` (UI в грі/залізо очікуються). Керований декодер підтримує лише PNG (non-PNG дані у `.png` відхиляються з помилкою SMAPI про недійсний PNG).
- Гейти аналізатора — статичні IL-евристики (без аналізу потоків даних/виявлення рефлексії); мод, що пройшов перевірку, усе одно може зламатися пізніше на етапі запікання/компіляції/виконання, а код виходу CLI аналізатора лишається 0 навіть за Fail/Warn — перевіряйте звіт/вердикт.
- WPF GUI працює лише на Windows і наразі перевірений компіляцією в headless-режимі (без інтерактивної автоматизації UI); `--content-root` підтримується CLI (опційно; `--nsp` типово використовує `romfs:/Content`), тоді як Full mod AOT inputs лишаються вимкненими, доки не існують відповідні прапорці CLI.
- Файли NSP містять ігровий контент, зібраний із власної копії користувача, і не є релізними артефактами; прохід content-root, під'єднання CLI і виправлення RomFS `TitleContainer` існують, а NSP із вбудованим Content зібрано й статично перевірено, але фінальне перезбирання зі шляхами `/switch/StardewMAPI-nx/` і тест встановлення/запуску на залізі очікуються.
- Аудит делегатів/рефлексії AOT не знаходить потреби у виправленнях для типового одиночного шляху; залишкові ризики на шляху модів (обрізані члени моделі `TMXTile` для TMX-модів, узагальнені виклики API-проксі, екзотичні узагальнення Newtonsoft) і узагальнення мережевого коду мультиплеєра лишаються задокументованими ризиками.
- Офіційна збірка Switch використовує sgen XML-серіалізатори; наш порт використовує шлях reflection-серіалізатора й тому потребує виправлення BCL `System.Private.Xml.dll` (тепер 4 правки коректності writer + reader R1/R2/R3 плюс 7 правок продуктивності кешів метаданих) для повної підтримки збереження/завантаження. Round-trip/таймінг на залізі з виправленим завантажувачем, опційним zlib-writer'ом збережень і діагностикою `save-timing` досі очікуються.

---

<a id="docs"></a>

## Документація

**Документація проєкту**

- [Архітектура](docs/ARCHITECTURE.md) — компоненти, конвеєр, стек середовища виконання, обмеження.
- [Початковий план і журнал bring-up](docs/plans/2026-12-19-initial-plan.md) — чекліст фаз і останні підтверджені результати на залізі.
- [Системний дизайн](docs/superpowers/specs/2026-12-19-stardewmapi-nx-design.md) — цілі, нецілі, обмеження.
- [Повідомлення про сторонні компоненти](THIRD_PARTY_NOTICES.md) — ліцензії та посилання на джерела.
- [Форки та проєкти upstream](docs/FORKS.md) — наші опубліковані базові форки (`DreadLord025/mono-nx`, `DreadLord025/dotnet_runtime`), що змінилося й чому, та подяки.
- [README скриптів збирання](scripts/README.md) — кожен stage-скрипт, опція, маніфест і код виходу.
- [README WPF GUI](src/StardewMAPI.Nx.Gui/README.md) — форма `StardewMAPI.nx.Builder`, перевірки preflight, виконавець збирання й налаштування.
- [README нативного лаунчера](src/native/README.md) · [README mgruntime](native/mgruntime/README.md) · [README monogame-compat](native/monogame-compat/README.md) · [README mtp-tool](tools/mtp-tool/README.md)

**Дослідницькі нотатки (`docs/research/`) — ключові документи**

- **Bring-up середовища виконання:** [`vanilla-nro-bringup-v5.md`](docs/research/vanilla-nro-bringup-v5.md) (цикл рендерингу титульного екрана, ContentReaders, шрифти DXT) · [`vanilla-nro-bringup-v4.md`](docs/research/vanilla-nro-bringup-v4.md) · [`aot-trampolines.md`](docs/research/aot-trampolines.md) · [`aot-stage-hardening.md`](docs/research/aot-stage-hardening.md) · [`stardew-aot-spike.md`](docs/research/stardew-aot-spike.md)
- **Дефекти на залізі:** [`hw-defect-audio.md`](docs/research/hw-defect-audio.md) · [`hw-defect-ui-scaling.md`](docs/research/hw-defect-ui-scaling.md) (v1 масштаб UI/світу + v2 Design C типовий 720p/вибір Full HD) · [`hw-defect-rumble.md`](docs/research/hw-defect-rumble.md) (першопричина й виправлення HID-вібрації SDL2 для Switch; NeXium docked/handheld PASS, відчуття на залізі очікується) · [`aot-runtime-hazards.md`](docs/research/aot-runtime-hazards.md) · [`aot-delegate-sites.md`](docs/research/aot-delegate-sites.md) (аудит делегатів/рефлексії: типовий одиночний шлях не потребує виправлень; залишкові ризики TMX/проксі на шляху модів)
- **Збереження:** [`xml-save-crash.md`](docs/research/xml-save-crash.md) (NRE writer'а + BCL `patch-bcl` + доповнення §7) · [`xml-load-crash.md`](docs/research/xml-load-crash.md) (збій завантаження: AmbiguousMatch reader'ів R2/R3 + баги матеріалізації колекцій, BCL-патч із 4 правок, настільна проба, NRO hw4, аналіз zlib reader/writer) · [`switch-save-compat.md`](docs/research/switch-save-compat.md) (розкладка офіційних збережень, імпорт лише для читання, доповнення про zlib inflate) · [`zlib-saves.md`](docs/research/zlib-saves.md) (опційний writer `compress-saves-zlib` / `--zlib-saves`, збереження ~90 КБ, типово вимкнено до заліза) · [`save-load-performance.md`](docs/research/save-load-performance.md) (перф-патч BCL-кешів метаданих: 7 правок, ~407k→~4k пошуків, опційний прохід `save-timing`; таймінг на залізі очікується) · [`xmlserializer-aot.md`](docs/research/xmlserializer-aot.md)
- **Аналізатор, моди та SMAPI:** [`analyzer-gates.md`](docs/research/analyzer-gates.md) (гейти, рішення про запікання, звіт Markdown/text/JSON; NPCMapLocations Green/Bakeable, PNG Info + помилки non-PNG зображень) · [`mod-content-images.md`](docs/research/mod-content-images.md) (керований PNG-декодер `StardewMAPI.Nx.ModContent`, паритет зі Skia, прохід `use-managed-mod-content-images` + під'єднання в `stage_bake`) · [`plan-contract-fixes.md`](docs/research/plan-contract-fixes.md) (план Harmony із застосування, власники за UniqueID маніфесту, вкладені імена `+`) · [`transpiler-harmony.md`](docs/research/transpiler-harmony.md) (дизайн офлайн-транспайлерів, динамічного Harmony, EH-цілей; M0 додано, M1–M5 очікуються) · [`mod-bake-stage.md`](docs/research/mod-bake-stage.md) · [`baked-mod-catalog.md`](docs/research/baked-mod-catalog.md) · [`mods-link-budget.md`](docs/research/mods-link-budget.md) (81-модульний mods NRO, назви параметрів ILLink / корені метаданих SMAPI.Toolkit, типове виключення SkiaSharp, завантаження в NeXium) · [`getapi-proxies.md`](docs/research/getapi-proxies.md) · [`harmony-stub-facade.md`](docs/research/harmony-stub-facade.md) · [`smapi-nojit-implementation.md`](docs/research/smapi-nojit-implementation.md) · [`smapi-bootstrap.md`](docs/research/smapi-bootstrap.md) · [`real-mod-test-subject.md`](docs/research/real-mod-test-subject.md)
- **Патчинг і контент:** [`game-patcher-v2.md`](docs/research/game-patcher-v2.md) · [`content-readers.md`](docs/research/content-readers.md) · [`native-stubs.md`](docs/research/native-stubs.md) · [`xnb-effects-audit.md`](docs/research/xnb-effects-audit.md) · [`switch-assets-input.md`](docs/research/switch-assets-input.md)
- **Рендеринг і платформа:** [`monogame-mgruntime-build.md`](docs/research/monogame-mgruntime-build.md) · [`monogame-managed-compat.md`](docs/research/monogame-managed-compat.md) · [`monogame-smoke-ladder.md`](docs/research/monogame-smoke-ladder.md) · [`monogame-vulkan.md`](docs/research/monogame-vulkan.md) · [`vk-smoke-nro.md`](docs/research/vk-smoke-nro.md) · [`hello-aot-nro.md`](docs/research/hello-aot-nro.md) · [`native-launcher.md`](docs/research/native-launcher.md) · [`mono-nx.md`](docs/research/mono-nx.md) · [`nexium.md`](docs/research/nexium.md) · [`nexium-memory.md`](docs/research/nexium-memory.md)
- **Пакування й конвеєр:** [`nsp-packaging.md`](docs/research/nsp-packaging.md) · [`nsp-implementation.md`](docs/research/nsp-implementation.md) · [`nsp-romfs-stream-fix.md`](docs/research/nsp-romfs-stream-fix.md) (виправлення шляху TitleContainer devoptab/romfs, compat-DLL `daf83eba…`, хостовий NSP `3dce0294…` з офіційною іконкою) · [`cli-build-pipeline.md`](docs/research/cli-build-pipeline.md) (оркестратор збирання; §6 NSP CLI, `build --nsp`, NSP-перевірки doctor, `--zip`) · [`toolchain-layout.md`](docs/research/toolchain-layout.md) · [`ci.md`](docs/research/ci.md) (робочий процес CI; виправлення WPF/ModContent зазначено в комітах `7b7e9da`/`7ff5787`)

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
- **exelix11 (порт mono-nx, dotnet_runtime libnx) і JohnUzoka (mono-nx / terrabuilder-nx)** — за доведення, що .NET-ігри можуть працювати на Switch homebrew через Mono AOT; наші опубліковані базові форки — [`DreadLord025/mono-nx`](https://github.com/DreadLord025/mono-nx) (форк [exelix11/mono-nx](https://github.com/exelix11/mono-nx), гілка `switch-improvements`/`master` @ `18b0df1`) та [`DreadLord025/dotnet_runtime`](https://github.com/DreadLord025/dotnet_runtime) (форк [exelix11/dotnet_runtime](https://github.com/exelix11/dotnet_runtime), гілка libnx без змін, `FORK_NOTES.md` на `fork-docs` @ `3c10796a7`); див. [docs/FORKS.md](docs/FORKS.md).
- **StardewModders (mod-reference-assemblies)** — за опубліковані reference-збірки.
- **Розробники емулятора NeXium** — за відкритий емулятор Switch, що використовується в циклі розробки.
- **rlaphoenix (hacBrewPack)** і **SciresM (hactool)** — за інструменти пакування й перевірки NSP.
- Усі автори модів, тестувальники й контриб'ютори спільнот Stardew Valley і Switch homebrew.

**Форк Switch-Smapi** у [`external/Switch-Smapi`](external/Switch-Smapi) закріплено на [`DreadLord025/Switch-Smapi`](https://github.com/DreadLord025/Switch-Smapi) (`c3eaa12`) і використано як вбудований плагін (шар сумісності SMAPI 4.5.2 без JIT, фасад `0Harmony`, семантика модів), а не як bootstrap Atmosphere.

**Застереження:** Stardew Valley — торгова марка відповідних правовласників. Nintendo Switch — торгова марка Nintendo. StardewMAPI-nx **не пов'язаний, не спонсорується й не схвалюється** ConcernedApe, командою SMAPI, Sickhead Games, Nintendo або devkitPro. Інструмент не містить і не підтримує пропрієтарні SDK, витекле програмне забезпечення, файли гри чи обхід ліцензій. Ви маєте надати власну легально отриману копію гри; поширення файлів гри або перезібраних ігрових бінарників заборонено.
