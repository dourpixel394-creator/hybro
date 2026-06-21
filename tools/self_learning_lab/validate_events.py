from __future__ import annotations

import json
import sys
from pathlib import Path

from jsonschema import Draft202012Validator


def load_json(path: Path) -> dict:
    with path.open("r", encoding="utf-8") as f:
        return json.load(f)


def main() -> int:
    repo_root = Path(__file__).resolve().parents[2]
    schema_path = repo_root / "docs" / "self-learning-bot" / "schemas" / "combat_event.schema.json"
    sample_path = repo_root / "docs" / "self-learning-bot" / "examples" / "sample_combat.jsonl"

    log_path = Path(sys.argv[1]).resolve() if len(sys.argv) > 1 else sample_path
    schema = load_json(schema_path)
    validator = Draft202012Validator(schema)

    if not log_path.exists():
        print(f"ERROR: log file not found: {log_path}")
        return 1

    errors = 0
    total = 0
    with log_path.open("r", encoding="utf-8") as f:
        for i, line in enumerate(f, start=1):
            line = line.strip()
            if not line:
                continue
            total += 1
            try:
                obj = json.loads(line)
            except json.JSONDecodeError as ex:
                print(f"[line {i}] invalid JSON: {ex}")
                errors += 1
                continue

            line_errors = sorted(validator.iter_errors(obj), key=lambda e: e.path)
            for err in line_errors:
                where = ".".join(str(x) for x in err.path) if err.path else "<root>"
                print(f"[line {i}] {where}: {err.message}")
                errors += 1

    print(f"checked events: {total}")
    if errors == 0:
        print("OK: combat events are valid")
        return 0

    print(f"FAILED: {errors} validation issue(s)")
    return 2


if __name__ == "__main__":
    raise SystemExit(main())

