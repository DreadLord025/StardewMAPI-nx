**English** | [Русский](README.ru.md) | **Українська** | [中文](README.zh.md)

<div align="center">

# StardewMAPI-nx

**Офлайн-інструмент AOT-збирання модів і порт середовища виконання, який перетворює вашу власну настільну копію Stardew Valley 1.6.15.x і моди SMAPI на homebrew-застосунок NRO для Nintendo Switch.**

[![Status](https://img.shields.io/badge/status-early%20preview-F59E0B?style=for-the-badge)](#status)
[![License](https://img.shields.io/badge/license-MIT-22C55E?style=for-the-badge)](LICENSE)
[![Host](https://img.shields.io/badge/host-Windows%20%7C%20Linux-3B82F6?style=for-the-badge)](#requirements)
[![Target](https://img.shields.io/badge/target-Switch%20homebrew%20NRO-E11D48?style=for-the-badge)](#how-it-works)
[![.NET](https://img.shields.io/badge/.NET-11-7C3AED?style=for-the-badge)](#requirements)
[![Toolchain](https://img.shields.io/badge/toolchain-Docker%20%7C%20WSL2-0EA5E9?style=for-the-badge)](#requirements)

</div>

> [!IMPORTANT]
> **Ранній попередній перегляд — хостові інструменти реалізовано, триває bring-up рантайму.** Рішення збирається без попереджень, **714 тестів, що проходять**, у `Core` (98), `Analyzer` (11), `Packaging` (29), `SwitchAssets` (61), `Patcher` (25), `GamePatcher` (104), `Baking` (76), `ContentReaders` (64), `NativeStubs` (70), `Xnb` (70), `Proxies` (53) та CLI `stardewmapi-nx` (53). Хостові команди (`doctor`, `game inspect`, `mods inspect`, `mods validate`, `analyze`, `plugin list|probe`, `plan`, `build`-каркас, `version`) працюють. **Mono AOT hello-world NRO** (`native/hello`) зібрано й перевірено запуском у NeXium у режимі `MONO_AOT_MODE_FULL` та на реальній Switch V2 (Mariko, HOS 23.6.0, UltraNX 3.1 R4). **Сирий Vulkan NVK smoke NRO** (`native/vk-smoke`, `VK_NN_vi_surface`, 1280×720 RGBA8, FIFO, 3 образи swapchain) видає 300 кадрів і проходить PASS у NeXium і **на реальній Switch V2** (перевірено на залізі: чисте повернення в hbmenu). **MonoGame DesktopVK smoke NRO** (`mg-smoke.nro` — `libmgruntime.a`, патчений SDL2 Vulkan WSI, FAudio, NVK) видає 300 кадрів на 60 Гц і проходить PASS у NeXium і **на реальній Switch V2** (перевірено на залізі: суцільний CornflowerBlue ~5 с, чисте повернення в меню). Рендерер MonoGame DesktopVK / NVK, AOT-збірка Stardew і генерація справжнього Stardew-NRO **ще не завершені**: команда `build` поки створює план збірки та заготовки stage-скриптів, а не грабельний NRO.

---

## Зміст

- [Огляд](#overview)
- [Статус і план розвитку](#status)
- [Як це працює](#how-it-works)
- [Вбудований плагін Switch-Smapi](#switch-smapi)
- [Вимоги](#requirements)
- [Запланований CLI](#planned-cli)
- [Структура репозиторію](#layout)
- [Початок роботи](#getting-started)
- [Ліцензія](#license)
- [Документація](#docs)
- [Подяки та застереження](#credits)

---

<a id="overview"></a>

## Огляд

**StardewMAPI-nx** — відкритий набір інструментів, мета якого — взяти власну настільну копію **Stardew Valley 1.6.15.x** (Steam, GOG або будь-яка інша локальна інсталяція) разом із текою **модів SMAPI** і зібрати самодостатній **homebrew NRO для Nintendo Switch**, у який моди заздалегідь скомпільовано (AOT).

Гра й моди обробляються **офлайн на хості Windows або Linux**. Специфічні для Switch елементи оформлення (наприклад, значки кнопок геймпада) за бажанням можна накласти з власного дампа Switch. Файли гри не поширюються разом із цим репозиторієм.

| Це | Це не |
| --- | --- |
| Офлайн-збирач AOT для вашої власної настільної гри та модів SMAPI | Завантажувач модів для офіційної гри з eShop на Switch |
| Homebrew NRO на відкритих компонентах (`mono-nx`, MonoGame DesktopVK, Mesa NVK, SDL2, FAudio, libnx) | Розповсюджувач Stardew Valley, модів, консольних ключів або дампів гри |
| Конвеєр AOT-компіляції (Mono AOT + LLVM) для ARM64 / Horizon OS | Середовище виконання з JIT; щоб додати або змінити мод, потрібно перезібрати NRO |
| Homebrew-проєкт, який не використовує офіційну гру для Switch | Пов'язаний із ConcernedApe, SMAPI, Nintendo чи devkitPro або схвалений ними |

> **Увесь конвеєр в одному рядку:** ваша гра + ваші моди → офлайн-перезапис IL для Harmony → Mono AOT + LLVM → NRO з Vulkan → набір для SD-карти.

---

<a id="status"></a>

## Статус і дорожня карта

> **Поточний етап:** Фаза 1 — хостові інструменти реалізовано (ранній попередній перегляд); Фаза 2 — Mono AOT hello-world NRO завантажується в NeXium, bring-up рендерера та гри триває.

| Фаза | Зміст | Статус |
| --- | --- | --- |
| **0 — Каркас** | Налаштування репозиторію, submodule `external/Switch-Smapi`, дизайн/план, документація, CI | **Готово** |
| **1 — Host builder MVP** | Валідація гри, граф модів, аналізатор, прототип офлайн-Harmony-патчера, плагіни, CLI, пакування, diff Switch-активів, тести | **Реалізовано** (CLI покриває `game inspect`, `mods inspect`, `mods validate`, `analyze`, `plan`, `build`-каркас; зв'язка stage-скриптів у процесі) |
| **2 — Bring-up рантайму** | Mono AOT hello-world NRO, рендерер DesktopVK + NVK, запуск vanilla-гри | **У процесі** (libnx smoke NRO і Mono AOT hello-world NRO завантажуються в NeXium; Mono AOT hello-world перевірено на реальній Switch V2; сирий Vulkan NVK smoke NRO проходить PASS у NeXium і на реальній Switch V2; AOT-компіляція managed-збірок Stardew пройшла — `Stardew Valley.dll` 53 976/53 999 методів за 28.5 с, trimmed-набір 71/72 DLL (див. `docs/research/stardew-aot-spike.md`); `stage_aot.sh` доопрацьовано й перевірено end-to-end (14 входів гри → 71 trimmed → 71/71 AOT, 231 963/232 780 методів, 124.8 с); MonoGame DesktopVK `mgruntime` зібрано (`libmgruntime.a`, патчений `libSDL2.a` з Vulkan WSI, `libFAudio.a`), `mg-smoke.nro` (MonoGame clear-screen через Mono AOT + NVK) проходить у NeXium — 300 кадрів CornflowerBlue на 60 Гц; **перевірено на реальній Switch V2** — чисте повернення в меню; нативний лаунчер + `stage_link.sh` перевірені end-to-end (`stage_aot` hello → NRO 61.5 МБ → завантаження в NeXium); XNB-аудит контенту (3 550 файлів, 57 типів reader; усі 1 019 текстур `Color`) + перезібраний Vulkan-ефект `ShadowRemove` XNB (1 486 Б, перевірено офлайн) (`docs/research/xnb-effects-audit.md`); **повний vanilla-конвеєр злінковано**: `stage_patch` v2 (GamePatcher 9/9 + заміна MonoGame + NativeStubs 2 963 стаби) → `stage_aot` (71 DLL, 231 775/232 595 методів, `.text` 96.5 MiB) → `stage_link` → `StardewMAPI-nx.nro` 225 352 060 Б; завантаження в NeXium доходить до managed `Main`, перша відмова — спроба JIT `GameRunner..ctor` (13 відсутніх API MonoGame) + `GetFolderPath` Debug.Fail (`docs/research/vanilla-nro-bringup.md`); виправлення в роботі; **MonoGame smoke ladder rung 2 проходить у NeXium** — `SpriteBatch`/`SpriteEffect` + `BasicEffect` (`mw3d draws=600`), геймпад через SDL-мапінг, тон FAudio, 27/27 піксельних снепшотів (`mg-smoke2.nro` 77.7 МБ на SD для перевірки на залізі); link-костилі (`.mono_aot_method_tables` linker script/specs + 105 weak BCL-native стабів) і HOME-фікс лаунчера внесено в репо — vanilla-лінк лише скриптами 225 352 060 Б (0 undefined), NeXium проходить `Program.WriteLog` і гра пише `ErrorLogs/NullPlayer_*.txt` (перша відмова була `GameRunner..ctor` JIT); **зібрано MonoGame managed compat DLL** (`native/monogame-compat`: 0 missing типів/членів проти посилань Stardew, 96 типів/454 члени; AOT `Stardew Valley.dll` 46 265/46 288, skipped 47→23, `GameRunner..ctor` скомпільовано; всього 231 833/232 629, `.text` 96.60 МБ); запуск `mg-smoke2` на залізі підтвердив геймпад (10 подій стіка) і писк FAudio, але спрайти рвалися/мерехтіли — виправлено в `native/mgruntime/patches/monogame-buffer-sync.patch` (бракувало VMA flush для некоґерентних mapped-буферів NVK + перевикористання in-flight discard-буферів; новий NRO **перевірено на залізі (PASS)**: рівні спрайти + градієнтний квад, рухомий квадрат, чутний писк, 50 input-подій); **vanilla bring-up v3** (compat DLL + HOME + `sdmc:/stardew/Content`): boot проходить `GameRunner..ctor`, NVK/SDL init, XACT wave banks, `ContentHashes.json`, завантаження XNB з SD через reflection-readers, далі abort `Ran out of trampolines of type 0 ... (limit 4096)` на `Data/Weapons.xnb`; діагностичний `ntrampolines=65536` вантажить усі `Data/*`, `LooseSprites`, `Maps`, `Lighting`, `Cursors`, `TileSheets`, `Characters/Farmer` і впирається в `VK_ERROR_OUT_OF_DEVICE_MEMORY` на текстурі `Characters/Farmer/pants.xnb` (пам'ять гостя NeXium; 96 живих GPU-алокацій = 287 МБ, 0 free) (`docs/research/vanilla-nro-bringup-v3.md`); `stage_aot.sh` отримав пули трамплінів (`ntrampolines`, дефолт 65536, мінімум робочий 4608; `AOT_TRAMPOLINE_OPTIONS` для інших пулів): з 65536 вантажаться всі 51 XNB (`Data/*`, `LooseSprites`, `Maps`, `TileSheets`, `Characters/Farmer/{hairstyles,shirts,pants}`), далі GPU OOM; +28 Б `.text` на трамплін, NRO +1.72 МБ відносно 4096; `docs/research/aot-trampolines.md`); **ContentReaders**: `StardewMAPI.Nx.ContentReaders` генерує `ContentReaders.dll` (176 640 Б, SHA-256 `f5387c8f…2022`; початкова Color-only збірка 173 568 Б `b8fcf29d…8210`; декодування Dxt1/3/5 для шрифтових атласів додано в v5), що реєструє всі 333 рядки XNB-reader'ів через `ContentTypeReaderManager.AddTypeCreator` (323 зареєстровано — 317 MonoGame closed-generic, 4 baked-заміни для internal-reader'ів, 2 прямі `xTile`/`BmFont` — плюс 10 уже pre-registered; 0 незіставлених; 333/333 точних ключі перевірені desktop-пробою; 10 реальних XNB вантажаться через згенеровані reader'и) і прохід GamePatcher `register-baked-content-readers` вставляє `ContentReaderRegistration.Register()` у `Game1::.ctor` (`--content-readers`; реальне застосування перевірено); on-device AOT/NeXium e2e ще не запускався (`docs/research/content-readers.md`); **проба `XmlSerializer`**: `native/xml-probe` (22 AOT-модулі, NRO 96 736 440 Б) PASS у NeXium — mono-nx full AOT повідомляє `IsDynamicCodeSupported=false`, тому BCL `XmlSerializer` іде шляхом `ReflectionOnly` reader/writer і дає байт-у-байт той самий XML, що desktop .NET 9, для всіх stardew-патернів (8/10 pass; 2 очікувані відмови BCL на `IDictionary`); обхід не потрібен (`docs/research/xmlserializer-aot.md`); **причина OOM у NeXium** (`docs/research/nexium-memory.md`): `VK_ERROR_OUT_OF_DEVICE_MEMORY` — це половина гостьової купи libnx/newlib (768 МБ із жорстко заданої в NeXium купи NRO 1.5 ГіБ) — NVK `memalign()`-ить з неї кожну GPU-алокацію, а env/config/CLI-налаштування немає; перезібраний NeXium із патчем пам'яті (купа `0xCC000000`, спліт 1632+1632 МБ) проходить `pants.xnb`, компілює шейдери й презентує перший кадр під Dynarmic (пік купи 950.5 МБ; Rustarmic розходиться в `nak_rs`; стоковий бінар і `%APPDATA%\NeXium` користувача не змінені; на залізі спліт ~3.1 ГБ 1574+1570 МБ, проблема не виникає); **Vanilla bring-up v5 — досягнуто render-loop титульного екрана**: `stage_patch --content-readers` (compat MonoGame + 10 проходів, вкл. `register-baked-content-readers`; Stardew Valley.dll 5 390 848 Б `013d50cf…`) → `stage_aot` (15 коренів, 72 модулі вкл. `ContentReaders.dll` 3 723/3 723, 235 556/236 352 методів, `ntrampolines=65536`) → `stage_link` → **NRO 229 931 816 Б SHA-256 `f4effed3…c07d5`**; перший boot виявив 23 Dxt3-атласи SpriteFont → `BakedTexture2DReader` тепер декодує Dxt1/3/5 (`BakedDxt`, паритет з MonoGame `DxtUtil` PASS; `ContentReaders.dll` 176 640 Б `f5387c8f…2022`); у NeXium 0.1.0 (патчений 1632+1632 МБ і **стоковий** спліт 1024+512 МБ) NRO крутить стабільний **60 Гц present-loop 4+ хвилини** (13 200 кадрів, 0 помилок, немає `ErrorLogs/`, 3 000 кадрів у прогоні з інжектованим вводом) — текстури в NeXium невидимі (немає NVK compute texture upload); тест на залізі попереду (`docs/research/vanilla-nro-bringup-v5.md`); OOM v4: половина libnx/newlib 768 МБ вичерпана 466 МіБ копій FAudio XACT + NVK; mgruntime перевірки помилок VMA/очищення staging + небуферизований `launcher.log` + спліт 2/3–1/3 для куп ≤2 ГіБ (`docs/research/vanilla-nro-bringup-v4.md`); **прогони на залізі (Switch V2 Mariko, HOS 23.6.0, UltraNX 3.1 R4, full-memory title takeover)**: ванільний NRO доходить до **титульного екрана з графікою**, геймпад працює; у першому прогоні створення світу падало -> `Ran out of trampolines of type 2 ... (limit 512)` (IMT-пул) -> `stage_aot.sh` тепер піднімає дефолти всіх пулів трамплінів (nimt 65536, nrgctx 16384, gsharedvt 4096 тощо); **hw2 NRO 234 897 104 Б** заходить на ферму (створення світу працює, скриптові діалоги NPC працюють). Відкриті дефекти на залізі: перше збереження падає в `ReflectionXmlSerializationWriter.WriteStructMethod` NRE (reflection-only XmlSerializer, `WriteDerivedTypes` -> `Inventory.WriteXml`/`Serialize<Item>`), **немає звуку в грі** (шлях FAudio/XACT; у mg-smoke2 писк чутно, звуки Horizon OS чутно), **UI і світ збільшені ~1.5x** (авто `uiScale=-1`; гра бачить 1920x1080 замість панелі 1280x720; віконний режим — маленький нерозтягнутий прямокутник) — фікси в роботі; `docs/research/xml-save-crash.md`, `hw-defect-audio.md`, `hw-defect-ui-scaling.md`, `switch-save-compat.md` |
| **3 — Офлайн-запікання SMAPI** | SMAPI без JIT, офлайн-застосування Harmony-патчів, тестові моди | **У процесі** — no-JIT шар SMAPI 4.5.2 злито (`nojit/switch-aot` → `076ffda`: `IPlatformHost`, контракт baked-mod каталогу, динамічний код вимкнено при `SMAPI_NO_JIT`, `HarmonyPlanRegistry`); `GamePatcher` — офлайн IL-патчер гри реалізовано (8 проходів перевірені на 1.6.15.24356, 55 тестів); `Patcher` v2: `__state`, finalizers, ref/out-аргументи та експорт `patch-plan.json` у форматі `HarmonyPlanRegistry` (25 тестів); `Baking` генерує `BakedModCatalog.g.cs` + csproj під no-JIT контракт (50 тестів, компіляція перевірена з реальною no-JIT DLL SMAPI); stub-фасад `0Harmony` додано у форк (`c3eaa12`: API Harmony 2.2.2.0, `AccessTools`/`Traverse` на чистій рефлексії, нуль динамічного коду, патчі маршрутизуються в `HarmonyPlanRegistry`; 264/264 перевірок); `GamePatcher` v2: `disable-lz4-compression` (`NullNetCompression`), `disable-newtonsoft-dynamic-delegates` (late-bound фабрика) та мульти-асемблейний apply (104 тести); `Proxies` сканує виклики `GetApi<T>` і генерує reflection-проксі, що реєструються через `BakedApiProxyRegistry` (52 тести; проксі NPCMapLocations GMCM + BetterGameMenu компілюються з реальною no-JIT DLL SMAPI); `Baking` тепер інтегрує `Proxies` (`GeneratedApiProxies.g.cs` у `BakedMods.csproj`, `RegisterInterfaceProxies()` → `GeneratedApiProxyRegistry`), і **NPCMapLocations 3.5.2 запечений end-to-end** (`BakedMods.dll` 17 920 Б, 0 warnings; 3 інтерфейси / 3 запити; runtime-проба `TryCreate` форвардинг OK); новий прохід GamePatcher `register-baked-content-readers` (`--content-readers`, перевірено на реальній збірці: `Game1::.ctor` +1 виклик, посилання на збірку `ContentReaders`) та активація reader'ів `ContentReaders` (333/333 рядків XNB reader'ів, `ContentReaders.dll` 173 568 Б); далі транспайлери/динамічні виклики; **`stage_bake.sh` + `stage_aot.sh --extra-assemblies-dir`** (стадія запікання модів: Patcher `plan`/`apply`, `stardewmapi-nx-baking generate`, AOT-входи вкл. no-JIT SMAPI + фасад `0Harmony` + DLL модів): запікання NPCMapLocations 3.5.2 → 14 AOT-входів (3 517 200 Б), `BakedMods.dll` 17 920 Б `999eefb1…`; AOT з extras 28 коренів → 105 модулів, 368 701/369 520 методів, `.text` 149 034 568 Б — **NRO з extras поки не лінкується** (CALL26 relocation truncated, `.text` поза вікном ~128 МіБ); лаунчер поки не викликає `EmbeddedEntry.Run(host, catalog)`; Debug-assert ILLink обійдено `--disable-opt ipconstprop` лише за наявності extras (`docs/research/mod-bake-stage.md`); **бюджет лінкування модів вирішено** (`mods-link-budget.md`): `stage_bake.sh --minimal-aot-inputs` + `stage_aot.sh --extra-library-trim` -> 81 AOT-модуль, extras **NRO 265 459 488 Б** лінкується (ELF `.text` 132 030 608 Б, запас CALL26 0.91 МіБ, 0 undefined) і завантажується у NeXium (60 Гц, 0 помилок); оцінка LLD (з коробки падає на CALL26; з правками лінкує 105 модулів, але лоадер NeXium обмежений 256 МіБ; mono LLVM AOT недоступний); бутстрап `EmbeddedEntry.Run` доходить до `SCore..ctor` (потрібні POSIX-шляхи хоста); **дослідження NSP** (`nsp-packaging.md`): одиночний непідписаний homebrew NSP із вбудованим Content збирається hacbrewpack/prod.keys (прототип 677 697 240 Б `32451f0b…`), ставиться через DBI, запускається як повне Application; спроектовано набір правок content-root; CI виправлено (Host поза `.sln`, CI зелений); `docs/research/ci.md` |
| **4 — Активи та полірування** | Опційний overlay Switch-глифів, мапінг вводу, пакування, CI, перевірка на залізі | Заплановано |

**Що вже є:** рішення .NET 11 із `StardewMAPI.Nx.Core` (98 тестів), `Analyzer` (11), `Packaging` (29), `SwitchAssets` (61), `Patcher` (25 тестів: `__state`, finalizers, ref/out-аргументи, експорт `patch-plan.json` для `HarmonyPlanRegistry`), `GamePatcher` (104 тести: 10 офлайн IL-проходів, перевірених на реальній збірці 1.6.15.24356: мульти-асемблейний apply, LZ4→`NullNetCompression`, Newtonsoft→late-bound фабрика, `register-baked-content-readers`), `ContentReaders` (64 тести: генератор активації XNB-reader'ів + прохід GamePatcher — 333/333 рядків reader'ів зіставлено, `ContentReaders.dll` 173 568 Б, 10 реальних XNB вантажаться на десктопі), `Baking` (65 тестів: генерує `BakedModCatalog.g.cs` + `GeneratedApiProxies.g.cs` + csproj, що компілюється проти SMAPI no-JIT контракту; NPCMapLocations 3.5.2 запечений end-to-end з 3 API-проксі), `NativeStubs` (70 тестів: сканер P/Invoke + генератор `pinvoke_stubs.c/h` — 2 974 унікальні символи гри, 2 969 C-заглушок, збираються devkitA64 GCC без попереджень), `Xnb` (70 тестів: парсер XNB v5 + LZX/LZ4, сканер 3 550 файлів контенту, аудит reader/MGFX; перезібраний Vulkan-ефект `ShadowRemove` XNB перевірено), `Proxies` (53 тести: сканер `GetApi<T>` + генератор reflection-проксі — 2 API-проксі NPCMapLocations компілюються з реальною no-JIT DLL SMAPI), плагінами й CLI `stardewmapi-nx` із 53 тестами (`doctor`, `game inspect`, `mods inspect`, `mods validate`, `analyze`, `plugin list|probe`, `plan`, `build`-каркас, `version`), зібраний libnx smoke NRO, Mono AOT hello-world NRO (перевірено запуск у NeXium і на реальній Switch V2 — Mariko, HOS 23.6.0, UltraNX 3.1 R4; `native/hello`, 61.5 МБ, без JIT/інтерпретатора), сирий Vulkan NVK smoke NRO (`native/vk-smoke`, `VK_NN_vi_surface`, 300 кадрів) проходить у NeXium і перевірено на реальному залізі Switch V2, дослідження в `docs/research/`, CI та submodule `Switch-Smapi`. Vanilla **StardewMAPI-nx.nro/hw2** (234 897 104 Б) завантажується на **реальному Switch V2** до титульного екрана і заходить на нову ферму (графіка, ввід, діалоги); extras-NRO з NPCMapLocations/SMAPI лінкується (265 459 488 Б); пакування в один NSP прототиповано (NSP 677 МБ із вбудованим Content); **чого ще немає:** звуку, правильного масштабу UI/світу, запису збережень (фікс XmlSerializer NRE у роботі), імпорту офіційних збережень Switch, модів end-to-end, завершеної команди `build`. Див. [початковий план](docs/plans/2026-12-19-initial-plan.md).

---

<a id="how-it-works"></a>

## Як це працює

Запланований збирач — це хостовий застосунок на .NET 11. Він перевіряє вхідні дані на хості, виконує статичний аналіз, офлайн застосовує підтримувані патчі Harmony до IL і керує закріпленим тулчейном devkitA64 (через Docker Desktop або WSL2), щоб отримати NRO і набір файлів для SD-карти.

```mermaid
flowchart LR
    subgraph Inputs["Вхідні дані (надає користувач)"]
        G["Настільна гра<br/>Stardew Valley 1.6.15.x"]
        M["Моди SMAPI"]
        S["Необов'язково: ресурси з<br/>вашого дампа Switch"]
    end

    subgraph Host["Офлайн-збирання у Windows / Linux (.NET 11)"]
        V["Пошук і<br/>перевірка гри"] --> A["Перевірка модів і<br/>залежностей"] --> X["Статичний аналіз<br/>сумісності"] --> P["Офлайн-перезапис<br/>IL для Harmony"]
        P --> C["Mono AOT + LLVM"] --> L["Компонування NRO<br/>Vulkan / NVK"] --> K["Пакування для SD"]
    end

    G --> V
    M --> A
    S -.->|необов'язково| K
    L --> O["Homebrew NRO<br/>StardewMAPI-nx.nro"]
    K --> D["Набір для SD-карти"]
```

| Етап | Що він має робити | Запланований результат |
| --- | --- | --- |
| **Пошук і перевірка** | Знаходить настільну інсталяцію `Stardew Valley 1.6.15.x` зі Steam, GOG або за будь-яким локальним шляхом; перевіряє версію, файли й керовані збірки. Перевірка DRM чи ліцензії не виконується. | Перевірений маніфест гри |
| **Перевірка модів** | Сканує моди SMAPI, перевіряє `manifest.json`, залежності, версії та порядок завантаження, видає зрозумілі діагностичні повідомлення. | Упорядкований список модів |
| **Аналіз** | Статично досліджує DLL модів через Mono.Cecil на патчі Harmony, рефлексію, динамічний код, P/Invoke і API, доступні лише на настільних ОС; повідомляє про придатність до AOT і блокатори. | Звіт про сумісність |
| **Офлайн-патчинг** | За можливості замінює заглушками непідтримувані настільні API й застосовує підтримувані патчі Harmony зі SMAPI та модів до IL перед компіляцією. | Пропатчений IL / збірки |
| **AOT-компіляція** | Компілює гру, MonoGame, шар сумісності SMAPI й моди через **Mono AOT + LLVM** для ARM64. | ARM64-об'єкти + реєстрація AOT |
| **Компонування** | Зв'язує лаунчер libnx, середовище виконання Mono, MonoGame DesktopVK, Mesa NVK Vulkan, SDL2, FAudio й AOT-модулі. | `StardewMAPI-nx.nro` |
| **Пакування** | Збирає розкладку для SD-карти, метадані та звіти збирання. Файли гри ніколи не комітяться й не потрапляють до релізних архівів. | Набір для SD + звіти |

**Цільовий рендерер.** Шлях за замовчуванням — **Vulkan**: бекенд `DesktopVK` із MonoGame (SDL2 + Vulkan + FAudio) у парі з homebrew-драйвером Vulkan для Switch на базі **Mesa NVK** (статична `libvulkan.a` з `VK_NN_vi_surface`). Реалізація не використовує пропрієтарний NVN, офіційну гру для Switch, Sickhead BRUTE або NintendoSDK. Як запасний варіант для налагодження пізніше може досліджуватися OpenGL/Mesa.

**Обмеження AOT.** У homebrew для Horizon немає практичного JIT-середовища виконання для такого навантаження, тому профіль за замовчуванням — статичний AOT без інтерпретатора. Моди, які покладаються на генерацію коду під час виконання (`Reflection.Emit`), довільні динамічні патчі Harmony, нативні бібліотеки лише для настільних ОС або непідтримувані системні API, буде позначено як несумісні, а не тихо скомпільовано неправильно.

---

<a id="switch-smapi"></a>

## Вбудований плагін Switch-Smapi

[`Switch-Smapi`](https://github.com/DreadLord025/Switch-Smapi) підключено як git-підмодуль у [`external/Switch-Smapi`](external/Switch-Smapi) і розглядається як **вбудований плагін** конвеєра збирання. Він більше не використовується як завантажувач Atmosphere `exefs/subsdk9` для офіційної гри.

| Використовується StardewMAPI-nx | Залишається неактивним у цьому конвеєрі |
| --- | --- |
| Шар сумісності публічного API SMAPI 4.5.2 (`StardewModdingAPI.dll`, `SMAPI.Toolkit.CoreInterfaces.dll`) | Завантажувальний модуль Atmosphere `exefs/subsdk9` |
| Семантика маніфестів, семантичного версіонування та завантаження модів | Патчинг дозволів `main.npdm` |
| Ресурси залежностей Harmony/JSON і внесок в офлайн-патчі | Генерація IPS/exefs-патчів і завантажувальний логер на SD-карту |

Очікується, що адаптер позначатиме компоненти, які стосуються лише Atmosphere, як неактивні й указуватиме їхні заміни на боці хоста (лаунчер libnx, перенаправлення логів Mono тощо). Автономне пакування для Atmosphere залишається в окремому репозиторії форку; сам StardewMAPI-nx не змінює офіційну гру для Switch і не завантажується в неї.

---

<a id="requirements"></a>

## Вимоги

**Цільова конфігурація та тестовий стенд:** Nintendo Switch V2 (Mariko), прошивка **HOS 23.6.0**, CFW **UltraNX 3.1 R4** (на базі Atmosphere 1.12.3), **Stardew Valley 1.6.15.13** (Global `0100E65002BB8000` / Japan `01009DF004CBC000`). Цикл розробки й тестування використовує емулятор **NeXium** під Windows із власними дампами користувача.

Цільові вимоги для розробки й (у майбутньому) запуску збирача:

| Вимога | Подробиці |
| --- | --- |
| **.NET 11 SDK** | Потрібен для запланованого хоста на C#, бібліотек і тестів. У `global.json` зараз закріплено SDK `11.0.101` із переходом уперед у межах feature band. |
| **Git** | Потрібен для клонування репозиторію та ініціалізації підмодуля `external/Switch-Smapi`. |
| **Docker Desktop або WSL2** | Заплановане середовище для Linux-контейнера з тулчейном devkitA64 / mono-nx, який використовується для збирання повного NRO. |
| **Python 3** | Необов'язково — для допоміжних скриптів і утиліт, де це зручно. |
| **Ваша власна гра й моди** | Легально отримана настільна інсталяція Stardew Valley `1.6.15.x` і моди SMAPI, які ви хочете вбудувати. |
| **Необов'язкові цілі тестування** | Switch із CFW для перевірки на реальному залізі; запуск в емуляторі — запланований цикл розробки. |

---

<a id="planned-cli"></a>

## CLI

CLI `stardewmapi-nx` реалізовано в `src/StardewMAPI.Nx.Cli` і працює на .NET 11:

```bash
stardewmapi-nx doctor
stardewmapi-nx game inspect --path "<шлях-до-Stardew-Valley>" --mods "<шлях-до-модів>" --json
stardewmapi-nx mods inspect --mods "<шлях-до-модів>"
stardewmapi-nx mods validate --mods "<шлях-до-модів>" [--game "<шлях-до-Stardew-Valley>"] [--json]
stardewmapi-nx analyze --mods "<шлях-до-модів>" [--assembly <mod.dll>] [--json]
stardewmapi-nx plugin list
stardewmapi-nx plugin probe switch-smapi --switch-smapi-bin "<папка-з-DLL-сумісності>"
stardewmapi-nx plan --game "<шлях-до-Stardew-Valley>" --mods "<шлях-до-модів>" --renderer vulkan [--json]
stardewmapi-nx build --game "<шлях-до-Stardew-Valley>" --mods "<шлях-до-модів>" --output ./stardewmapi-workspace --renderer vulkan [--dry-run]
```

| Команда | Призначення | Статус |
| --- | --- | --- |
| `doctor` | Перевірка .NET, Docker/WSL2, закріплених образів тулчейну, канонічних stage-скриптів, submodule, емулятора NeXium, тестових NRO, mtp-tool, опційного шляху до гри | Реалізовано |
| `game inspect` / `inspect` | Валідація десктопної папки гри, версії та файлів; скан маніфестів модів (Core `StardewNxInspector`) | Реалізовано |
| `mods inspect` | Скан коренів модів на `manifest.json`, підрахунок модів/контент-паків (Core `ModDiscovery`) | Реалізовано |
| `mods validate` | Розв'язання графа залежностей модів: відсутні обов'язкові залежності, невідповідності версій, цикли, попередження; опційний аналіз | Реалізовано |
| `analyze` | Статичний Cecil-аналіз DLL модів: Harmony, динамічний код, P/Invoke, непідтримувані десктопні API, рівень сумісності (JSON-звіт) | Реалізовано |
| `plugin list` / `plugin probe` | Огляд і проба вбудованого embedded-плагіна `Switch-Smapi` | Реалізовано |
| `plan` | Read-only план збірки з розв'язанням залежностей (Core) і зведенням аналізу (Analyzer) (`--json`) | Реалізовано |
| `build` | Генерація `build-plan.json` (зведення модів/аналізу, `--workdir`, `--overlay`, `--zip`, шлях до Patcher DLL) і тонких обгорток `stages/*.sh`, що викликають канонічні `scripts/stage_{prepare,patch,aot,link,package}.sh` | Каркас реалізовано; стадії AOT/link у процесі |
| `version`, `help` | Версія та довідка (включно з версіями бібліотек Core/Analyzer) | Реалізовано |

Моди вшиваються на етапі збірки: зміна набору модів завжди означає збірку нового NRO.

---

<a id="layout"></a>

## Структура репозиторію

Поточна структура (подробиці — у [`docs/ARCHITECTURE.md`](docs/ARCHITECTURE.md)):

```text
StardewMAPI-nx/
├── README.md · README.ru.md · README.uk.md · README.zh.md
├── LICENSE                              # MIT
├── THIRD_PARTY_NOTICES.md
├── global.json                          # фіксація .NET 11 SDK
├── StardewMAPI-nx.sln
├── src/
│   ├── Directory.Build.props
│   ├── StardewMAPI.Nx.Cli/              # хост CLI (stardewmapi-nx)
│   ├── StardewMAPI.Nx.Core/             # пошук і валідація гри, розв'язання модів
│   ├── StardewMAPI.Nx.Analyzer/         # статичний аналіз сумісності IL (+ Analyzer.Cli)
│   ├── StardewMAPI.Nx.Packaging/        # пакування SD-payload / NRO (+ Cli)
│   ├── StardewMAPI.Nx.SwitchAssets/     # diff Switch-активів і планування overlay (+ Cli)
│   ├── StardewMAPI.Nx.Patcher/          # прототип офлайн Harmony-сканера/патчера (+ Cli)
│   └── StardewMAPI.Nx.Plugins.*/        # хост плагінів + адаптер SwitchSmapi
├── tests/                               # тестові проєкти xUnit / NUnit
├── docs/
│   ├── ARCHITECTURE.md                  # детальна архітектура
│   ├── research/                        # дослідження тулчейну та рантайму
│   ├── plans/
│   └── superpowers/specs/
├── scripts/                             # stage-скрипти (prepare/patch/aot/link/package) + контейнер тулчейну
├── tools/                               # обгортки запуску CLI (bash/PowerShell)
├── native/                              # джерела Switch homebrew (smoke NRO, Mono AOT hello NRO, майбутній launcher)
└── external/
    └── Switch-Smapi/                    # git-submodule — вбудовуваний плагін
```

---

<a id="getting-started"></a>

## Початок роботи

```bash
# Клонування з embedded-submodule Switch-Smapi
git clone --recurse-submodules https://github.com/DreadLord025/StardewMAPI-nx.git
cd StardewMAPI-nx
git submodule update --init --recursive

# Збірка й тести .NET 11 solution
dotnet build StardewMAPI-nx.sln --configuration Release
dotnet test StardewMAPI-nx.sln --configuration Release --no-build

# Запуск CLI
dotnet run --project src/StardewMAPI.Nx.Cli -- doctor
dotnet run --project src/StardewMAPI.Nx.Cli -- game inspect --path "C:\Program Files (x86)\Steam\steamapps\common\Stardew Valley"
```

Smoke NRO з `native/smoke` збирається через Docker і запускається в NeXium:

```bash
bash native/smoke/build.sh
"C:\Users\DreadLord\Downloads\nexium-windows-x86_64\nexium.exe" native/smoke/out/stardewmapi-smoke.nro
```

Mono AOT hello-world NRO у `native/hello` збирається в закріпленому образі тулчейну й завантажується в NeXium та на реальній Switch V2 (перевірено; див. `docs/research/hello-aot-nro.md`):

```bash
bash native/hello/build.sh
```

Сирий Vulkan NVK smoke NRO у `native/vk-smoke` (`VK_NN_vi_surface`) збирається в образі devkitA64 і проходить PASS у NeXium (див. `docs/research/vk-smoke-nro.md`):

```bash
bash native/vk-smoke/build.sh
```

Повна генерація Stardew-NRO (Mono AOT + MonoGame DesktopVK/NVK) ще в процесі — див. `docs/research/` і `docs/plans/`.

---

<a id="license"></a>

## Ліцензія

StardewMAPI-nx поширюється за ліцензією **[MIT License](LICENSE)** (Copyright © 2026 DreadLord025).

**Чому MIT?**

- **Проста й дозвільна.** Будь-хто може вивчати, змінювати й поширювати збирач і патчі середовища виконання за умови збереження атрибуції та тексту ліцензії.
- **Пасує до homebrew-стеку.** Добре поєднується з відкритими компонентами, на яких будується проєкт (`mono-nx`, MonoGame, Mesa/NVK, SDL2, FAudio, libnx), і з форком Switch-Smapi під MIT.
- **Зручна для учасників.** Коротка й зрозуміла ліцензія спрощує участь та експерименти.

Ліцензія MIT поширюється **лише на оригінальний код і документацію цього репозиторію**. Сторонні компоненти зберігають власні ліцензії; зокрема, вендорені вихідні тексти upstream SMAPI у підмодулі поширюються за LGPL-3.0. Перед поширенням зібраних бінарників ознайомтеся з [`THIRD_PARTY_NOTICES.md`](THIRD_PARTY_NOTICES.md). Це не юридична консультація.

Ліцензія **не надає** жодних прав на Stardew Valley, сторонні моди, програмне забезпечення Nintendo, консольні ключі чи дампи ігор. Вам потрібно використовувати власну легально отриману копію гри.

---

<a id="docs"></a>

## Документація

- [Архітектура](docs/ARCHITECTURE.md) — конвеєр збирання, стек середовища виконання, межа вбудованого плагіна та ризики.
- [Повідомлення про сторонні компоненти](THIRD_PARTY_NOTICES.md) — компоненти, статус ліцензій і посилання на джерела.
- [Системний дизайн](docs/superpowers/specs/2026-12-19-stardewmapi-nx-design.md) — цілі, що не входить до проєкту, та обмеження.
- [Початковий план](docs/plans/2026-12-19-initial-plan.md) — покроковий список завдань за етапами.
- [Нотатки досліджень](docs/research/) — заплановані дослідження тулчейну, середовища виконання та ресурсів.
- [Switch-Smapi](https://github.com/DreadLord025/Switch-Smapi) — форк із вбудованим шаром сумісності.

---

<a id="credits"></a>

## Подяки, автори та застереження

StardewMAPI-nx існує завдяки праці багатьох людей і спільнот. **Особлива подяка всім оригінальним авторам:**

- **Еріку «ConcernedApe» Барону** та команді Stardew Valley — за створення Stardew Valley.
- **Pathoschild і контриб'юторам SMAPI** — за оригінальний Stardew Modding API, його тулкіт, документацію та екосистему модів.
- **jackson-72811** — за оригінальний проєкт Switch-Smapi, з якого почався цей порт.
- **Sickhead Games** — за консольні порти MonoGame і BRUTE (офіційна Switch-збірка Stardew Valley скомпільована BRUTE; наш проєкт не використовує їхні пропрієтарні інструменти).
- **Команді MonoGame** — за відкритий фреймворк і бекенд DesktopVK/Vulkan.
- **Команді Atmosphere-NX та UltraNX (redraz)** — за кастомну прошивку й homebrew-екосистему, завдяки яким можливе це дослідження.
- **devkitPro, libnx, switch-tools, Mesa / NVK, SDL2 і FAudio** — за відкритий homebrew-тулчейн.
- **Andreas Pardeike (pardeike) і контриб'юторам Harmony / MonoMod** — за патчинг у рантаймі.
- **exelix11 (mono-nx) і JohnUzoka (mono-nx / terrabuilder-nx)** — за доведення, що .NET-ігри можна запускати на Switch homebrew через Mono AOT.
- **StardewModders (mod-reference-assemblies)** — за публічні reference-збірки для побудови проєкту.
- **Розробникам емулятора NeXium** — за відкритий емулятор Switch, який використовується в нашому тестовому циклі.
- Усім авторам модів, тестувальникам і контриб'юторам у спільнотах Stardew Valley та Nintendo Switch homebrew.

**Форк Switch-Smapi**, підключений тут як git-submodule, спочатку створювався для Nintendo Switch V2 (Mariko) на HOS 23.6.0 / UltraNX 3.1 R4 і був спеціально перероблений для StardewMAPI-nx як вбудовуваний плагін (шар сумісності SMAPI 4.5.2 та семантика завантаження модів, а не лише Atmosphere-бутстрап).

**Застереження:** Stardew Valley — торгова марка відповідних правовласників. Nintendo Switch — торгова марка Nintendo. StardewMAPI-nx **не пов'язаний, не спонсорується й не схвалюється** ConcernedApe, командою SMAPI, Sickhead Games, Nintendo або devkitPro. Інструмент не містить і не підтримує пропрієтарні SDK, витекле ПЗ, файли гри чи обхід ліцензій. Ви маєте використовувати власну легально придбану копію гри; поширення файлів гри або перезібраних бінарників заборонено.
