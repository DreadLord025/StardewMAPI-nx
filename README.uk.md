[English](README.md) | [Русский](README.ru.md) | **Українська** | [中文](README.zh.md)

<div align="center">

# StardewMAPI-nx

**Офлайн-збирач homebrew-застосунків: перетворює вашу власну десктопну копію Stardew Valley та SMAPI-моди на самодостатній застосунок для Nintendo Switch, скомпільований заздалегідь — без JIT.**

[![Status](https://img.shields.io/badge/status-stable-22C55E?style=for-the-badge)](#roadmap)
[![Version](https://img.shields.io/badge/version-1.1.1-hotfix-3B82F6?style=for-the-badge)](https://github.com/DreadLord025/StardewMAPI-nx/releases/tag/v1.1.1-hotfix)
[![License](https://img.shields.io/badge/license-MIT-22C55E?style=for-the-badge)](LICENSE)
[![Host](https://img.shields.io/badge/host-Windows%20%7C%20Linux%20%7C%20macOS-3B82F6?style=for-the-badge)](#quick-start)
[![Target](https://img.shields.io/badge/target-Switch%20homebrew-E11D48?style=for-the-badge)](#how-it-works)

</div>

StardewMAPI-nx — незалежний homebrew-проєкт для особистого використання. Він не чіпає офіційну eShop-версію і не містить ігрових файлів, бінарників модів чи ключів консолі: ви вказуєте власну установку Stardew Valley 1.6.x, свої моди та (для NSP) свій `prod.keys`.

> **Статус: stable, версія 1.1.1-hotfix.** Перевірено на реальній Switch V2 (HOS 23.6.0, Atmosphère/UltraNX) з набором із 28 модів — включно зі SMAPI, Content Patcher, Harmony-модами, SVE, FTM, JSON-збереженнями та системним FPS-лічильником.

<a id="features"></a>

## Що дає проєкт

- **Моди без JIT.** У homebrew-застосунків Switch немає JIT та інтерпретатора, тому гра, рантайм, SMAPI і моди компілюються заздалегідь. Збирач статично аналізує кожен мод, застосовує підтримувані Harmony-патчі та транспайлери офлайн, генерує API-проксі, запікає каталог модів і вбудовує no-JIT шар сумісності SMAPI з фасадом `0Harmony`.
- **Графіка Vulkan через Mesa NVK.** Рантайм — MonoGame DesktopVK на статичному драйвері NVK (`turbo-switch-vulkan`), із пропатченими SDL2 та FAudio для звуку, вводу й HD-вібрації.
- **Док-станція та портативний режим.** Фіксований логічний полотно: 1080p у доку, 720p у портативному режимі, Full HD можна вибрати в налаштуваннях гри.
- **Збереження під консоль.** Згенерований типізований JSON-серіалізатор замінює reflection-XML для основного збереження (старі XML/zlib-сейви також завантажуються), а наявні збереження Switch можна імпортувати з консолі під час першого запуску.
- **Швидке завантаження та плавний FPS.** Див. нижче.
- **Інтеграція зі Switch:** справжня системна екранна клавіатура для всіх текстових полів, гліфи кнопок Switch, системний FPS-лічильник у Status Monitor / Horizon OC (через NX-FPS від SaltyNX) та необов'язковий файл `managed.env` на SD для налаштування без перезбирання.
- **GUI та CLI на всіх ОС.** Однофайлові збірки для Windows (WPF Builder), Linux і macOS (Avalonia Builder + той самий бінарник як CLI) із вбудованим runtime-payload та автозавантаженням відсутніх інструментів.

### Оптимізації та прискорення завантаження (1.1.1-hotfix)

- **LLVM AOT + дедуплікація generic-коду** на .NET 10 LTS: компактніший і швидший скомпільований код.
- **NPC update LOD:** NPC, монстри та інші персонажі в локаціях, де вас немає, оновлюються рідше з масштабованою швидкістю руху.
- **Гарячі шляхи SMAPI:** dirty-tracked watchers, інкрементальні снепшоти інвентарів/скринь, легше підняття подій і тротлінг однакових повторюваних помилок модів — застарілий мод більше не заливає лог і не гальмує кадри.
- **Завантаження:** фоновий prefetch XNB і кеш payload, лінива перевірка існування тайлшитів (без повного завантаження текстур під час збирання карт), витіснення простоюючих ресурсів із кешу контенту, опційна транскодировка LZX→LZ4 та типізовані JSON-збереження.
- **Рендеринг:** швидке сортування/скидання SpriteBatch, окремий вершинний буфер спрайтів, кеш сэмплерів/матриць, кеші малювання та меж тайлів xTile.
- **Результат на наборі з 28 модів (штатні частоти):** гра на фермі ~58–60 FPS (було ~38), завантаження ферми ~24 с (було ~45 с), помітно менше споживання пам'яті.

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

Важкі стадії виконуються в контейнеризованому тулчейні, тому на хості потрібні лише CLI та Docker. На консолі невеликий нативний лаунчер готує оточення, дзеркалить вбудовані дані на SC і запускає керовану гру.

<a id="quick-start"></a>

## Швидкий старт

**Вимоги:** Windows, Linux або macOS (Docker для Linux-тулчейну), Git із сабмодулями, ваша десктопна копія Stardew Valley 1.6.x, ваші моди та `prod.keys` для NSP (ніколи не копіюється до репозиторію чи логів).

```bash
# Збирання модифікованого NSP (приберіть --nsp/--keys для SD-пакета NRO)
bash scripts/docker/build_release_sdk_image.sh
dotnet run --project src/StardewMAPI.Nx.Cli -- build \
  --game-dir "/path/to/Stardew Valley" \
  --mods-dir "/path/to/Mods" \
  --workdir "$HOME/.cache/stardewmapi-nx" \
  --out-dir "$HOME/.cache/stardewmapi-nx/out" \
  --nsp --keys "/path/to/prod.keys"
```

Або завантажте релізний бінарник для вашої ОС і використовуйте Builder GUI (чи той самий бінарник з аргументами CLI).

- `stardewmapi-nx doctor` перевіряє готовність хоста; `--help` перелічує всі опції.
- Встановіть NSP через DBI over MTP на CFW-консолі або скопіюйте `sdcard/` (NRO та `/switch/StardewMAPI-nx/`) на SD і запустіть із домашнього меню / hbmenu.
- Релізні бінарники та нотатки: <https://github.com/DreadLord025/StardewMAPI-nx/releases>.

<a id="roadmap"></a>

## Плани

Проєкт стабільний у версії 1.1.1-hotfix. Далі — поступові покращення: більші набори модів і більше патернів динамічних Harmony/транспайлерів, подальша оптимізація завантаження й часу кадру, загальне полірування.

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
