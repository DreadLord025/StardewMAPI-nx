[English](README.md) | [Русский](README.ru.md) | **Українська** | [中文](README.zh.md)

<div align="center">

# StardewMAPI-nx

**Офлайн-збирач, який перетворює вашу власну настільну копію Stardew Valley 1.6.15.x і моди SMAPI на homebrew NSP/NRO для Nintendo Switch — Mono AOT, MonoGame Vulkan/NVK, mono-nx.**

[![Status](https://img.shields.io/badge/status-early%20preview-F59E0B?style=for-the-badge)](#status)
[![License](https://img.shields.io/badge/license-MIT-22C55E?style=for-the-badge)](LICENSE)
[![Host](https://img.shields.io/badge/host-Windows%20%7C%20Linux-3B82F6?style=for-the-badge)](#quick-start)
[![Target](https://img.shields.io/badge/target-Switch%20homebrew-E11D48?style=for-the-badge)](#how-it-works)
[![.NET](https://img.shields.io/badge/.NET-11-7C3AED?style=for-the-badge)](#quick-start)
[![Toolchain](https://img.shields.io/badge/toolchain-Docker%20%7C%20WSL2-0EA5E9?style=for-the-badge)](#quick-start)

</div>

StardewMAPI-nx збирає самодостатній homebrew-застосунок для Switch із вашої власної настільної Stardew Valley і модів SMAPI, зберігаючи рідну продуктивність гри (повний Mono AOT, без JIT чи інтерпретатора) і водночас додаючи підтримку модів SMAPI. Це незалежний дослідницький/homebrew-проєкт для особистого використання: файли гри, бінарники модів чи консольні ключі не поширюються й не комітяться, а в офіційний застосунок з eShop нічого не завантажується.

---

<a id="roadmap"></a><a id="status"></a>

## Статус

### Працює / реалізовано

- **Хостовий конвеєр та інструменти:** CLI `stardewmapi-nx` (`prepare → patch → bake → aot → link → package`, опційний етап `nsp`), WPF GUI (`StardewMAPI.nx.Builder`) із перевірками preflight і живим логом із кольорами за статусом.
- **NSP лише з SMAPI:** вбудовані `Content`, `Mods` і `smapi-internal` у RomFS, офіційна іконка Switch, виправлення content-root + devoptab `TitleContainer`; SMAPI 4.5.2 без JIT, запечені API-проксі, офлайн-план Harmony, керований PNG-декодер контенту модів.
- **Моди на залізі:** `NPCMapLocations 3.5.2` завантажується, його маркери карти/PNG-декодування працюють на реальній Switch.
- **Середовище виконання:** звук (XACT/FAudio), дисплей Design C (типовий вивід 720p, Full HD вибирається), вібрація (SDL2 HID), датовані логи лаунчера для кожного запуску в `logs/launcher/`.
- **Збереження:** виправлення завантаження/збереження й імпорт офіційних збережень із NAND лише для читання з розпакуванням zlib; BCL-кеші метаданих для продуктивності завантаження/збереження (на залізі: перше завантаження ~34 с → повторне ~27 с, збереження ~6.5 с; досі покращується); сумісність з офіційними збереженнями Switch; опційний zlib-writer збережень (`--zlib-saves`).
- **Опції AOT/збирання:** опційний LLVM AOT (`--llvm`) і Mono AOT dedup + `nodebug` (перевірено на фікстурах); сумісне виправлення SMAPI `Texture2D.CopyFromTexture`; writer лічильника FPS через SaltyNX `NxFpsSharedBlock` злито (перевірка на залізі очікується).
- **Опубліковані базові форки:** `DreadLord025/mono-nx` і `DreadLord025/dotnet_runtime` (див. [Форки та подяки](#forks)).
- **Цикл тестування:** NeXium 0.1.0 на Windows для швидких запусків NRO і перевірки на залізі Switch V2 (Mariko, HOS 23.6.0, UltraNX 3.1 R4).

### У роботі / заплановано

- **Згенерований типізований внутрішній формат збережень JSON** для швидшого завантаження/збереження (імпорт офіційного XML і наявні XML/zlib-збереження лишаються читабельними); етап проєктування/прототипу.
- **Перевірка на залізі лічильника FPS** (HorizonOC Status Monitor); **перевірка LLVM + dedup для всієї гри**.
- **Фундамент середовища виконання:** Release-версія mono-nx SDK + обслуговування .NET 9.0.23, потім порт на .NET 10 LTS (див. `DreadLord025/dotnet_runtime` `FORK_NOTES.md`).
- **Моди:** більше тестів модів на пристрої, більші набори модів, транспайлери й динамічний Harmony.
- **Доведення:** доведення GUI, системна екранна клавіатура (OSK), масштабування в док-станції/VI, фінальні перезбирання NSP/модів, реліз. Пункти, ще не перевірені на залізі, позначено відповідно вище.

---

<a id="how-it-works"></a>

## Як це працює

1. **Конвеєр (`prepare → patch → bake → aot → link → package/nsp`):** усі етапи виконуються офлайн; `aot`, `link` і `nsp` використовують закріплений образ тулчейну Docker.
2. **Офлайн SMAPI:** запечена збірка SMAPI 4.5.2 без JIT плюс гейти сумісності аналізатора, офлайн-патчинг Harmony (атрибутні prefix/postfix/finalizer), згенеровані проксі `GetApi<T>` і єдиний bootstrap `BakedMods.dll`; жодного JIT чи динамічного коду в середовищі виконання. Транспайлери й динамічний Harmony ще не підтримуються.
3. **Стек середовища виконання:** mono-nx Mono AOT (без інтерпретатора), MonoGame DesktopVK + Mesa NVK (Vulkan), SDL2 + FAudio і нативний лаунчер libnx. Керований PNG-контент модів декодується `StardewMAPI.Nx.ModContent` замість SkiaSharp.
4. **RomFS NSP:** вбудовує `Content`, `Mods` і `smapi-internal`; лаунчер дзеркалить на SD лише `ContentHashes.json` (плюс дані модів) і задає `STARDEWMAPI_NX_CONTENT_ROOT=romfs:/Content`.
5. **Розкладка SD:** усі runtime-дані живуть під `sdmc:/switch/StardewMAPI-nx/` — `home/` (збереження, конфіг, `ErrorLogs`), `logs/launcher/`, `tmp/`, `Content/ContentHashes.json`, `Mods/`, `smapi-internal/`, `official-save-data/`, `saves-import/` — поруч із `sdmc:/switch/StardewMAPI-nx.nro`. Старі дані `sdmc:/stardew/` не мігруються.
6. **Збереження:** офіційне збереження Switch імпортується з NAND лише для читання під час запуску (zlib розпаковується за потреби); власні збереження гри використовують ту саму теку `home/.config/StardewValley/Saves`.
7. **Збірки лише з SMAPI:** ванільного шляху збирання немає. Один образ містить запечений набір модів; зміна модів означає перезбирання.
8. **Результати:** `<out>/StardewMAPI-nx-<version>.nsp` з `--nsp`, інакше `<out>/sdcard/` (NRO + набір `/switch/StardewMAPI-nx/`), `build-manifest.json` і логи кожного етапу в `<workdir>/logs/`.
9. **Вимоги до заліза:** модифікований Switch (CFW з патчами підписів, напр. UltraNX/sys-patch), DBI або MTP для встановлення (`tools/mtp-tool`), ваші власні вхідні дані гри/модів і надані користувачем `prod.keys` (ніколи не зберігаються в репозиторії).
10. **Очікування щодо модів:** статичні моди SMAPI без генерації коду під час виконання; гейти аналізатора позначають непідтримувані API/патерни, а зміна набору модів або версії гри вимагає перезбирання.

---

<a id="quick-start"></a>

## Швидкий старт

**Вимоги:** хост Windows або Linux; .NET 11 SDK (`11.0.101`); Docker (образ тулчейну `stardewmapi-nx-toolchain:20260219-rel3`); Git із підмодулями (`--recurse-submodules`); настільна Stardew Valley 1.6.15.x; ваші моди; `prod.keys` лише для NSP.

```bash
# Build the pinned toolchain image (once)
docker build --platform linux/amd64 \
  -f scripts/docker/Containerfile.toolchain \
  -t stardewmapi-nx-toolchain:20260219-rel3 scripts/docker

# Build a modded NSP (or omit --nsp/--keys for the SD NRO package)
dotnet run --project src/StardewMAPI.Nx.Cli -- build \
  --game-dir "/path/to/Stardew Valley" \
  --mods-dir "/path/to/Mods" \
  --workdir "$HOME/.cache/stardewmapi-nx" \
  --out-dir "$HOME/.cache/stardewmapi-nx/out" \
  --nsp --keys "/path/to/prod.keys"
```

- `stardewmapi-nx doctor` перевіряє хост, образ тулчейну, скрипти, підмодуль і вхідні дані NSP; `build --dry-run` друкує план етапів без збирання.
- GUI (Windows): `dotnet build src\StardewMAPI.Nx.Gui\StardewMAPI.Nx.Gui.csproj -c Release`, потім запустіть `StardewMAPI.nx.Builder.exe` із `src\StardewMAPI.Nx.Gui\bin\Release\net11.0-windows\`.
- Опційний менший/швидший AOT (на рівні скриптів): `scripts/fetch_llvm_aot.sh --workdir <work>`, потім додайте `--llvm` та/або `--aot-dedup` до `scripts/stage_aot.sh`.
- Розгортання: встановіть `.nsp` через DBI (MTP) на консолі з CFW або скопіюйте `sdcard/` (`switch/StardewMAPI-nx.nro` + `switch/StardewMAPI-nx/`) на SD-карту й запустіть NRO з hbmenu у режимі повної пам'яті/title-takeover. Runtime-логи пишуться в `/switch/StardewMAPI-nx/logs/launcher/`.
- Повний довідник опцій: [`docs/research/cli-build-pipeline.md`](docs/research/cli-build-pipeline.md) і [`scripts/README.md`](scripts/README.md).

---

<a id="versions"></a>

## Версії

| Компонент | Версія |
| --- | --- |
| Настільна гра / формат збережень Switch | Stardew Valley `1.6.15.24356` (настільна) / `1.6.15.13` (офіційні збереження Switch: `0100E65002BB8000`, Japan `01009DF004CBC000`) |
| SMAPI | `4.5.2` (no-JIT форк Switch-Smapi, закріплено `c3eaa12`) |
| Хостові / збіркові SDK | .NET SDK `11.0.101` (хост + CLI), .NET `9.0.102` (ILLink всередині образу тулчейну) |
| Середовище виконання гри | .NET 9 BCL, Mono `9.0.3.0` через mono-nx SDK `rel-3` + `DreadLord025/mono-nx` @ `18b0df1` |
| Опційний LLVM AOT | LLVM `19.1.0` (бекенд LLVM `mono-aot-cross`, закріплений набір terrabuilder) |
| MonoGame | compat-збірка `3.8.3.1` (зібрана з вихідників `3.8.6.1`, застарілий API-поверх `3.8.0.1641`) |
| Графіка / звук | SDL2 `2.28.5` (форк devkitPro, патч Vulkan WSI), FAudio (бекенд SDL2, статичний), Mesa NVK `26.2.3` (`turbo-switch-vulkan` v2.0, `VK_NN_vi_surface`) |
| Тулчейн Switch | libnx `4.12.0`, devkitA64 GCC `15.2.0` (`devkitpro/devkita64:20260219`), hactool `1.4.0` |
| Пакування NSP | hacBrewPack `3.05` (hacbrewpack) |
| Тестовий мод | `NPCMapLocations 3.5.2` |

---

<a id="credits"></a><a id="forks"></a>

## Форки та подяки

Наші покращення фундаменту середовища виконання Mono опубліковано як форки, що зберігають історію upstream і авторство:

- [`DreadLord025/mono-nx`](https://github.com/DreadLord025/mono-nx) — форк [exelix11/mono-nx](https://github.com/exelix11/mono-nx), гілка `switch-improvements` @ `18b0df1` (також `master`).
- [`DreadLord025/dotnet_runtime`](https://github.com/DreadLord025/dotnet_runtime) — форк [exelix11/dotnet_runtime](https://github.com/exelix11/dotnet_runtime), `FORK_NOTES.md` на `fork-docs` @ `3c10796a7` (`libnx` без змін).

Форк `mono-nx` містить розщеплення обмеженої купи, небуферизовані/датовані файлові логи, шаблони `file_io_redirect`, виправлення INI, збирання `Debug|Release` і `patches/runtime/`; `dotnet_runtime` документує виправлення середовища виконання й плани .NET 9.0.23 / .NET 10 LTS.

Дякуємо **exelix11** (mono-nx, порт dotnet_runtime libnx), **JohnUzoka** (terrabuilder-nx), **pixelomer**, **zxkzxx**, **dotnet/Mono**, **MonoGame**, **devkitPro/libnx**, **SDL2/FAudio**, **Mesa/NVK**, **hacBrewPack** та всім контриб'юторам Stardew Valley, SMAPI, Harmony і homebrew. Повні подяки й посилання на upstream: [`docs/FORKS.md`](docs/FORKS.md); ліцензії сторонніх компонентів: [`THIRD_PARTY_NOTICES.md`](THIRD_PARTY_NOTICES.md).

---

<a id="docs"></a>

## Документація

- [Архітектура](docs/ARCHITECTURE.md) — компоненти, конвеєр, стек середовища виконання, обмеження.
- [Форки та проєкти upstream](docs/FORKS.md) — опубліковані форки, що змінилося, подяки.
- [Повідомлення про сторонні компоненти](THIRD_PARTY_NOTICES.md) — ліцензії та посилання на джерела.
- [README скриптів збирання](scripts/README.md) — кожен stage-скрипт, опція, маніфест і код виходу.
- [README WPF GUI](src/StardewMAPI.Nx.Gui/README.md) — форма збирача, перевірки preflight, виконавець і налаштування.
- Дослідницькі нотатки (`docs/research/`):
  - **Конвеєр і збирання:** [`cli-build-pipeline.md`](docs/research/cli-build-pipeline.md) · [`toolchain-layout.md`](docs/research/toolchain-layout.md) · [`mono-nx.md`](docs/research/mono-nx.md) · [`mono-llvm-aot.md`](docs/research/mono-llvm-aot.md) · [`aot-size-budget.md`](docs/research/aot-size-budget.md) · [`native-launcher.md`](docs/research/native-launcher.md)
  - **Моди та SMAPI:** [`smapi-nojit-implementation.md`](docs/research/smapi-nojit-implementation.md) · [`mod-bake-stage.md`](docs/research/mod-bake-stage.md) · [`baked-mod-catalog.md`](docs/research/baked-mod-catalog.md) · [`mod-content-images.md`](docs/research/mod-content-images.md) · [`mods-link-budget.md`](docs/research/mods-link-budget.md) · [`transpiler-harmony.md`](docs/research/transpiler-harmony.md) · [`analyzer-gates.md`](docs/research/analyzer-gates.md) · [`smapi-aot-propagatetexture.md`](docs/research/smapi-aot-propagatetexture.md)
  - **NSP, збереження й залізо:** [`nsp-packaging.md`](docs/research/nsp-packaging.md) · [`nsp-implementation.md`](docs/research/nsp-implementation.md) · [`nsp-romfs-stream-fix.md`](docs/research/nsp-romfs-stream-fix.md) · [`switch-save-compat.md`](docs/research/switch-save-compat.md) · [`xml-save-crash.md`](docs/research/xml-save-crash.md) · [`xml-load-crash.md`](docs/research/xml-load-crash.md) · [`zlib-saves.md`](docs/research/zlib-saves.md) · [`save-load-performance.md`](docs/research/save-load-performance.md) · [`save-format-design.md`](docs/research/save-format-design.md) · [`fps-counter.md`](docs/research/fps-counter.md) · [`hw-defect-audio.md`](docs/research/hw-defect-audio.md) · [`hw-defect-ui-scaling.md`](docs/research/hw-defect-ui-scaling.md) · [`hw-defect-rumble.md`](docs/research/hw-defect-rumble.md)
- [Початковий план і журнал bring-up](docs/plans/2026-12-19-initial-plan.md) — сирий чекліст і журнал заліза.

---

<a id="license"></a>

## Ліцензія та правові аспекти

- **Ліцензія проєкту:** [MIT](LICENSE) (Copyright © 2026 DreadLord025). Сторонні компоненти зберігають власні ліцензії — див. [`THIRD_PARTY_NOTICES.md`](THIRD_PARTY_NOTICES.md) і [`docs/FORKS.md`](docs/FORKS.md).
- **Жодних пропрієтарних матеріалів:** цей репозиторій і його релізи не містять файлів/ресурсів гри Stardew Valley, бінарників модів, Nintendo SDK, Sickhead BRUTE, консольних ключів (`prod.keys`/`title.keys`), прошивок чи дампів. Ви маєте володіти грою й надати власні вхідні дані та ключі (ключі призначені лише для читання й ніколи не зберігаються в репозиторії).
- **Лише homebrew:** непідписані NSP потребують консолі з CFW/увімкненим homebrew і патчами підписів (перевірена базова лінія: UltraNX 3.1 R4 / sys-patch); проєкт призначено для законного особистого використання з грою, якою ви володієте, а не для піратства чи розповсюдження ігрового контенту. Він не пов'язаний із ConcernedApe, SMAPI, Nintendo чи devkitPro і не схвалений ними.
