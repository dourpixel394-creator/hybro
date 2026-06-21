from __future__ import annotations

import json
from collections import defaultdict
from datetime import datetime, timezone
from pathlib import Path

from jsonschema import Draft202012Validator


def utc_now_iso() -> str:
    return datetime.now(timezone.utc).replace(microsecond=0).isoformat().replace("+00:00", "Z")


def load_json(path: Path) -> dict:
    with path.open("r", encoding="utf-8") as f:
        return json.load(f)


def atomic_write_json(path: Path, obj: dict) -> None:
    path.parent.mkdir(parents=True, exist_ok=True)
    tmp_path = path.with_suffix(path.suffix + ".tmp")
    with tmp_path.open("w", encoding="utf-8", newline="\n") as f:
        json.dump(obj, f, ensure_ascii=False, indent=2)
        f.write("\n")
    tmp_path.replace(path)


def read_events(path: Path) -> list[dict]:
    events: list[dict] = []
    if not path.exists():
        return events
    with path.open("r", encoding="utf-8") as f:
        for line in f:
            line = line.strip()
            if not line:
                continue
            try:
                events.append(json.loads(line))
            except json.JSONDecodeError:
                continue
    return events


def build_rules_from_events(events: list[dict]) -> dict[str, dict]:
    # Primitive baseline: aggregate deaths by entry and apply safer rotation
    deaths_by_entry: dict[str, int] = defaultdict(int)
    fights_by_entry: dict[str, int] = defaultdict(int)

    for e in events:
        target = e.get("target") or {}
        entry = target.get("entryId")
        if not isinstance(entry, int) or entry <= 0:
            continue
        key = str(entry)
        if e.get("event") in {"combat_start", "combat_tick", "combat_end"}:
            fights_by_entry[key] += 1
        if e.get("event") == "death":
            deaths_by_entry[key] += 1

    by_entry: dict[str, dict] = {}
    for entry, fights in fights_by_entry.items():
        deaths = deaths_by_entry.get(entry, 0)
        if fights < 1:
            continue
        death_rate = deaths / fights
        if death_rate >= 0.25:
            by_entry[entry] = {
                "rotation": ["corruption", "fear", "shadow_bolt"],
                "preferredDistance": 26,
                "notes": f"auto-rule: high death rate {death_rate:.2f}"
            }

    return by_entry


def main() -> int:
    repo_root = Path(__file__).resolve().parents[2]
    schema_tactics = load_json(repo_root / "docs" / "self-learning-bot" / "schemas" / "tactics.schema.json")
    validator = Draft202012Validator(schema_tactics)

    events_path = repo_root / "docs" / "self-learning-bot" / "examples" / "sample_combat.jsonl"
    events = read_events(events_path)

    tactics = {
        "version": f"{datetime.now(timezone.utc):%Y-%m-%d}.1",
        "updatedAtUtc": utc_now_iso(),
        "defaults": {
            "rotation": ["corruption", "immolate", "shadow_bolt"],
            "engageDistance": 26,
            "disengageDistance": 33,
            "dotPolicy": "safe"
        },
        "byMobEntry": build_rules_from_events(events),
        "byMobNameContains": [],
        "safety": {
            "panicHpPct": 32,
            "maxHostilesBeforeRetreat": 3,
            "forbidRecklessPull": True
        }
    }

    errors = sorted(validator.iter_errors(tactics), key=lambda e: e.path)
    if errors:
        print("ERROR: generated tactics do not match schema")
        for err in errors:
            where = ".".join(str(x) for x in err.path) if err.path else "<root>"
            print(f" - {where}: {err.message}")
        return 2

    runtime_tactics_dir = repo_root / "runtime" / "tactics"
    tactics_path = runtime_tactics_dir / "tactics.json"
    version_path = runtime_tactics_dir / "tactics.version.json"

    atomic_write_json(tactics_path, tactics)
    atomic_write_json(
        version_path,
        {
            "contractVersion": "0.1",
            "tacticsVersion": tactics["version"],
            "producer": "tools/self_learning_lab/build_tactics.py",
            "updatedAtUtc": tactics["updatedAtUtc"]
        }
    )

    print(f"OK: wrote {tactics_path}")
    print(f"OK: wrote {version_path}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())

