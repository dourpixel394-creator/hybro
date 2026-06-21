# Self-Learning Bot Contract (v0.1)

Этот документ фиксирует обмен данными между:
- быстрым контуром (`C#` в Primer);
- медленным контуром (`Python + LLM`);
- контуром зрения (`YOLO`).

## 1) Папки и файлы

- `logs/combat/combat_events.jsonl` — поток боевых событий (пишет C#).
- `logs/deaths/screens/` — скриншоты смертей (пишет C# / захватчик экрана).
- `runtime/tactics/tactics.json` — текущие тактики (читает C#, пишет Python).
- `runtime/tactics/tactics.version.json` — версия и метаданные тактик (пишет Python, читает C#).
- `runtime/analysis/llm_suggestions.jsonl` — предложения LLM (пишет Python).

## 2) Формат `combat_events.jsonl`

Одна строка = один JSON-объект. UTF-8. Время в UTC ISO-8601.

Обязательные поля:
- `tsUtc` — время события, пример: `2026-05-10T14:30:12.123Z`
- `sessionId` — id сессии бота
- `event` — тип события (`combat_start`, `combat_tick`, `spell_cast`, `damage_in`, `damage_out`, `target_switch`, `combat_end`, `death`, `player_loadout`)
- `player` — объект состояния игрока
- `target` — объект состояния цели (может быть `null`)

Рекомендуемые поля:
- `zone`, `mapId`, `pos` (`x`,`y`,`z`)
- `vision` (если есть YOLO-объекты)
- `reason` (объяснение решения автомата)
- `tacticVersion` (какая версия тактики была активна)

Событие **`player_loadout`** (варлок, Primer): снимок панели (слоты 1–36) в `actionsOnBar`, ожидаемые слоты из `warlockCombatLearning` в `warlockConfigSlotHints`, фактическое содержимое конфиг-слотов в `warlockConfigResolved` (LLM видит рассинхрон, например SB в слоте 1 при `slotShadowBolt: 6` в конфиге).

## 3) Формат `tactics.json`

Корневой объект:
- `version` — строка версии, например `2026-05-10.1`
- `updatedAtUtc`
- `defaults` — базовые правила
- `byMobEntry` — словарь тактик по `mob entry id`
- `byMobNameContains` — fallback-правила по имени
- `safety` — лимиты/ограничения (panic hp, max pull, retreat)

Приоритет применения:
1. `byMobEntry[entryId]`
2. первый матч из `byMobNameContains`
3. `defaults`

## 4) Протокол обновления тактик

Python-скрипт делает атомарное обновление:
1. пишет `tactics.json.tmp`;
2. валидирует JSON по схеме;
3. переименовывает в `tactics.json`;
4. обновляет `tactics.version.json`.

C# подхватывает обновление по изменению:
- `runtime/tactics/tactics.version.json` (`version` или `updatedAtUtc`).

## 5) Минимальный цикл работы

1. C# пишет события в `combat_events.jsonl`.
2. Python читает хвост логов (например, последние N боёв).
3. Python формирует новые правила, валидирует, публикует `tactics.json`.
4. C# перезагружает тактики без перезапуска процесса.

## 6) Правила совместимости

- Любое новое поле должно быть опциональным.
- Удаление поля только через повышение `contractVersion`.
- В `tactics.version.json` хранить:
  - `contractVersion`
  - `tacticsVersion`
  - `producer` (имя пайплайна)
  - `updatedAtUtc`

