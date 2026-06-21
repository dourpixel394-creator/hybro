# Self Learning Lab (Python)

Минимальная лаборатория вне основного кода бота:
- валидировать `combat_events.jsonl` по схеме;
- собрать и опубликовать `runtime/tactics/tactics.json` атомарно.

## 1) Подготовка (Windows PowerShell)

Из корня репозитория:

```powershell
python -m venv .venv-lab
.\.venv-lab\Scripts\Activate.ps1
python -m pip install --upgrade pip
pip install -r tools\self_learning_lab\requirements.txt
```

## 2) Проверка лога событий

```powershell
python tools\self_learning_lab\validate_events.py
```

По умолчанию проверяется:
- `docs/self-learning-bot/examples/sample_combat.jsonl`

Можно указать свой путь:

```powershell
python tools\self_learning_lab\validate_events.py "C:\path\to\combat_events.jsonl"
```

## 3) Сборка и публикация тактик

```powershell
python tools\self_learning_lab\build_tactics.py
```

Результат:
- `runtime/tactics/tactics.json`
- `runtime/tactics/tactics.version.json`

## 4) Что дальше

Следующий шаг интеграции: C# в Primer должен читать `runtime/tactics/tactics.version.json`
и при изменении версии перезагружать `runtime/tactics/tactics.json` без рестарта.

