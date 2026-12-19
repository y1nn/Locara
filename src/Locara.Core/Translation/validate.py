"""Read-only validator for Locara Agent Pack v1 flat JSON replies. Python 3.9+."""
from collections import Counter
import json
from pathlib import Path
import re
import sys

ROOT = Path(__file__).resolve().parent
TOKEN = re.compile(r"__LOCARA_+[0-9]+__")
# Match the formats recognized by Locara.Core.Tokens.
COMMON = (r"\[(?:/?[a-z][a-z0-9_.:!=#-]*|[A-Z0-9_]{2,}(?:[=:#.-][^\s\]\r\n]+)?|\d+)\]"
          r"|\{[^{}\r\n]+\}|%%|%(?:\([^)]+\))?[\d.$+#-]*(?:hh?|ll?|z)?[sdifuxXgeEc]|%[1-9]\d*"
          r"|\\[A-Za-z]+(?:\[[^\]]*\])?|</>|</?[A-Za-z][^>]*>")
STANDARD = re.compile(COMMON)
RPG_MAKER = re.compile(COMMON + r"|\\[.$|!><^{}\\]")
LINE_BREAK = re.compile(r"\r\n|[\r\n]")
ZERO_WIDTH = re.compile(r"[\u064b-\u065f\u0670\u0640\u061c\u200b-\u200f\ufeff]")
errors = warnings = 0


def issue(where, problem, warn=False):
    global errors, warnings
    errors += int(not warn)
    warnings += int(warn)
    if errors + warnings <= 100:
        print("WARN" if warn else "ERROR", where, str(problem)[:240])


def unique(pairs):
    result = {}
    for key, value in pairs:
        if key in result:
            raise ValueError(f"duplicate key {key!r}")
        result[key] = value
    return result


def load(path, limit=16):
    if path.resolve() != path or path.stat().st_size > limit * 1024**2:
        raise ValueError(f"unsafe or oversized file {path.name}")
    return json.loads(path.read_text(encoding="utf-8-sig"), object_pairs_hook=unique)


def check(row, entry, reply, pattern):
    key, source = row["wireId"], row["source"]
    if not isinstance(reply, str) or (source.strip() and not reply.strip()):
        issue(key, "blank or non-text translation")
        return
    mapping = row["tokenMap"]
    if Counter(TOKEN.findall(entry["text"])) != Counter(TOKEN.findall(reply)):
        issue(key, "protected tokens differ")
        return
    text = TOKEN.sub(lambda match: mapping.get(match[0], match[0]), reply).strip()
    source_tokens = pattern.findall(source)
    target_tokens = pattern.findall(text)
    if Counter(source_tokens) != Counter(target_tokens):
        issue(key, "missing or added protected content")
    tags = [token for token in source_tokens if token.startswith("<")]
    if tags != [token for token in target_tokens if token.startswith("<")]:
        issue(key, "missing, added or reordered markup")
    if tags and len(LINE_BREAK.findall(text)) > len(LINE_BREAK.findall(source)):
        issue(key, "manual line break in rich text", True)
    limit = entry.get("maxChars")
    visible = " ".join(pattern.sub(" ", text).split())
    visible = len(ZERO_WIDTH.sub("", visible).encode("utf-16-le")) // 2
    if limit and visible > limit:
        issue(key, f"maxChars {visible}/{limit}", True)


def run():
    manifest = load(ROOT / "manifest.json", 128)
    if manifest["format"] != "locara-agent-pack-v1":
        raise ValueError("unsupported pack")
    names, ids = set(), set()
    pattern = RPG_MAKER if manifest.get("engine") == "rpgmaker" else STANDARD
    for batch in manifest["batches"]:
        name = f"batch-{batch['batchIndex']:03d}.json"
        if name in names or batch["inputFile"] != "batches/" + name or batch["outputFile"] != "translated/" + name:
            raise ValueError("inconsistent batch paths")
        names.add(name)
        try:
            data = load(ROOT / "batches" / name)
            rows = {r["wireId"]: r for r in batch["entries"]}
            entries = {e["id"]: e for e in data["entries"]}
            if (len(rows) != len(batch["entries"]) or len(entries) != len(data["entries"])
                    or rows.keys() != entries.keys() or ids.intersection(rows)
                    or data.get("packId") != manifest.get("packId")
                    or data.get("batchFingerprint") != batch.get("batchFingerprint")):
                raise ValueError("inconsistent batch IDs or fingerprint")
            ids.update(rows)
            out = ROOT / "translated" / name
            fallback = ROOT / name
            if fallback.exists() and out.exists():
                raise ValueError("two reply files")
            result = load(fallback if fallback.exists() else out)
            if not isinstance(result, dict):
                raise ValueError("expected flat JSON object")
            for key in sorted(result.keys() - rows.keys()):
                issue(name, f"unknown id {key!r}")
            for key in sorted(rows.keys() - result.keys()):
                issue(name, f"missing id {key!r}")
            for key in sorted(rows.keys() & result.keys()):
                check(rows[key], entries[key], result[key], pattern)
        except (OSError, ValueError, KeyError, TypeError, RecursionError, UnicodeError) as exc:
            issue(name, exc)
    if len(ids) != manifest["totalUnits"]:
        issue("manifest", "unit count mismatch")
    for path in (ROOT / "translated").glob("*.json"):
        if path.name not in names:
            issue(path.name, "unexpected batch")


if __name__ == "__main__":
    try:
        run()
    except (OSError, ValueError, KeyError, TypeError, RecursionError, UnicodeError) as exc:
        issue("pack", exc)
    print(f"{errors} errors, {warnings} warnings")
    sys.exit(1 if errors else 0)
