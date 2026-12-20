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
> **Ранняя предварительная версия — хостовые инструменты реализованы, bring-up рантайма в процессе.** Solution собирается без предупреждений, **714 проходящих тестов** в `Core` (98), `Analyzer` (11), `Packaging` (29), `SwitchAssets` (61), `Patcher` (25), `GamePatcher` (104), `Baking` (76), `ContentReaders` (64), `NativeStubs` (70), `Xnb` (70), `Proxies` (53) и CLI `stardewmapi-nx` (53). Хостовые команды (`doctor`, `game inspect`, `mods inspect`, `mods validate`, `analyze`, `plugin list|probe`, `plan`, `build`-каркас, `version`) работают. **Mono AOT hello-world NRO** (`native/hello`) собран и проверен запуском в NeXium в режиме `MONO_AOT_MODE_FULL` и на реальной Switch V2 (Mariko, HOS 23.6.0, UltraNX 3.1 R4). **Сырой Vulkan NVK smoke NRO** (`native/vk-smoke`, `VK_NN_vi_surface`, 1280×720 RGBA8, FIFO, 3 образа swapchain) выдаёт 300 кадров и проходит PASS в NeXium и **на реальной Switch V2** (проверено на железе: чистый возврат в hbmenu). **MonoGame DesktopVK smoke NRO** (`mg-smoke.nro` — `libmgruntime.a`, патченый SDL2 Vulkan WSI, FAudio, NVK) выдаёт 300 кадров на 60 Гц и проходит PASS в NeXium и **на реальной Switch V2** (проверено на железе: сплошной CornflowerBlue ~5 с, чистый возврат в меню). Рендерер MonoGame DesktopVK / NVK, AOT-сборка Stardew и генерация реального Stardew-NRO **ещё не завершены**: команда `build` пока создаёт план сборки и заготовки stage-скриптов, а не играбельный NRO.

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
| **1 — Host builder MVP** | Валидация игры, граф модов, анализатор, прототип оффлайн-Harmony-патчера, плагины, CLI, упаковка, diff Switch-ассетов, тесты | **Реализовано** (CLI покрывает `game inspect`, `mods inspect`, `mods validate`, `analyze`, `plan`, `build`-каркас; связка stage-скриптов в процессе) |
| **2 — Bring-up рантайма** | Mono AOT hello-world NRO, рендерер DesktopVK + NVK, запуск vanilla-игры | **В процессе** (libnx smoke NRO и Mono AOT hello-world NRO загружаются в NeXium; Mono AOT hello-world проверен на реальной Switch V2; сырой Vulkan NVK smoke NRO проходит PASS в NeXium и на реальной Switch V2; AOT-компиляция managed-сборок Stardew прошла — `Stardew Valley.dll` 53 976/53 999 методов за 28.5 с, trimmed-набор 71/72 DLL (см. `docs/research/stardew-aot-spike.md`); `stage_aot.sh` доработан и проверен end-to-end (14 входов игры → 71 trimmed → 71/71 AOT, 231 963/232 780 методов, 124.8 с); MonoGame DesktopVK `mgruntime` собран (`libmgruntime.a`, патченый `libSDL2.a` с Vulkan WSI, `libFAudio.a`), `mg-smoke.nro` (MonoGame clear-screen через Mono AOT + NVK) проходит в NeXium — 300 кадров CornflowerBlue на 60 Гц; **проверено на реальной Switch V2** — чистый возврат в меню; нативный лаунчер + `stage_link.sh` проверены end-to-end (`stage_aot` hello → NRO 61.5 МБ → загрузка в NeXium); XNB-аудит контента (3 550 файлов, 57 типов reader; все 1 019 текстур `Color`) + пересобранный Vulkan-эффект `ShadowRemove` XNB (1 486 Б, проверен офлайн) (`docs/research/xnb-effects-audit.md`); **полный vanilla-конвейер слинкован**: `stage_patch` v2 (GamePatcher 9/9 + замена MonoGame + NativeStubs 2 963 стаба) → `stage_aot` (71 DLL, 231 775/232 595 методов, `.text` 96.5 MiB) → `stage_link` → `StardewMAPI-nx.nro` 225 352 060 Б; загрузка в NeXium доходит до managed `Main`, первый отказ — попытка JIT `GameRunner..ctor` (13 недостающих API MonoGame) + `GetFolderPath` Debug.Fail (`docs/research/vanilla-nro-bringup.md`); фиксы в работе; **MonoGame smoke ladder rung 2 проходит в NeXium** — `SpriteBatch`/`SpriteEffect` + `BasicEffect` (`mw3d draws=600`), геймпад через SDL-маппинг, тон FAudio, 27/27 пиксельных снапшотов (`mg-smoke2.nro` 77.7 МБ на SD для проверки на железе); link-костыли (`.mono_aot_method_tables` linker script/specs + 105 weak BCL-native стабов) и HOME-фикс лаунчера внесены в репо — vanilla-линк только скриптами 225 352 060 Б (0 undefined), NeXium проходит `Program.WriteLog` и игра пишет `ErrorLogs/NullPlayer_*.txt` (первый отказ был `GameRunner..ctor` JIT); **собрана MonoGame managed compat DLL** (`native/monogame-compat`: 0 missing типов/членов против ссылок Stardew, 96 типов/454 члена; AOT `Stardew Valley.dll` 46 265/46 288, skipped 47→23, `GameRunner..ctor` скомпилирован; всего 231 833/232 629, `.text` 96.60 МБ); запуск `mg-smoke2` на железе подтвердил геймпад (10 событий стика) и писк FAudio, но спрайты рвались/мерцали — исправлено в `native/mgruntime/patches/monogame-buffer-sync.patch` (не хватало VMA flush для некогерентных mapped-буферов NVK + переиспользование in-flight discard-буферов; новый NRO **проверен на железе (PASS)**: ровные спрайты + градиентный квад, двигаемый квадрат, слышимый писк, 50 input-событий); **vanilla bring-up v3** (compat DLL + HOME + `sdmc:/stardew/Content`): boot проходит `GameRunner..ctor`, NVK/SDL init, XACT wave banks, `ContentHashes.json`, загрузку XNB с SD через reflection-readers, затем abort `Ran out of trampolines of type 0 ... (limit 4096)` на `Data/Weapons.xnb`; диагностический `ntrampolines=65536` грузит все `Data/*`, `LooseSprites`, `Maps`, `Lighting`, `Cursors`, `TileSheets`, `Characters/Farmer` и упирается в `VK_ERROR_OUT_OF_DEVICE_MEMORY` на текстуре `Characters/Farmer/pants.xnb` (память гостя NeXium; 96 живых GPU-аллокаций = 287 МБ, 0 free) (`docs/research/vanilla-nro-bringup-v3.md`); `stage_aot.sh` получил пулы трамплинов (`ntrampolines`, дефолт 65536, минимум рабочий 4608; `AOT_TRAMPOLINE_OPTIONS` для остальных пулов): с 65536 загружаются все 51 XNB (`Data/*`, `LooseSprites`, `Maps`, `TileSheets`, `Characters/Farmer/{hairstyles,shirts,pants}`), затем GPU OOM; +28 Б `.text` на трамплин, NRO +1.72 МБ относительно 4096; `docs/research/aot-trampolines.md`); **ContentReaders**: `StardewMAPI.Nx.ContentReaders` генерирует `ContentReaders.dll` (176 640 Б, SHA-256 `f5387c8f…2022`; исходная Color-only сборка 173 568 Б `b8fcf29d…8210`; декодирование Dxt1/3/5 для шрифтовых атласов добавлено в v5), регистрирующий все 333 строки XNB-reader'ов через `ContentTypeReaderManager.AddTypeCreator` (323 зарегистрировано — 317 MonoGame closed-generic, 4 baked-замены для internal-reader'ов, 2 прямых `xTile`/`BmFont` — плюс 10 уже pre-registered; 0 несопоставленных; 333/333 точных ключа проверены desktop-пробой; 10 реальных XNB грузятся через сгенерированные reader'ы) и проход GamePatcher `register-baked-content-readers` вставляет `ContentReaderRegistration.Register()` в `Game1::.ctor` (`--content-readers`; реальное применение проверено); on-device AOT/NeXium e2e пока не запускался (`docs/research/content-readers.md`); **проба `XmlSerializer`**: `native/xml-probe` (22 AOT-модуля, NRO 96 736 440 Б) PASS в NeXium — mono-nx full AOT сообщает `IsDynamicCodeSupported=false`, поэтому BCL `XmlSerializer` идёт по пути `ReflectionOnly` reader/writer и выдаёт байт-в-байт тот же XML, что desktop .NET 9, для всех stardew-паттернов (8/10 pass; 2 ожидаемых отказа BCL на `IDictionary`); обход не нужен (`docs/research/xmlserializer-aot.md`); **причина OOM в NeXium** (`docs/research/nexium-memory.md`): `VK_ERROR_OUT_OF_DEVICE_MEMORY` — это половина гостевой кучи libnx/newlib (768 МБ из жёстко заданной в NeXium кучи NRO 1.5 ГиБ) — NVK `memalign()`-ит из неё каждую GPU-аллокацию, а env/config/CLI-настройки нет; пересобранный NeXium с патчем памяти (куча `0xCC000000`, сплит 1632+1632 МБ) проходит `pants.xnb`, компилирует шейдеры и презентует первый кадр под Dynarmic (пик кучи 950.5 МБ; Rustarmic расходится в `nak_rs`; стоковый бинарь и `%APPDATA%\NeXium` пользователя не тронуты; на железе сплит ~3.1 ГБ 1574+1570 МБ, проблема не воспроизводится); **Vanilla bring-up v5 — достигнут render-loop титульного экрана**: `stage_patch --content-readers` (compat MonoGame + 10 проходов, вкл. `register-baked-content-readers`; Stardew Valley.dll 5 390 848 Б `013d50cf…`) → `stage_aot` (15 корней, 72 модуля вкл. `ContentReaders.dll` 3 723/3 723, 235 556/236 352 методов, `ntrampolines=65536`) → `stage_link` → **NRO 229 931 816 Б SHA-256 `f4effed3…c07d5`**; первый boot выявил 23 Dxt3-атласа SpriteFont → `BakedTexture2DReader` теперь декодирует Dxt1/3/5 (`BakedDxt`, паритет с MonoGame `DxtUtil` PASS; `ContentReaders.dll` 176 640 Б `f5387c8f…2022`); в NeXium 0.1.0 (патченый 1632+1632 МБ и **стоковый** сплит 1024+512 МБ) NRO крутит стабильный **60 Гц present-loop 4+ минуты** (13 200 кадров, 0 ошибок, нет `ErrorLogs/`, 3 000 кадров в прогоне с инжектированным вводом) — текстуры в NeXium невидимы (нет NVK compute texture upload); тест на железе впереди (`docs/research/vanilla-nro-bringup-v5.md`); OOM v4: половина libnx/newlib 768 МБ исчерпана 466 МиБ копий FAudio XACT + NVK; mgruntime проверки ошибок VMA/очистка staging + небуферизованный `launcher.log` + сплит 2/3–1/3 для куч ≤2 ГиБ (`docs/research/vanilla-nro-bringup-v4.md`); **прогоны на железе (Switch V2 Mariko, HOS 23.6.0, UltraNX 3.1 R4, full-memory title takeover)**: ванильный NRO доходит до **титульного экрана с графикой**, геймпад работает; в первом прогоне создание мира падало -> `Ran out of trampolines of type 2 ... (limit 512)` (IMT-пул) -> `stage_aot.sh` теперь поднимает дефолты всех пулов трамплинов (nimt 65536, nrgctx 16384, gsharedvt 4096 и т.д.); **hw2 NRO 234 897 104 Б** заходит на ферму (создание мира работает, скриптовые диалоги NPC работают). Открытые дефекты на железе: первое сохранение падает в `ReflectionXmlSerializationWriter.WriteStructMethod` NRE (reflection-only XmlSerializer, `WriteDerivedTypes` -> `Inventory.WriteXml`/`Serialize<Item>`), **нет звука в игре** (путь FAudio/XACT; в mg-smoke2 писк слышен, звуки Horizon OS слышны), **UI и мир увеличены ~1.5x** (авто `uiScale=-1`; игра видит 1920x1080 вместо панели 1280x720; оконный режим — маленький нерастянутый прямоугольник) — фиксы в работе; `docs/research/xml-save-crash.md`, `hw-defect-audio.md`, `hw-defect-ui-scaling.md`, `switch-save-compat.md` |
| **3 — Оффлайн-запекание SMAPI** | SMAPI без JIT, оффлайн-применение Harmony-патчей, тестовые моды | **В процессе** — no-JIT слой SMAPI 4.5.2 влит (`nojit/switch-aot` → `076ffda`: `IPlatformHost`, контракт baked-mod каталога, динамический код отключён при `SMAPI_NO_JIT`, `HarmonyPlanRegistry`); `GamePatcher` — оффлайн IL-патчер игры реализован (8 проходов проверены на 1.6.15.24356, 55 тестов); `Patcher` v2: `__state`, finalizers, ref/out-аргументы и экспорт `patch-plan.json` в формате `HarmonyPlanRegistry` (25 тестов); `Baking` генерирует `BakedModCatalog.g.cs` + csproj под no-JIT контракт (50 тестов, компиляция проверена с реальной no-JIT DLL SMAPI); stub-фасад `0Harmony` добавлен в форк (`c3eaa12`: API Harmony 2.2.2.0, `AccessTools`/`Traverse` на чистой рефлексии, ноль динамического кода, патчи маршрутизируются в `HarmonyPlanRegistry`; 264/264 проверок); `GamePatcher` v2: `disable-lz4-compression` (`NullNetCompression`), `disable-newtonsoft-dynamic-delegates` (late-bound фабрика) и мульти-ассамблейный apply (104 теста); `Proxies` сканирует вызовы `GetApi<T>` и генерирует reflection-прокси, регистрируемые через `BakedApiProxyRegistry` (52 теста; прокси NPCMapLocations GMCM + BetterGameMenu компилируются с реальной no-JIT DLL SMAPI); `Baking` теперь интегрирует `Proxies` (`GeneratedApiProxies.g.cs` в `BakedMods.csproj`, `RegisterInterfaceProxies()` → `GeneratedApiProxyRegistry`), и **NPCMapLocations 3.5.2 запечён end-to-end** (`BakedMods.dll` 17 920 Б, 0 warnings; 3 интерфейса / 3 запроса; runtime-проба `TryCreate` форвардинг OK); новый проход GamePatcher `register-baked-content-readers` (`--content-readers`, проверен на реальной сборке: `Game1::.ctor` +1 вызов, ссылка на сборку `ContentReaders`) и активация reader'ов `ContentReaders` (333/333 строк XNB reader'ов, `ContentReaders.dll` 173 568 Б); дальше транспайлеры/динамические вызовы; **`stage_bake.sh` + `stage_aot.sh --extra-assemblies-dir`** (стадия запекания модов: Patcher `plan`/`apply`, `stardewmapi-nx-baking generate`, AOT-входы вкл. no-JIT SMAPI + фасад `0Harmony` + DLL модов): запекание NPCMapLocations 3.5.2 → 14 AOT-входов (3 517 200 Б), `BakedMods.dll` 17 920 Б `999eefb1…`; AOT с extras 28 корней → 105 модулей, 368 701/369 520 методов, `.text` 149 034 568 Б — **NRO с extras пока не линкуется** (CALL26 relocation truncated, `.text` за окном ~128 МиБ); лаунчер пока не вызывает `EmbeddedEntry.Run(host, catalog)`; Debug-assert ILLink обойдён `--disable-opt ipconstprop` только при наличии extras (`docs/research/mod-bake-stage.md`); **бюджет линковки модов решён** (`mods-link-budget.md`): `stage_bake.sh --minimal-aot-inputs` + `stage_aot.sh --extra-library-trim` -> 81 AOT-модуль, extras **NRO 265 459 488 Б** линкуется (ELF `.text` 132 030 608 Б, запас CALL26 0.91 МиБ, 0 undefined) и загружается в NeXium (60 Гц, 0 ошибок); оценка LLD (из коробки падает на CALL26; с правками линкует 105 модулей, но лоадер NeXium ограничен 256 МиБ; mono LLVM AOT недоступен); бутстрап `EmbeddedEntry.Run` доходит до `SCore..ctor` (нужны POSIX-пути хоста); **исследование NSP** (`nsp-packaging.md`): одиночный неподписанный homebrew NSP со встроенным Content собирается hacbrewpack/prod.keys (прототип 677 697 240 Б `32451f0b…`), ставится через DBI, запускается как полное Application; спроектирован набор правок content-root; CI починен (Host вне `.sln`, CI зелёный); `docs/research/ci.md` |
| **4 — Ассеты и полировка** | Опциональный overlay Switch-глифов, маппинг ввода, упаковка, CI, проверка на железе | Запланировано |

**Что уже есть:** решение .NET 11 с `StardewMAPI.Nx.Core` (98 тестов), `Analyzer` (11), `Packaging` (29), `SwitchAssets` (61), `Patcher` (25 тестов: `__state`, finalizers, ref/out-аргументы, экспорт `patch-plan.json` для `HarmonyPlanRegistry`), `GamePatcher` (104 теста: 10 офлайн IL-проходов, проверенных на реальной сборке 1.6.15.24356: мульти-ассамблейный apply, LZ4→`NullNetCompression`, Newtonsoft→late-bound фабрика, `register-baked-content-readers`), `ContentReaders` (64 теста: генератор активации XNB-reader'ов + проход GamePatcher — 333/333 строк reader'ов сопоставлены, `ContentReaders.dll` 173 568 Б, 10 реальных XNB грузятся на десктопе), `Baking` (65 тестов: генерирует `BakedModCatalog.g.cs` + `GeneratedApiProxies.g.cs` + csproj, компилируемый против SMAPI no-JIT контракта; NPCMapLocations 3.5.2 запечён end-to-end с 3 API-прокси), `NativeStubs` (70 тестов: сканер P/Invoke + генератор `pinvoke_stubs.c/h` — 2 974 уникальных символа игры, 2 969 C-заглушек, собираются devkitA64 GCC без предупреждений), `Xnb` (70 тестов: парсер XNB v5 + LZX/LZ4, сканер 3 550 файлов контента, аудит reader/MGFX; пересобранный Vulkan-эффект `ShadowRemove` XNB проверен), `Proxies` (53 теста: сканер `GetApi<T>` + генератор reflection-прокси — 2 API-прокси NPCMapLocations компилируются с реальной no-JIT DLL SMAPI), плагинами и CLI `stardewmapi-nx` с 53 тестами (`doctor`, `game inspect`, `mods inspect`, `mods validate`, `analyze`, `plugin list|probe`, `plan`, `build`-каркас, `version`), собираемый libnx smoke NRO, Mono AOT hello-world NRO (проверен запуск в NeXium и на реальной Switch V2 — Mariko, HOS 23.6.0, UltraNX 3.1 R4; `native/hello`, 61.5 МБ, без JIT/интерпретатора), сырой Vulkan NVK smoke NRO (`native/vk-smoke`, `VK_NN_vi_surface`, 300 кадров) проходит в NeXium и проверен на реальном железе Switch V2, исследования в `docs/research/`, CI и submodule `Switch-Smapi`. Vanilla **StardewMAPI-nx.nro/hw2** (234 897 104 Б) загружается на **реальном Switch V2** до титульного экрана и заходит на новую ферму (графика, ввод, диалоги); extras-NRO с NPCMapLocations/SMAPI линкуется (265 459 488 Б); упаковка в один NSP прототипирована (NSP 677 МБ со встроенным Content); **чего ещё нет:** звука, правильного масштаба UI/мира, записи сохранений (фикс XmlSerializer NRE в работе), импорта официальных сохранений Switch, модов end-to-end, завершённой команды `build`. См. [начальный план](docs/plans/2026-12-19-initial-plan.md).

---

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
stardewmapi-nx mods validate --mods "<путь-к-модам>" [--game "<путь-к-Stardew-Valley>"] [--json]
stardewmapi-nx analyze --mods "<путь-к-модам>" [--assembly <mod.dll>] [--json]
stardewmapi-nx plugin list
stardewmapi-nx plugin probe switch-smapi --switch-smapi-bin "<папка-с-DLL-совместимости>"
stardewmapi-nx plan --game "<путь-к-Stardew-Valley>" --mods "<путь-к-модам>" --renderer vulkan [--json]
stardewmapi-nx build --game "<путь-к-Stardew-Valley>" --mods "<путь-к-модам>" --output ./stardewmapi-workspace --renderer vulkan [--dry-run]
```

| Команда | Назначение | Статус |
| --- | --- | --- |
| `doctor` | Проверка .NET, Docker/WSL2, закреплённых образов тулчейна, канонических stage-скриптов, submodule, эмулятора NeXium, тестовых NRO, mtp-tool, опционального пути к игре | Реализовано |
| `game inspect` / `inspect` | Валидация десктопной папки игры, версии и файлов; скан манифестов модов (Core `StardewNxInspector`) | Реализовано |
| `mods inspect` | Скан корней модов на `manifest.json`, подсчёт модов/контент-паков (Core `ModDiscovery`) | Реализовано |
| `mods validate` | Разрешение графа зависимостей модов: отсутствующие обязательные зависимости, несовпадения версий, циклы, предупреждения; опциональный анализ | Реализовано |
| `analyze` | Статический Cecil-анализ DLL модов: Harmony, динамический код, P/Invoke, неподдерживаемые десктопные API, уровень совместимости (JSON-отчёт) | Реализовано |
| `plugin list` / `plugin probe` | Просмотр и проба встроенного embedded-плагина `Switch-Smapi` | Реализовано |
| `plan` | Read-only план сборки с разрешением зависимостей (Core) и сводкой анализа (Analyzer) (`--json`) | Реализовано |
| `build` | Генерация `build-plan.json` (сводка модов/анализа, `--workdir`, `--overlay`, `--zip`, путь к Patcher DLL) и тонких обёрток `stages/*.sh`, вызывающих канонические `scripts/stage_{prepare,patch,aot,link,package}.sh` | Каркас реализован; стадии AOT/link в процессе |
| `version`, `help` | Версия и справка (включая версии библиотек Core/Analyzer) | Реализовано |

Моды вшиваются на этапе сборки: изменение набора модов всегда означает сборку нового NRO.

---

<a id="layout"></a>

## Структура репозитория

Текущая структура (подробности — в [`docs/ARCHITECTURE.md`](docs/ARCHITECTURE.md)):

```text
StardewMAPI-nx/
├── README.md · README.ru.md · README.uk.md · README.zh.md
├── LICENSE                              # MIT
├── THIRD_PARTY_NOTICES.md
├── global.json                          # фиксация .NET 11 SDK
├── StardewMAPI-nx.sln
├── src/
│   ├── Directory.Build.props
│   ├── StardewMAPI.Nx.Cli/              # хост CLI (stardewmapi-nx)
│   ├── StardewMAPI.Nx.Core/             # поиск и валидация игры, разрешение модов
│   ├── StardewMAPI.Nx.Analyzer/         # статический анализ совместимости IL (+ Analyzer.Cli)
│   ├── StardewMAPI.Nx.Packaging/        # упаковка SD-payload / NRO (+ Cli)
│   ├── StardewMAPI.Nx.SwitchAssets/     # diff Switch-ассетов и планирование overlay (+ Cli)
│   ├── StardewMAPI.Nx.Patcher/          # прототип оффлайн Harmony-сканера/патчера (+ Cli)
│   └── StardewMAPI.Nx.Plugins.*/        # хост плагинов + адаптер SwitchSmapi
├── tests/                               # тестовые проекты xUnit / NUnit
├── docs/
│   ├── ARCHITECTURE.md                  # подробная архитектура
│   ├── research/                        # исследования тулчейна и рантайма
│   ├── plans/
│   └── superpowers/specs/
├── scripts/                             # stage-скрипты (prepare/patch/aot/link/package) + контейнер тулчейна
├── tools/                               # обёртки запуска CLI (bash/PowerShell)
├── native/                              # исходники Switch homebrew (smoke NRO, Mono AOT hello NRO, будущий launcher)
└── external/
    └── Switch-Smapi/                    # git-submodule — встраиваемый плагин
```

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

Mono AOT hello-world NRO в `native/hello` собирается в закреплённом образе тулчейна и загружается в NeXium и на реальной Switch V2 (проверено; см. `docs/research/hello-aot-nro.md`):

```bash
bash native/hello/build.sh
```

Сырой Vulkan NVK smoke NRO в `native/vk-smoke` (`VK_NN_vi_surface`) собирается в образе devkitA64 и проходит PASS в NeXium (см. `docs/research/vk-smoke-nro.md`):

```bash
bash native/vk-smoke/build.sh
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
