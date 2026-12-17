"""Read-only assessment of a versioned measurement profile. No skill code is executed."""
import argparse
import json
import math
from pathlib import Path
import sys


def unique(pairs):
    obj = {}
    for key, value in pairs:
        if key in obj:
            raise ValueError(f"duplicate JSON key: {key}")
        obj[key] = value
    return obj


def load(path):
    data = json.loads(path.read_text(encoding="utf-8-sig"), object_pairs_hook=unique)
    if not isinstance(data, dict):
        raise ValueError(f"{path}: expected a JSON object")
    return data


def number(value):
    return type(value) is int or (type(value) is float and math.isfinite(value))


def require_text(obj, fields):
    for key in fields:
        if not isinstance(obj.get(key), str) or not obj[key].strip():
            raise ValueError(f"missing text: {key}")


def profile(path):
    data = load(path)
    require_text(data, ["profile"])
    if set(data) != {"profile", "revision", "rules"}:
        raise ValueError("expected profile, revision, rules")
    if type(data["revision"]) is not int or data["revision"] < 1:
        raise ValueError("revision must be a positive integer")
    if not isinstance(data["rules"], list) or not data["rules"]:
        raise ValueError("rules must be a non-empty list")
    ids = set()
    for rule in data["rules"]:
        fields = {"id", "mode", "scope", "reason", "revisit"}
        if not isinstance(rule, dict):
            raise ValueError("each rule must be an object")
        require_text(rule, sorted(fields))
        key, mode = rule["id"], rule["mode"]
        if key in ids or key != key.strip():
            raise ValueError(f"duplicate or padded rule id: {key}")
        ids.add(key)
        if mode not in ("require", "observe", "review"):
            raise ValueError(f"{key}: unknown mode")
        if mode != "review":
            fields.update(["unit", "source"])
            require_text(rule, ["unit", "source"])
        if mode == "require":
            limits = {"min", "max"}.intersection(rule)
            if not limits or not all(number(rule[k]) for k in limits):
                raise ValueError(f"{key}: expected finite min or max")
            if len(limits) == 2 and rule["min"] > rule["max"]:
                raise ValueError(f"{key}: reversed limits")
            fields.update(limits)
        if fields != set(rule):
            raise ValueError(f"{key}: unexpected fields for {mode}: {sorted(set(rule)-fields)}")
    return data


def evaluate(config, facts):
    if (set(facts) != {"profile", "revision", "values"} or
            type(facts["revision"]) is not int or
            any(facts[k] != config[k] for k in ("profile", "revision"))):
        raise ValueError("invalid facts or profile/revision mismatch")
    values = facts["values"]
    expected = {r["id"] for r in config["rules"] if r["mode"] != "review"}
    if not isinstance(values, dict) or set(values) != expected:
        raise ValueError("measurement IDs must match: " + ", ".join(sorted(expected)))
    failed, pending, rows = [], [], []
    for rule in config["rules"]:
        key, mode = rule["id"], rule["mode"]
        if mode == "review":
            pending.append(key)
            continue
        item = values[key]
        if (not isinstance(item, dict) or set(item) != {"unit", "value"}
                or item["unit"] != rule["unit"] or not number(item["value"])):
            raise ValueError(f"{key}: invalid measurement or unit mismatch")
        value = item["value"]
        if mode == "observe":
            status = "observed"
            pending.append(key)
        elif value < rule.get("min", value) or value > rule.get("max", value):
            status = "failed"
            failed.append(key)
        else:
            status = "passed"
        rows.append({"id": key, "status": status, **item})
    return {"profile": config["profile"], "revision": config["revision"],
            "measurements": rows, "failed": failed, "needs_review": pending}


def main(argv=None):
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--rules", required=True, type=Path)
    parser.add_argument("--facts", type=Path)
    parser.add_argument("--dry-run", action="store_true", help="validate the rules only")
    args = parser.parse_args(argv)
    if not args.dry_run and not args.facts:
        parser.error("--facts required unless --dry-run")
    if args.dry_run and args.facts:
        parser.error("--dry-run checks rules only, omit --facts")
    try:
        config = profile(args.rules)
        if args.dry_run:
            result = {"rules_valid": True, "tests_run": False}
        else:
            result = evaluate(config, load(args.facts))
    except (OSError, ValueError) as exc:
        print(json.dumps({"error": str(exc)}), file=sys.stderr)
        return 2
    print(json.dumps(result, sort_keys=True))
    return 1 if result.get("failed") else 0


if __name__ == "__main__":
    sys.exit(main())

