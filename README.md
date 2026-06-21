SpellFire logo

*Возвращая магию!*

## Что это?

SpellFire — инструментальный стек для **World of Warcraft 3.3.5a (build 12340)**. Внешний контроллер **Primer** взаимодействует с DLL **Well**, внедрённой в игровой процесс, позволяя управлять клиентом из **C#** («решения» / solutions). Архитектура допускает адаптацию под другую версию клиента, но оффсеты и хуки заточены под **12340** (если не портировать вручную).

Цель — **чистый, поддерживаемый API** над игровым состоянием и вводом.

В проекте есть обход части механизмов **Warden** (античит Blizzard). Это **не** делает использование безопасным или незаметным на живых серверах — **гарантий защиты от банов и детекта нет**.

[Демо-видео](https://kkovs.github.io/SpellFire/Resources/Demo/SpellFire_demo.mp4)

## Возможности

Примеры решений, включённых в репозиторий:


| Группа                            | Решения                                                                                                                                           |
| --------------------------------- | ------------------------------------------------------------------------------------------------------------------------------------------------- |
| **Боевые ротации / фарм**         | `BalanceDruidFarm`, `UnholyDK`, `NearestTargetInteractSolution` (с подсистемами чернокнижника: ротация, таргетинг, навигация, контекстный бандит) |
| **Профессии**                     | `AutoFishing` (автономная авторыбалка), `Fishing` (старая версия), `Disenchanter` (распыление)                                                    |
| **Мультибоксинг**                 | `MboxSolution`, `TestMboxSln`, `ProdMbox`, `ProdMboxV2`                                                                                           |
| **Навигация / движение**          | `NavigationTest`, `WaypointMapper`, `WarlockNavigationService`                                                                                    |
| **Отслеживание объектов / радар** | UI радара встроен в Primer                                                                                                                        |
| **Лутинг**                        | `AutoLooter`                                                                                                                                      |
| **Обучение (экспериментальное)**  | `DpsOptimizationDeepQLearn`, `DpsOptimizationQLearn` (DQN на тренировочных манекенах)                                                             |
| **Логирование / телеметрия**      | `CombatEventsCombatLogBridge`, `CombatEventsJsonl`, `CombatEventsPlayerLoadout`, `LearningTelemetry`                                              |
| **Прочее**                        | `PacketManip`, `Morpher`, `RuntimeTacticsStore`, `CombatSpellLosBridge`, `QuestSystem`                                                            |
| **Warlock Services**              | Продвинутая подсистема для чернокнижника: ActionScheduler, контекстный бандит, трекинг дот, навигация, таргетинг, скоринг заклинаний              |


Код решений лежит в `**SpellFire/Primer/Solutions*`*.

Для чернокнижника при использовании `NearestTargetInteractSolution` есть **адаптивная настройка ротации** (эвристика / контекстный бандит). Логи пишутся в рабочую папку Primer: `logs/combat_model.json`, `logs/combat_bandit.json`, `logs/combat_dataset.jsonl`, `logs/learning_telemetry.jsonl`. Настройки — в секции `global.warlockCombatLearning` файла `**config.json`** (см. `SpellFire/Well/Util/SFConfig.cs`).

> `**DpsOptimizationDeepQLearn**` и внешние Python-инструменты DQN — опциональный эксперимент на манекенах, **не** часть основного пайплайна фарма/ротации.

### Игровой радар

screenshot1

screenshot2

### Warden

Warden screenshot

## Структура проекта

Три составные части:


| Часть      | Роль                                                                                                                                                                                                    |
| ---------- | ------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| **Primer** | WinForms-приложение (`Primer.exe`): выбор процесса WoW, типа решения, прикрепление, запуск задач (радар, лаунчер, скрипты). Собирается как **32-бит (x86)**.                                            |
| **Well**   | Управляемая DLL, внедряемая в WoW: очередь команд, чтение/запись памяти, Lua-мост, пакеты, опциональная навигация через нативную `**Scryer.dll`**, код обхода Warden. Включены `**AllowUnsafeBlocks**`. |
| **Scryer** | C++ DLL (**Recast / Detour**), собирается из `SpellFire/Scryer`. Вызывается через P/Invoke из `NavigationEngine` при использовании этого способа навигации.                                             |


**Навигация — два механизма:**

1. **Ameisen Navigation (TCP)** — `AmeisenNavClient` в Primer подключается к внешнему серверу, совместимому с AmeisenNavigation (`navServerHost`, `navServerPort`, `navServerExePath`, `navServerAutoStart`, `mmapsDirPath` в `config.json`). Используется `NearestTargetInteractSolution` для построения путей.
2. **Scryer (внутрипроцессная DLL)** — `SpellFire.Well.Navigation.NavigationEngine` загружает `Scryer.dll` и использует `global.mmapsDirPath` для тайлов Detour. Пример использования — `NavigationTest`. `Scryer.dll` должна быть доступна при выполнении (обычно рядом с `Primer.exe` для решений, создающих `NavigationEngine` внутри Primer).

**Технологии:** .NET Framework **4.6.1**, C# **8.0**, **Windows Forms**, **EasyHook** (~~2.7), **Newtonsoft.Json** (~~12.x), **Recast** (через подмодуль Scryer).

## Конфигурация

- Primer загружает `**config.json`** из **текущей рабочей папки** (обычно папка с `Primer.exe`). Если файл отсутствует или повреждён, UI запустится, но пресеты могут быть пусты (см. `MainForm.LoadConfigOrDefault`).
- Пример со всеми ключами `global` лежит в `**Resources/config.json`** — скопируйте его в папку с `Primer.exe` как `config.json` и отредактируйте пути.
- `**global.dllName**`: при запуске Primer копирует `Well.dll` под этим именем перед инжектом (маскировочное имя).
- `**presets**`: опциональный список сохранённых записей клиентов (логин/персонаж/тип решения) для интерфейса.

## Сборка и запуск

### Требования

- Windows, **Visual Studio 2022** (или Build Tools) с компонентами **«Разработка классических приложений .NET»** и **«Разработка классических приложений на C++»** (для Scryer, toolset **v143**).
- Пакеты **NuGet** восстанавливаются в `packages/` в корне решения (см. `packages.config` в Primer/Well).

### Клонирование

```text
git clone <url-вашего-репозитория> SpellFire
cd SpellFire
git submodule update --init --recursive
```

### Scryer / Recast

Подмодуль `recastnavigation` лежит в `SpellFire/Scryer/recastnavigation`. Конфигурация `Scryer.vcxproj` **Debug|Win32** содержит машинно-зависимый `IncludePath`. На чистой машине либо поправьте этот путь, либо используйте **Release|Win32**, либо выровняйте инклуды Debug по образцу Release: `$(ProjectDir)recastnavigation\...`.

### Сборка

```text
dotnet build SpellFire.sln /p:Configuration=Release
```

Или из **Developer Command Prompt**:

```text
msbuild SpellFire.sln /p:Configuration=Release
```

**Scryer** собирается отдельно, когда нужна `Scryer.dll` для `NavigationEngine`.

### Запуск

1. Отредактируйте `**config.json`** рядом с `Primer.exe` (путь к WoW, nav-сервер, пути к mmap, пресеты, опционально `warlockCombatLearning`).
2. Запустите **World of Warcraft 3.3.5a** (соответствующей сборки).
3. Запустите `**Primer.exe`** — `**Well.dll**` и бинарники **EasyHook** должны быть в **той же папке** (они копируются в выходную папку Primer при сборке). Primer также копирует папку `Scripts\` при сборке.
4. Выберите процесс + решение (или пресет), нажмите Attach.

**CLI:** `Primer.exe -c` — выделяет консоль (удобно для отладки).

**Логи:** ошибки запуска пишутся в `startup-crash.log`, диагностика лаунчера — в `launcher-debug.log` в папке Primer.

*Используйте это ПО ответственно и в соответствии с правилами того окружения, в котором вы его запускаете.*

---

## Автор

Разработано **Krzysztof Kowalski**.

Лицензия **MIT**.

Благодарности сообществу OwnedCore, GitHub и всем, кто реверсит, документирует и делится знаниями об этой эпохе клиента.